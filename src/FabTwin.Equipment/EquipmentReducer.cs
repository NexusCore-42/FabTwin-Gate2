using System.Collections.Immutable;
using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Equipment;

public sealed class EquipmentReducer : IStateReducer
{
    private static void VerifyRecipes(Fact fact, SimulationState state, EquipmentId id, RecipeState rms)
    {
        var prior=state.Get(EquipmentJobs.Key(id)) is { } value ? CanonicalJson.Deserialize<EquipmentJobs>(value) : EquipmentJobs.Empty;
        var next=CanonicalJson.Deserialize<EquipmentJobs>(fact.Payload);
        foreach(var pj in next.ProcessJobs)
        {
            var old=prior.ProcessJobs.SingleOrDefault(p=>p.Id==pj.Id);
            var release=rms.Find(pj.RecipeId);
            var cj=next.ControlJobs.SingleOrDefault(c=>c.Id==pj.ControlId);
            if (release==null || pj.RequestedDigest!=release.Digest || old!=null && old.RequestedDigest!=pj.RequestedDigest ||
                old?.Snapshot!=null && old.Snapshot!=pj.Snapshot ||
                cj?.Status is ControlJobStatus.Running or ControlJobStatus.Completed && pj.Snapshot==null)
                throw new InvalidDataException("Missing or changed RMS binding");
            if (pj.Snapshot is { } s && (s.ProcessJobId!=pj.Id || s.ControlJobId!=pj.ControlId ||
                s.Body!=release.Body || s.Digest!=release.Digest || s.Body.Equipment!=id.Value ||
                old?.Snapshot==null && (s.BoundAt!=fact.OccurredAt || !rms.Available(release) || cj?.Status!=ControlJobStatus.Running)))
                throw new InvalidDataException("Invalid recipe snapshot");
        }
    }

    public SimulationState Apply(Fact fact, SimulationState state)
    {
        if (fact.Module != "equipment")
            return state;

        var id = new EquipmentId(fact.Subject);
        string key = EquipmentState.Key(id);
        if (fact.Type == EquipmentFacts.Configured)
        {
            if (state.Get(key) is not null)
                throw new InvalidDataException($"Equipment '{id.Value}' is already registered.");
            var definition = CanonicalJson.Deserialize<EquipmentDefinition>(fact.Payload);
            if (definition.Id != id || EquipmentModule.Validate(definition) is not null)
                throw new InvalidDataException("Invalid equipment configuration fact.");
            return state.Set(key, Encode(EquipmentState.Create(definition)));
        }

        var equipment = state.Get(key) is { } value ? CanonicalJson.Deserialize<EquipmentState>(value) :
            throw new InvalidDataException($"Unknown equipment '{id.Value}'.");

        if (fact.Type == LockEnvironment.Changed)
        {
            var next = CanonicalJson.Deserialize<LockEnvironment>(fact.Payload);
            if (equipment.Environment?.ValidSuccessor(next, equipment) != true)
                throw new InvalidDataException("Invalid pressure, door or transfer permit transition.");
            return state.Set(key, Encode(equipment with { Environment = next }));
        }
        if (fact.Type == EquipmentModule.FaultRecorded)
        {
            var item = CanonicalJson.Deserialize<FaultInstance>(fact.Payload);
            var history = equipment.FaultHistory ?? [];
            var old = history.SingleOrDefault(f => f.Id == item.Id);
            if (item.Equipment != id || item.Version != (old?.Version ?? 0) + 1 ||
                old is not null && (old.ClearedAt != null || old.Cause != item.Cause ||
                old.Chamber != item.Chamber || old.RaisedAt != item.RaisedAt))
                throw new InvalidDataException("Invalid fault instance or revision.");
            return state.Set(key, Encode(equipment with { FaultHistory = old is null ? history.Add(item) : history.Replace(old, item) }));
        }
        if (fact.Type == EquipmentModule.CarrierVerifiedFact)
        {
            var verification = CanonicalJson.Deserialize<EquipmentModule.CarrierVerification>(fact.Payload);
            return state.Set(EquipmentModule.VerificationKey(id, verification.Port), fact.Payload);
        }
        if (fact.Type == EquipmentModule.WaferObservedFact)
        {
            var observation = CanonicalJson.Deserialize<WaferObservation>(fact.Payload);
            string historyKey = EquipmentModule.HistoryKey(id, observation.Wafer);
            var history = state.Get(historyKey) is { } prior
                ? CanonicalJson.Deserialize<ImmutableArray<WaferObservation>>(prior) : [];
            return state.Set(historyKey, CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(history.Add(observation))));
        }
        if (fact.Type is EquipmentModule.JobCreatedFact or EquipmentModule.JobChangedFact)
        {
            if (state.Get(RecipeState.Key) is { } rms)
                VerifyRecipes(fact,state,id,CanonicalJson.Deserialize<RecipeState>(rms));
            return state.Set(EquipmentJobs.Key(id), fact.Payload);
        }
        if (fact.Type is EquipmentModule.BatchUpdatedFact or EquipmentModule.SamplingUpdatedFact or
            EquipmentModule.MeasurementRecordedFact or EquipmentModule.UsageChangedFact)
            return ApplyBehavior(state, id, fact);

