using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Eap;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.Persistence;
using FabTwin.Simulation;

namespace FabTwin.Cli;

internal static class Gate2ScenarioRunner
{
    private const string ModelVersion = "gate2-virtual-equipment-v1";

    internal static int Run(string scenarioPath, string journalPath)
    {
        var configuration = Gate2ScenarioConfiguration.Load(scenarioPath);
        var (handlers, reducer) = CreateModel(configuration.RecipeCatalog);
        var commands = BuildCommands(configuration);
        foreach (var command in commands)
            if (!handlers.ContainsKey(command.Type))
                throw new ScenarioConfigurationException($"Unknown Gate 2 command '{command.Type}'.");

        var manifest = new RunManifest(SimulationEngine.SchemaVersion, CanonicalJson.Hash(configuration),
            CanonicalJson.Hash(SimulationState.Empty), SimulationEngine.KernelVersion, SimulationEngine.RandomAlgorithm,
            configuration.Seed, SimulationEngine.TimeUnit, configuration.MaxEventsPerTime, configuration.MaxDelta,
            ModelVersion);

        using var files = JsonlJournal.Create(journalPath, manifest);
        var journal = new TrackingJournal(files);
        var engine = new SimulationEngine(manifest, journal, handlers, reducer);
        foreach (var command in commands)
            engine.Submit(command);
        engine.RunUntil(new SimTime(configuration.UntilMicroseconds));
        return Report(engine.GetCheckpoint(), journal.Position, journal.RejectedCommands);
    }

    internal static int Replay(string journalPath)
    {
        var journal = JsonlJournal.Read(journalPath);
        if (journal.Manifest.ModelVersion != ModelVersion ||
            journal.Manifest.SchemaVersion != SimulationEngine.SchemaVersion ||
            journal.Manifest.KernelVersion != SimulationEngine.KernelVersion ||
            journal.Manifest.RandomAlgorithm != SimulationEngine.RandomAlgorithm ||
            journal.Manifest.TimeUnit != SimulationEngine.TimeUnit ||
            journal.Manifest.InitialStateHash != CanonicalJson.Hash(SimulationState.Empty))
            throw new InvalidDataException("The journal manifest is incompatible with the Gate 2 virtual equipment model.");

        var (_, reducer) = CreateModel();
        var checkpoint = SimulationReplay.Restore(null, journal.Entries.Select(entry => entry.Record), reducer);
        return Report(checkpoint, journal.Position, journal.Entries.Count(entry => IsRejectedExternal(entry.Record)));
    }

    private static (IReadOnlyDictionary<string, ICommandHandler>, IStateReducer) CreateModel(ImmutableArray<string>? recipes = null)
    {
        var material = new MaterialModule();
        var equipment = new EquipmentModule(material, new EapReportLink(), recipes is { } catalog ? new CatalogValidator(catalog) : null);
        var amhs = new AmhsModule(material, equipment);
        var eap = new EapModule(equipment);
        var handlers = ImmutableDictionary.CreateBuilder<string, ICommandHandler>(StringComparer.Ordinal);
        handlers.AddRange(material.Handlers);
        handlers.AddRange(equipment.Handlers);
        handlers.AddRange(amhs.Handlers);
        handlers.AddRange(eap.Handlers);
        return (handlers.ToImmutable(), new Gate2Reducer(material, new EquipmentReducer(), amhs, eap));
    }

    private static ImmutableArray<CommandEnvelope> BuildCommands(Gate2ScenarioConfiguration configuration)
    {
        var commands = ImmutableArray.CreateBuilder<CommandEnvelope>();
        commands.Add(Seed("seed/material", MaterialModule.SeedCommand, MaterialModule.StateKey, configuration.Material));
        foreach (var equipment in configuration.Equipment)
            commands.Add(Seed($"seed/equipment/{equipment.Id.Value}", EquipmentCommands.Configure, equipment.Id.Value, equipment));
        if (configuration.Amhs is { } amhs)
            commands.Add(Seed("seed/amhs", AmhsCommands.Configure, AmhsModule.StateKey, amhs));
        if (configuration.Eap is { } eap)
            commands.Add(Seed("seed/eap", EapModule.Configure, EapModule.StateKey, eap));

        foreach (var command in configuration.Commands)
        {
            if (command.Type is MaterialModule.SeedCommand or EquipmentCommands.Configure or AmhsCommands.Configure or
                EquipmentCommands.Finish or EquipmentCommands.CompleteTransfer or "equipment.advance-job" or "amhs.advance" or "amhs.timeout" or
                "equipment.batch.evaluate" or "equipment.metrology.finish" ||
                command.Type.StartsWith("eap.", StringComparison.Ordinal) && command.Type != EapModule.Send)
                throw new ScenarioConfigurationException($"'{command.Type}' must come from the configured model or an internal timer.");
            commands.Add(command);
        }
        return commands.ToImmutable();
    }

