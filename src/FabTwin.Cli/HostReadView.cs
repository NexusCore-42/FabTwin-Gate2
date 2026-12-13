using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Cim.Mcs;
using FabTwin.Cim.Mes;
using FabTwin.Cim.Rtd;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Eap;
using FabTwin.Equipment;
using FabTwin.Material;

namespace FabTwin.Cli;

public sealed class AuditReadView(SimulationCheckpoint checkpoint) : IReadView
{
    public SimTime Now => checkpoint.Now;
    public long StateVersion => checkpoint.StateVersion;
    public JsonElement? Get(string key) => checkpoint.State.Get(key);
}

/// <summary>Command and planner scope. The independent audit retains the unfiltered committed checkpoint.</summary>
public sealed class HostReadView(IReadView source) : IDispatchView
{
    public SimTime Now => source.Now;
    public long StateVersion => source.StateVersion;
    public IResourceAuthorityView Authority { get; } = new ResourceAuthorityView(source);

    public JsonElement? Get(string key) => key switch
    {
        MesModule.StateKey or McsModule.StateKey or EapModule.StateKey or MaterialModule.StateKey => source.Get(key),
        _ => throw new UnauthorizedAccessException($"Host cannot access private state '{key}'.")
    };
}

internal sealed class ResourceAuthorityView(IReadView source) : IResourceAuthorityView
{
    public string? Validate(DispatchCandidate proposal, string recipe, CarrierLocation origin)
    {
        if (proposal.Equipment is not { } equipment || proposal.Port is not { } port || proposal.Rejection is not null)
            return "invalid-dispatch-proposal";
        return EquipmentModule.DispatchRejection(source, equipment, port, recipe)
            ?? FleetModule.DispatchRejection(source, equipment, port, origin);
    }
}

internal sealed class ProductionHostBoundary(MesModule mes) : ICommandHandler, IDispatchPlanner
{
    public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft) =>
        mes.Plan(command, new HostReadView(view), draft);

    public CommandEnvelope? Propose(IReadView view) => mes.Propose(new HostReadView(view));
}
