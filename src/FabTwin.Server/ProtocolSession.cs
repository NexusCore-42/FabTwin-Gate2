using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Equipment;
using System.Runtime.CompilerServices;

[assembly:InternalsVisibleTo("FabTwin.Tests")]
namespace FabTwin.Server;

internal sealed partial class LiveSession
{
    private readonly ProtocolEndpoint? endpoint;
    internal ProtocolEndpoint Endpoint=>endpoint??throw new InvalidOperationException("Protocol Lab only");
    internal SimulationCheckpoint ProtocolClock=>clock;
    private bool ProtocolHold => endpoint!=null && clock.State.Get(EquipmentState.Key(new("etch-a"))) is { } data &&
        CanonicalJson.Deserialize<EquipmentState>(data).Chambers.Any(c=>c.Work?.OperatorHold==true);
    internal object Manage(string op,int port)
    {
        lock(gate)
        {
            switch(op)
            {
                case "start":
                    if(disposed || status is "Archived" or "Saved" or "Faulted" or "Stopped")
                        throw new InvalidOperationException("Inactive session");
                    Endpoint.Start(port);break;
                case "stop":Endpoint.Dispose();break;
                case "disconnect":Endpoint.Disconnect();break;
                default:throw new ArgumentException("Operation");
            }
            return Endpoint.Inspect();
        }
    }
    internal void Remote(string action,string id)
    {
        // Called under the same gate as Studio and Tick. Use the normal receipt and domain path.
        var payload=JsonSerializer.SerializeToElement(new {equipmentId="etch-a",@operator="hsms",reason=action});
        ApplyCore(action,new(id,Id,revision,payload),(_,_)=>throw new InvalidOperationException());
    }
}
