using System.Net.Sockets;
using System.Net;
using FabTwin.Server;
using FabTwin.Cli.Configuration;
using Secs4Net;
using Xunit;

namespace FabTwin.Tests.Integration;

public class ProtocolTests
{
    [Fact]
    public void IndependentWireVector()
    {
        var wire=Convert.FromHexString("00000012000181030000000027160101B104000003F3");
        var frame=HsmsFrame.Data(1,3,10006,Item.L(Item.U4(1011)),true);
        Assert.Equal(wire,frame.Bytes());
        using var decoded=frame.Decode();
        Assert.Equal(1011u,decoded![0].FirstValue<uint>());
    }

    [Theory]
    [InlineData("010101010101010101010101010101010101010101010101010101010100")]
    [InlineData("0101")]
    [InlineData("B1020102")]
    [InlineData("41004100")]
    public void InvalidBodyCannotReachCommands(string hex)
    {
        var frame=new HsmsFrame(1,2,41,0,9,Convert.FromHexString(hex));
        Assert.Throws<InvalidDataException>(()=>frame.Decode());
    }

    [Fact]
    public async Task TcpSelectionReconnectAndMalformedLengthPreserveSession()
    {
        using var fixture=new IntegrationFixture();
        var c=Gate3bScenarioConfiguration.Load(Path.Combine(IntegrationFixture.RepositoryRoot,
            "scenarios","acceptance","gate4b_recipe.yaml"));
        using var session=new LiveSession(fixture.At("server"),"protocol",c);
        using var probe=new TcpListener(IPAddress.Loopback,0);
        probe.Start();
        int port=((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var start=session.ProtocolClock.CommitSequence;
        session.Manage("start",port);
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        for(int i=0;i<2;i++)
        {
            using var host=new TcpClient();
            await host.ConnectAsync(IPAddress.Loopback,port,cancel.Token);
            var stream=host.GetStream();
            async Task<HsmsFrame> Send(HsmsFrame request)
            {
                await stream.WriteAsync(request.Bytes(),cancel.Token);
                var reply=await HsmsFrame.Receive(stream,cancel.Token);
                Assert.Equal(request.SystemBytes,reply.SystemBytes);
                return reply;
            }
            Assert.Equal(7,(await Send(HsmsFrame.Data(1,1,11,null,true))).Type);
            Assert.Equal(2,(await Send(HsmsFrame.Control(1,12))).Type);
            Assert.Equal(6,(await Send(HsmsFrame.Control(5,13))).Type);
            Assert.Equal(14,(await Send(HsmsFrame.Data(1,13,14,Item.L(),true))).Function);
            var response=await Send(HsmsFrame.Data(1,3,15,Item.L(Item.U4(1001)),true));
            using var status=response.Decode();
            Assert.Equal("etch-a",status![0].GetString());
            if(i==0)
            {
                await stream.WriteAsync(Convert.FromHexString("7FFFFFFF"),cancel.Token);
                Assert.Equal(0,await stream.ReadAsync(new byte[1],cancel.Token));
            }
        }
        session.Manage("stop",port);
        Assert.Equal(start,session.ProtocolClock.CommitSequence);
        using var released=new TcpListener(IPAddress.Loopback,port);
        released.Start();
    }
}