    private static CommandEnvelope Seed<T>(string id, string type, string target, T payload) =>
        new(id, type, 1, target, "gate2-seed", default, EventPhase.Completion,
            CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(payload)));

    private static bool IsRejectedExternal(CommitRecord record) =>
        record.Kind == CommitKind.Execution && record.Outcome == CommitOutcome.Rejected &&
        record.Trigger?.Command.CausationId is null;

    private static int Report(SimulationCheckpoint checkpoint, JournalPosition position, int rejected)
    {
        var equipment = checkpoint.State.Values.Where(pair => pair.Key.StartsWith("equipment/", StringComparison.Ordinal))
            .Select(pair => CanonicalJson.Deserialize<EquipmentState>(pair.Value)).ToArray();
        var material = checkpoint.State.Get(MaterialModule.StateKey) is { } ledger
            ? CanonicalJson.Deserialize<MaterialState>(ledger) : MaterialState.Empty;
        var transport = checkpoint.State.Get(AmhsModule.StateKey) is { } amhs
            ? CanonicalJson.Deserialize<AmhsState>(amhs).Active : null;
        var jobs = equipment.Select(tool => checkpoint.State.Get(EquipmentJobs.Key(tool.Definition.Id)))
            .OfType<JsonElement>().Select(CanonicalJson.Deserialize<EquipmentJobs>).ToArray();
        var host = checkpoint.State.Get(EapModule.StateKey) is { } link ? CanonicalJson.Deserialize<EapState>(link) : null;
        var behaviors = equipment.Select(tool => checkpoint.State.Get(BehaviorState.Key(tool.Definition.Id)))
            .OfType<JsonElement>().Select(CanonicalJson.Deserialize<BehaviorState>).ToArray();
        bool recoveryRequired = equipment.Any(tool =>
            tool.Chambers.Any(chamber => chamber.Work?.IsPaused == true) ||
            tool.LoadPorts.Any(port => port.Recovery == PortRecovery.Required)) ||
            transport?.Phase == TransferPhase.RecoveryRequired ||
            behaviors.Any(state => state.Samples.Any(sample => sample.Status == SpecialRunStatus.RecoveryRequired));
        bool unfinished = equipment.Any(tool => tool.Chambers.Any(chamber => chamber.Work is not null) ||
            tool.Robots.Any(robot => robot.Transfer is not null)) || !material.WaferReservations.IsEmpty ||
            transport is not null || !material.CarrierReservations.IsEmpty ||
            jobs.Any(ledger => ledger.ControlJobs.Any(job => job.Status is ControlJobStatus.Running or ControlJobStatus.Queued) ||
                ledger.ProcessJobs.Any(job => job.Status == ProcessJobStatus.Created)) ||
            host?.Transactions.Any(transaction => transaction.State == HostRequestState.Pending) == true ||
            behaviors.Any(EquipmentModule.IsSpecialBusy);

        bool failed = rejected > 0 || jobs.Any(ledger => ledger.ControlJobs.Any(job =>
            job.Status is ControlJobStatus.Failed or ControlJobStatus.Aborted)) ||
            host?.Transactions.Any(transaction => transaction.State is HostRequestState.Rejected or HostRequestState.TimedOut) == true ||
            behaviors.Any(state => state.Batches.Any(batch => batch.Status == SpecialRunStatus.Expired) ||
                state.Samples.Any(sample => sample.Status == SpecialRunStatus.Aborted));
        string status = failed ? "failed"
            : recoveryRequired ? "recoverable"
            : !checkpoint.Pending.IsEmpty ? "stopped-at-horizon"
            : unfinished ? "deadlocked"
            : "completed";

        Console.WriteLine(Encoding.UTF8.GetString(CanonicalJson.Serialize(new
        {
            status,
            rejectedCommands = rejected,
            commitSequence = checkpoint.CommitSequence,
            nowMicroseconds = checkpoint.Now.Microseconds,
            pendingCount = checkpoint.Pending.Length,
            waferCount = material.Wafers.Length,
            carrierCount = material.Carriers.Length,
            completedControlJobs = jobs.Sum(ledger => ledger.ControlJobs.Count(job => job.Status == ControlJobStatus.Completed)),
            completedBatches = behaviors.Sum(state => state.Batches.Count(batch => batch.Status == SpecialRunStatus.Completed)),
            measurementCount = behaviors.Sum(state => state.Measurements.Length),
            processedWafers = behaviors.Sum(state => state.Usage.Sum(chamber => chamber.CompletedWafers)),
            degradedEquipment = equipment.Count(tool => tool.Health == EquipmentHealth.Degraded),
            stateHash = CanonicalJson.Hash(checkpoint.State),
            checkpointHash = CanonicalJson.Hash(checkpoint),
            journalHash = position.Hash
        })));
        return status == "completed" ? 0 : 4;
    }

    private sealed class TrackingJournal(ICommitJournal journal) : ICommitJournal
    {
        public JournalPosition Position => journal.Position;
        public int RejectedCommands { get; private set; }

        public JournalPosition Append(CommitRecord record)
        {
            var position = journal.Append(record);
            if (IsRejectedExternal(record))
                RejectedCommands++;
            return position;
        }
    }

    private sealed class CatalogValidator(ImmutableArray<string> recipes) : IJobRecipeValidator
    {
        public string? Validate(IReadView view, EquipmentId equipment, string recipeId) =>
            recipes.Contains(recipeId, StringComparer.Ordinal) ? null : "The recipe is not present in the scenario catalog.";
    }

    private sealed class Gate2Reducer(IStateReducer material, IStateReducer equipment, IStateReducer amhs, IStateReducer eap) : IStateReducer
    {
        public SimulationState Apply(Fact fact, SimulationState state) => fact.Module switch
        {
            "material" => material.Apply(fact, state),
            "equipment" => equipment.Apply(fact, state),
            "amhs" => amhs.Apply(fact, state),
            "eap" => eap.Apply(fact, state),
            _ => throw new InvalidDataException($"The Gate 2 reducer cannot apply '{fact.Module}' facts.")
        };
    }
}
