using System.Collections.Immutable;

namespace FabTwin.Contracts.Gate2;

// Local simulation contract. The hash covers identity, qualification and executable parameters.
public sealed record RecipeBody(string Id, int Revision, string Product, string Operation,
    string Equipment, string Chamber, long DurationUs);
public sealed record RecipeRelease(RecipeBody Body, string Digest, bool Approved);
public sealed record RecipeCatalog(ImmutableArray<RecipeRelease> Releases, int SelectedRevision);
public sealed record RecipeSnapshot(RecipeBody Body, string Digest, string VisitId, string ProcessJobId,
    string ControlJobId, SimTime BoundAt);
public sealed record RecipeDenial(string Code, string Equipment, string Recipe, int Revision, string Job, SimTime At);
public sealed record WithdrawRecipe(string Id, int Revision, string Digest, string Actor, string Reason);
public sealed record RecipeWithdrawal(WithdrawRecipe Request, SimTime At);
public sealed record RecipeState(RecipeCatalog Catalog, ImmutableArray<RecipeWithdrawal> Withdrawals,
    ImmutableArray<RecipeDenial> Denials)
{
    public const string Key = "process-control/rms";
    public const string Denied = "RecipeDenied";
    public RecipeRelease? Find(string id) => Catalog.Releases.SingleOrDefault(r =>
        r.Body.Id == id && r.Body.Revision == Catalog.SelectedRevision);
    public bool Available(RecipeRelease release) => release.Approved &&
        !Withdrawals.Any(w=>w.Request.Id==release.Body.Id && w.Request.Revision==release.Body.Revision);
}

public interface IRecipeAuthority
{
    string? Request(IReadView view, EquipmentId equipment, CreateProcessJob job,
        out RecipeRelease? release, out string? visit);
}
