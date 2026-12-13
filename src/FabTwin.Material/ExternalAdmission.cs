using System.Collections.Immutable;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Material;

public sealed record ExternalAdmission(string AdmissionId, string Operator, string Reason, CarrierRecord Carrier,
    ImmutableArray<WaferRecord> Wafers);

public sealed partial class MaterialModule
{
    public const string AdmitCommand = "material.admit-external";
    public const string AdmissionFact = "ExternalMaterialAdmission";

    private sealed class AdmissionHandler(MaterialModule module) : ICommandHandler
    {
        public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
        {
            var receipt = CanonicalJson.Deserialize<ExternalAdmission>(command.Payload);
            if (command.CommandId != receipt.AdmissionId || command.Source != "studio/" + receipt.Operator)
                draft.Reject("Admission identity and operator must match the external input.");
            else if (AdmissionError(module.Read(view), receipt) is { } reason)
                draft.Reject(reason);
            else
                draft.Publish(new FactDraft(AdmissionFact, 1, StateKey, "material", command.Payload));
        }
    }

    private static string? AdmissionError(MaterialState state, ExternalAdmission receipt)
    {
        if (!ValidId(receipt.AdmissionId) || !ValidId(receipt.Operator) || string.IsNullOrWhiteSpace(receipt.Reason) ||
            receipt.Carrier is not { Location.Kind: CarrierLocationKind.StockerSlot } carrier ||
            receipt.Wafers.IsDefaultOrEmpty || receipt.Wafers.Length > carrier.Capacity ||
            receipt.Wafers.Any(w => w?.Location is not { Kind: WaferLocationKind.CarrierSlot } loc || loc.Owner != carrier.Id.Value))
            return "A traceable external admission with one stocked carrier and its complete wafer manifest is required.";
        if (state.Carriers.Any(c => c.Id == carrier.Id || c.Location == carrier.Location) ||
            state.CarrierReservations.Any(r => r.Source == carrier.Location || r.Destination == carrier.Location) ||
            receipt.Wafers.Any(w => state.FindWafer(w.Id) != null))
            return "The incoming carrier, storage slot or wafer identity is unavailable.";
        // Seed validation is applied only to the incoming manifest. Existing records have nonzero versions.
        return ValidateSeed(new([carrier], receipt.Wafers, [], state.CarrierPositions));
    }
}
