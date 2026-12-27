using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Secs4Net;
using static Secs4Net.Item;

namespace FabTwin.Server;

internal sealed partial class ProtocolEndpoint(LiveSession owner,object gate) : IDisposable
{
    private TcpListener? listener;
    private TcpClient? peer;
    private Channel<Transmission>? outgoing;
    private record Transmission(HsmsFrame Frame,long Commit,long Time);
    private bool selected,communicating,online;
    private string connection="Stopped";
    private int generation,port;
    private uint sequence;
    private readonly Dictionary<uint,(HsmsFrame Frame,long Expiry,Transmission Origin)> pending=[];
    private readonly Dictionary<uint,(byte[] Bytes,HsmsFrame Reply)> commands=[];
    private readonly Queue<object> trace=[];
    private long index;
    private const int T3=5000,T7=10000;

    public object Inspect()
    {
        lock(gate)return new {connection,port,generation,selected,communicating,online,pending=pending.Count,
            variables=Variables(),messages=trace.ToArray()};
    }
    private void Record(string direction,string outcome,HsmsFrame? frame=null,string? info=null, Transmission? origin=null)
    {
        var text=info??"";
        if(frame!=null && info==null)
        {
            using var item=frame.Decode();
            if(item!=null) text=Display(item);
        }
        if(trace.Count==400)trace.Dequeue();
        trace.Enqueue(new {index=++index,utc=DateTimeOffset.UtcNow,generation,direction,outcome,
            name=frame?.Name,systemBytes=frame?.SystemBytes,device=frame?.Device,w=frame?.Wait,
            body=text,hex=frame==null?null:Convert.ToHexString(frame.Bytes()),commit=origin?.Commit??owner.ProtocolClock.CommitSequence,
            time=origin?.Time??owner.ProtocolClock.Now.Microseconds});
    }
    private static string Display(Item i)=>i.Format switch {
        SecsFormat.List=>"L["+string.Join(", ",i.Items.Select(Display))+"]",
        SecsFormat.ASCII=>"A "+i.GetString(),
        SecsFormat.U4=>"U4 "+string.Join(",",i.GetMemory<uint>().ToArray()),
        SecsFormat.U8=>"U8 "+string.Join(",",i.GetMemory<ulong>().ToArray()),
        SecsFormat.Binary=>"B "+Convert.ToHexString(i.GetMemory<byte>().Span),
        _=>i.Format+"["+i.Count+"]"
    };