        equipment = fact.Type switch
        {
            EquipmentFacts.SetupStarted or EquipmentFacts.SetupCompleted or EquipmentFacts.ProcessingStarted or EquipmentFacts.ProcessingPhaseCompleted
                or EquipmentFacts.ProcessingCompleted or EquipmentFacts.ChamberFaultRaised or EquipmentFacts.ChamberFaultCleared
                or EquipmentFacts.WorkPaused or EquipmentFacts.WorkResumed or EquipmentModule.JobWorkAbortedFact
                or EquipmentModule.ServiceStartedFact or EquipmentModule.ServiceCompletedFact => UpdateChamber(equipment, fact),
            EquipmentFacts.WaferTransferStarted or EquipmentFacts.WaferTransferCompleted or EquipmentFacts.TransferProgress
                or EquipmentFacts.WaferTransferPaused or EquipmentFacts.WaferTransferResumed => UpdateRobot(equipment, fact),
            EquipmentFacts.EquipmentFaultChanged => equipment with
            {
                Faults = CanonicalJson.Deserialize<EquipmentFaultsChanged>(fact.Payload).Faults
            },
            EquipmentFacts.ControlChanged => equipment with
            {
                Control = CanonicalJson.Deserialize<SetEquipmentControl>(fact.Payload).Control
            },
            EquipmentFacts.MaintenanceChanged => equipment with
            {
                Maintenance = CanonicalJson.Deserialize<SetEquipmentMaintenance>(fact.Payload).Maintenance
            },
            EquipmentModule.E84PortChanged => UpdatePort(equipment, fact),
            _ => throw new InvalidDataException($"Unknown equipment fact '{fact.Type}'.")
        };
        return state.Set(key, Encode(equipment));
    }

    private static SimulationState ApplyBehavior(SimulationState state, EquipmentId equipment, Fact fact)
    {
        var key = BehaviorState.Key(equipment);
        var behavior = state.Get(key) is { } existing ? CanonicalJson.Deserialize<BehaviorState>(existing) : BehaviorState.Empty;
        switch (fact.Type)
        {
            case EquipmentModule.BatchUpdatedFact:
                var batch = CanonicalJson.Deserialize<BatchRun>(fact.Payload);
                var priorBatch = behavior.Batches.SingleOrDefault(item => item.Id == batch.Id);
                behavior = behavior with { Batches = priorBatch is null ? behavior.Batches.Add(batch) : behavior.Batches.Replace(priorBatch, batch) };
                break;
            case EquipmentModule.SamplingUpdatedFact:
                var sample = CanonicalJson.Deserialize<SamplingRun>(fact.Payload);
                var priorSample = behavior.Samples.SingleOrDefault(item => item.Id == sample.Id);
                behavior = behavior with { Samples = priorSample is null ? behavior.Samples.Add(sample) : behavior.Samples.Replace(priorSample, sample) };
                break;
            case EquipmentModule.MeasurementRecordedFact:
                behavior = behavior with { Measurements = behavior.Measurements.Add(CanonicalJson.Deserialize<Measurement>(fact.Payload)) };
                break;
            case EquipmentModule.UsageChangedFact:
                behavior = behavior.With(CanonicalJson.Deserialize<ChamberUsage>(fact.Payload));
                break;
        }
        return state.Set(key, CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(behavior)));
    }

    private static EquipmentState UpdatePort(EquipmentState equipment, Fact fact)
    {
        var updated = CanonicalJson.Deserialize<LoadPortState>(fact.Payload);
        var prior = equipment.LoadPorts.SingleOrDefault(port => port.Definition.Id == updated.Definition.Id) ??
            throw new InvalidDataException("Unknown port in the equipment handoff fact.");
        return equipment with { LoadPorts = equipment.LoadPorts.Replace(prior, updated) };
    }

    private static EquipmentState UpdateChamber(EquipmentState equipment, Fact fact)
    {
        var change = CanonicalJson.Deserialize<ChamberChanged>(fact.Payload);
        var previous = equipment.Chambers.SingleOrDefault(chamber => chamber.Definition.Id == change.Chamber.Definition.Id);
        if (change.Equipment != equipment.Definition.Id || previous is null)
            throw new InvalidDataException("An equipment fact targets an unknown chamber.");
        return equipment with { Chambers = equipment.Chambers.Replace(previous, change.Chamber) };
    }

    private static EquipmentState UpdateRobot(EquipmentState equipment, Fact fact)
    {
        var change = CanonicalJson.Deserialize<RobotChanged>(fact.Payload);
        var previous = equipment.Robots.SingleOrDefault(robot => robot.Definition.Id == change.Robot.Definition.Id);
        if (change.Equipment != equipment.Definition.Id || previous is null)
            throw new InvalidDataException("An equipment fact targets an unknown robot.");
        return equipment with { Robots = equipment.Robots.Replace(previous, change.Robot) };
    }

    private static JsonElement Encode(EquipmentState equipment)
    {
        using var document = JsonDocument.Parse(CanonicalJson.Serialize(equipment));
        return document.RootElement.Clone();
    }
}
