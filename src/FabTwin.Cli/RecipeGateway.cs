using FabTwin.Cim.Mes;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.ProcessControl;

namespace FabTwin.Cli;

// The composition root correlates a device request with its actual production visit.
// No product, operation or qualification is accepted from the browser.
internal sealed class RecipeGateway : IRecipeAuthority
{
    public string? Request(IReadView view, EquipmentId equipment, CreateProcessJob job,
        out RecipeRelease? release, out string? visit)
    {
        release = null;
        visit = null;
        if (view.Get(RecipeState.Key) is not { } data) return null;
        var state = CanonicalJson.Deserialize<RecipeState>(data);
        var mes = MesModule.Read(view);
        var current = mes?.Visits.SingleOrDefault(v=>v.ProcessJobId==job.JobId && v.Equipment==equipment);
        if (mes==null || current==null) return "RMS_VISIT_MISMATCH";
        var lot=mes.Lots.Single(l=>l.Definition.Id==current.LotId);
        var route=mes.Routes.Single(r=>r.Id==lot.Definition.RouteId && r.Revision==current.RouteRevision);
        if (lot.CurrentVisitId!=current.Id || lot.Definition.Carrier!=job.Carrier ||
            route.Operations[current.Index].RecipeId!=job.RecipeId ||
            !lot.Definition.Wafers.ToHashSet().SetEquals(job.Wafers))
            return "RMS_VISIT_MISMATCH";
        visit = current.Id;
        return RecipeModule.Check(state,job.RecipeId,equipment.Value,lot.Definition.Product,current.OperationId,out release);
    }
}
