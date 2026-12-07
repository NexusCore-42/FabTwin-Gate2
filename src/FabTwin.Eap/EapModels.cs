using System.Collections.Immutable;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Eap;

public sealed record EapLink(SimDuration Delay, SimDuration Timeout, bool DuplicateMessages, string? DropResponseFor = null);
public enum HostRequestState { Pending, Accepted, Rejected, TimedOut }
public sealed record HostTransaction(EquipmentRequest Request, HostRequestState State, EquipmentResponse? Response);
public sealed record EapState(EapLink Link, ImmutableArray<HostTransaction> Transactions, ImmutableArray<string> ReportsSeen,
    ImmutableArray<CarrierObservation> Carriers, ImmutableArray<WaferObservation> Wafers,
    ImmutableArray<WaferObservation> SubstrateHistory)
{
    public ImmutableArray<JobObservation> Jobs { get; init; } = [];
}
