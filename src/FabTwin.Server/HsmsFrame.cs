using System.Buffers;
using System.Buffers.Binary;
using Secs4Net;

namespace FabTwin.Server;

internal record HsmsFrame(ushort Device,byte Stream,byte Function,byte Type,uint SystemBytes,byte[] Body)
{
    public bool Wait => (Stream & 128)!=0;
    public int S => Stream & 127;
    public string Name => Type switch {
        0=>$"S{S}F{Function}",1=>"Select.req",2=>"Select.rsp",3=>"Deselect.req",4=>"Deselect.rsp",
        5=>"Linktest.req",6=>"Linktest.rsp",7=>"Reject.req",9=>"Separate.req",_=>"Unknown"
    };
    public static HsmsFrame Data(int stream,int function,uint id,Item? item,bool wait=false)
    {
        using(item)
        {
            var writer=new ArrayBufferWriter<byte>();
            item?.EncodeTo(writer);
            return new(1,(byte)(stream|(wait?128:0)),(byte)function,0,id,writer.WrittenSpan.ToArray());
        }
    }
    public static HsmsFrame Control(byte type,uint id,byte code=0,byte rejected=0) =>
        new(65535,rejected,code,type,id,[]);
    public byte[] Bytes()
    {
        var b=new byte[14+Body.Length];
        BinaryPrimitives.WriteInt32BigEndian(b,b.Length-4);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(4),Device);
        b[6]=Stream;b[7]=Function;b[9]=Type;
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(10),SystemBytes);
        Body.CopyTo(b,14);
        return b;
    }
    public static async Task<HsmsFrame> Receive(Stream stream,CancellationToken token)
    {
        byte[] prefix=new byte[4];
        await stream.ReadExactlyAsync(prefix.AsMemory(0,1),token);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(5000);
        await stream.ReadExactlyAsync(prefix.AsMemory(1),deadline.Token);
        int size=BinaryPrimitives.ReadInt32BigEndian(prefix);
        if(size is <10 or >65536) throw new InvalidDataException("Frame length");
        byte[] b=new byte[size];
        await stream.ReadExactlyAsync(b,deadline.Token);
        if(b[4]!=0 || b[5]!=0 && size!=10) throw new InvalidDataException("Invalid header");
        return new(BinaryPrimitives.ReadUInt16BigEndian(b),b[2],b[3],b[5],BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(6)),b[10..]);
    }

    // Bound the entire item tree before letting the codec allocate nested lists.
    public Item? Decode()
    {
        if(Body.Length==0)return null;
        int pos=0,count=0;
        void Check(int depth)
        {
            if(depth>12 || ++count>1024 || pos>=Body.Length) throw new InvalidDataException("Item limit");
            int tag=Body[pos++],width=tag&3,n=0;
            if(width==0 || pos+width>Body.Length)throw new InvalidDataException("Item header");
            for(int i=0;i<width;i++)n=(n<<8)+Body[pos++];
            if((tag>>2)==0){for(int i=0;i<n;i++)Check(depth+1);return;}
            int unit=(tag>>2) switch {8 or 9 or 16 or 25 or 41=>1,26 or 42=>2,28 or 36 or 44=>4,24 or 32 or 40=>8,_=>0};
            if(unit==0 || n%unit!=0 || n>Body.Length-pos)throw new InvalidDataException("Item length or type");
            pos+=n;
        }
        Check(0);
        if(pos!=Body.Length)throw new InvalidDataException("Trailing bytes");
        var sequence=new ReadOnlySequence<byte>(Body.ToArray());
        return Item.DecodeFromFullBuffer(ref sequence);
    }
}