    public void Start(int value)
    {
        lock(gate)
        {
            if(listener!=null || value is <1024 or >65535)throw new InvalidOperationException("Invalid port or already listening");
            var tcp=new TcpListener(IPAddress.Loopback,value){ExclusiveAddressUse=true};
            try{tcp.Start(1);}
            catch(SocketException e){tcp.Stop();connection="Faulted";Record("SYS","Error",null,e.Message);throw new InvalidOperationException("Port unavailable");}
            listener=tcp;port=value;connection="Listening";Record("SYS",connection);
            _=Task.Run(()=>Accept(tcp));
        }
    }
    public void Disconnect()
    {
        lock(gate)
        {
            foreach(var p in pending.Values)Record("SYS","Disconnected",p.Frame);
            pending.Clear();commands.Clear();outgoing?.Writer.TryComplete();peer?.Dispose();peer=null;outgoing=null;
            selected=communicating=online=false;
            connection=listener==null?"Stopped":"Listening";
            Record("SYS","Disconnected");
        }
    }
    public void Dispose()
    {
        lock(gate){listener?.Stop();listener=null;Disconnect();}
    }
    private async Task Accept(TcpListener tcp)
    {
        while(true)
        {
            TcpClient? client=null;
            try
            {
                client=await tcp.AcceptTcpClientAsync();
                using var stream=client.GetStream();
                var channel=Channel.CreateBounded<Transmission>(128);
                lock(gate)
                {
                    if(listener!=tcp)return;
                    generation++;peer=client;outgoing=channel;
                    connection="Connected";Record("SYS",connection);
                }
                using var end=new CancellationTokenSource();
                var writer=Write(stream,channel.Reader,client,end.Token);
                try
                {
                    while(true)
                    {
                        var frame=await HsmsFrame.Receive(stream,end.Token);
                        lock(gate)
                        {
                            if(client!=peer || !Handle(frame))break;
                        }
                    }
                }
                finally{end.Cancel();await writer;}
            }
            catch(Exception ex)
            {
                lock(gate)
                {
                    if(listener!=tcp)return;
                    if(client==peer && ex is not EndOfStreamException)Record("SYS","Error",null,ex.Message);
                    if(client==null){Dispose();connection="Faulted";return;}
                }
            }
            finally
            {
                lock(gate)if(client!=null && client==peer)Disconnect();
                client?.Dispose();
            }
        }
    }
    private async Task Write(NetworkStream stream,ChannelReader<Transmission> reader,TcpClient client,CancellationToken end)
    {
        var deadline=Environment.TickCount64+T7;
        try
        {
            while(!end.IsCancellationRequested)
            {
                lock(gate)
                {
                    if(peer!=client)return;
                    if(!selected && Environment.TickCount64>=deadline)throw new TimeoutException("T7");
                    foreach(var id in pending.Where(p=>p.Value.Expiry<=Environment.TickCount64).Select(p=>p.Key).ToArray())
                    {
                        Record("SYS","Timeout",pending[id].Frame);pending.Remove(id);
                    }
                }
                using var tick=CancellationTokenSource.CreateLinkedTokenSource(end);
                tick.CancelAfter(200);
                Transmission tx;
                try{tx=await reader.ReadAsync(tick.Token);}
                catch(OperationCanceledException) when(!end.IsCancellationRequested){continue;}
                using var send=CancellationTokenSource.CreateLinkedTokenSource(end);
                send.CancelAfter(5000);
                var frame=tx.Frame;
                // Record the start of transmission before an immediate peer can reply.
                lock(gate)
                {
                    if(client!=peer)return;
                    Record("TX",frame.Wait?"Primary":"Sending",frame,origin:tx);
                }
                await stream.WriteAsync(frame.Bytes(),send.Token);
            }
        }
        catch(Exception ex)
        {
            lock(gate)if(client==peer && !end.IsCancellationRequested){Record("SYS","Error",null,ex.Message);client.Dispose();}
        }
    }
    private void Queue(HsmsFrame frame)
    {
        if(outgoing?.Writer.TryWrite(new(frame,owner.ProtocolClock.CommitSequence,owner.ProtocolClock.Now.Microseconds))!=true){Record("SYS","Overflow");Disconnect();}
    }
    private bool Handle(HsmsFrame f)
    {
        uint id=f.SystemBytes;
        if(f.Type!=0)
        {
            Record("RX","Control",f);
            if(f.Type==7)return true;
            if(f.Device!=65535 || f.Stream!=0 || f.Function!=0)return false;
            switch(f.Type)
            {
                case 1: Queue(HsmsFrame.Control(2,id,(byte)(selected?1:0)));selected=true;connection="Selected";break;
                case 5: Queue(HsmsFrame.Control(6,id));break;
                case 9: return false;
                default: Queue(HsmsFrame.Control(7,id,1,f.Type));break;
            }
            return true;
        }
        if(!selected){Record("RX","Not selected",f,"");Queue(HsmsFrame.Control(7,id,4));return true;}
        if(f.Device!=1){Record("RX","Wrong device",f,"");Error(1,f);return true;}
        using var item=f.Decode();
        if((f.Function&1)==0)
        {
            if(!f.Wait && pending.TryGetValue(id,out var p) && p.Frame.S==f.S && p.Frame.Function+1==f.Function &&
                item is { Format:SecsFormat.Binary,Count:1 })
            {
                pending.Remove(id);
                Record("RX",item.FirstValue<byte>()==0?"Acknowledged":"Negative ACK",f,origin:p.Origin);
            }
            else Record("RX","Unmatched",f);
            return true;
        }
        Record("RX","Primary",f);
        if(!f.Wait){Error(7,f);return true;}
        if (f.S==2 && f.Function==41 && commands.TryGetValue(id,out var old))
        {
            if(old.Bytes.SequenceEqual(f.Bytes()))Queue(old.Reply);else Error(7,f);
            return true;
        }
        try
        {
            var result=Respond(f,item);
            if(result==null){Error(5,f);return true;}
            var reply=HsmsFrame.Data(f.S,f.Function+1,id,result);
            if(f.S==2 && f.Function==41)
            {
                if(commands.Count>=256)commands.Remove(commands.Keys.First());
                commands[id]=(f.Bytes(),reply);
            }
            Queue(reply);
        }
        catch(ArgumentException){Error(7,f);}
        return true;
    }
    private void Error(int code,HsmsFrame f)=>Queue(HsmsFrame.Data(9,code,++sequence,B(f.Bytes()[4..14])));
    private void Report(int s,int function,Item item)
    {
        var f=HsmsFrame.Data(s,function,++sequence,item,true);
        if(pending.Count>=64){Record("SYS","Report overflow",f);Disconnect();return;}
        pending.Add(sequence,(f,Environment.TickCount64+T3,new(f,owner.ProtocolClock.CommitSequence,owner.ProtocolClock.Now.Microseconds)));Queue(f);
    }
}
