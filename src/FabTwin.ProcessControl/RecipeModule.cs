using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.ProcessControl;

public sealed class RecipeModule : ICommandHandler, IStateReducer
{
    public const string Publish = "rms.publish-catalog";
    public const string Withdraw = "rms.withdraw";
    public const string Published = "RecipeCatalogPublished";
    public const string Withdrawn = "RecipeWithdrawn";

    public static string? Invalid(RecipeCatalog catalog)
    {
        if (catalog.Releases.IsDefaultOrEmpty || catalog.SelectedRevision <= 0 ||
            catalog.Releases.Any(r => r?.Body == null || r.Body.Revision <= 0 ||
                new[]{r.Body.Id,r.Body.Product,r.Body.Operation,r.Body.Equipment,r.Body.Chamber}.Any(string.IsNullOrWhiteSpace)
                || CanonicalJson.Hash(r.Body) != r.Digest))
            return "RMS_INVALID_CONTENT";
        if (catalog.Releases.DistinctBy(r=>(r.Body.Id,r.Body.Revision)).Count()!=catalog.Releases.Length)
            return "RMS_DUPLICATE_REVISION";
        return null;
    }

    public static string? Check(RecipeState rms, string id, string tool, string product, string operation, out RecipeRelease? release)
    {
        release=rms.Find(id);
        if (release==null) return "RMS_VERSION_MISSING";
        if (release.Digest!=CanonicalJson.Hash(release.Body)) return "RMS_DIGEST_MISMATCH";
        if (!release.Approved) return "RMS_NOT_APPROVED";
        if (!rms.Available(release)) return "RMS_WITHDRAWN";
        if (release.Body.Equipment!=tool) return "RMS_TOOL_MISMATCH";
        if (release.Body.Product!=product || release.Body.Operation!=operation) return "RMS_OPERATION_MISMATCH";
        return null;
    }

    private static string? WithdrawalError(RecipeState state, WithdrawRecipe request)
    {
        var release=state.Catalog.Releases.SingleOrDefault(r=>r.Body.Id==request.Id && r.Body.Revision==request.Revision);
        return release==null || request.Digest!=release.Digest || !state.Available(release) ||
            string.IsNullOrWhiteSpace(request.Actor) || string.IsNullOrWhiteSpace(request.Reason) ? "RMS_INVALID_WITHDRAWAL" : null;
    }

    public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
    {
        var current=view.Get(RecipeState.Key);
        if (command.Type==Publish && current==null && command.CommandId=="seed/rms")
        {
            var catalog=CanonicalJson.Deserialize<RecipeCatalog>(command.Payload);
            if (Invalid(catalog) is { } error) draft.Reject(error);
            else draft.Publish(new(Published,1,RecipeState.Key,"rms",command.Payload));
            return;
        }
        if (command.Type==Withdraw && current is { } data)
        {
            var request=CanonicalJson.Deserialize<WithdrawRecipe>(command.Payload);
            if (WithdrawalError(CanonicalJson.Deserialize<RecipeState>(data),request) is { } error) draft.Reject(error);
            else draft.Publish(new(Withdrawn,1,RecipeState.Key,"rms",command.Payload));
            return;
        }
        draft.Reject("RMS_NOT_CONFIGURED_OR_ALREADY_PUBLISHED");
    }

    public SimulationState Apply(Fact fact, SimulationState state)
    {
        var data=state.Get(RecipeState.Key);
        RecipeState next;
        if (fact.Type==Published && data==null)
        {
            var catalog=CanonicalJson.Deserialize<RecipeCatalog>(fact.Payload);
            if (Invalid(catalog) is { } error) throw new InvalidDataException(error);
            next=new(catalog,[],[]);
        }
        else
        {
            if (data==null) throw new InvalidDataException("Missing RMS publication");
            var prior=CanonicalJson.Deserialize<RecipeState>(data.Value);
            switch (fact.Type)
            {
                case Withdrawn:
                    var request=CanonicalJson.Deserialize<WithdrawRecipe>(fact.Payload);
                    if (WithdrawalError(prior,request) is { } issue) throw new InvalidDataException(issue);
                    next=prior with { Withdrawals=prior.Withdrawals.Add(new(request,fact.OccurredAt)) };
                    break;
                case RecipeState.Denied:
                    var denial=CanonicalJson.Deserialize<RecipeDenial>(fact.Payload);
                    if (denial.At!=fact.OccurredAt || denial.Revision!=prior.Catalog.SelectedRevision)
                        throw new InvalidDataException("Invalid RMS denial evidence");
                    next=prior with { Denials=prior.Denials.Add(denial) };
                    break;
                default: throw new InvalidDataException("Unknown RMS fact");
            }
        }
        return state.Set(RecipeState.Key,CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(next)));
    }
}
