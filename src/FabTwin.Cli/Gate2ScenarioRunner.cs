using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Cim.Mcs;
using FabTwin.Cim.Mes;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Eap;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.Persistence;
using FabTwin.ProcessControl;
using FabTwin.Simulation;

namespace FabTwin.Cli;

internal static partial class Gate2ScenarioRunner
{
    private const string ModelVersion = "gate2-virtual-equipment-v1";
    private const string InitializationSource = "gate2-seed";

    internal static int Run(string scenarioPath, string journalPath)
    {
        var configuration = Gate2ScenarioConfiguration.Load(scenarioPath);
        var result = ExecuteModel(configuration, ModelVersion, CanonicalJson.Hash(configuration), journalPath);
        return Report(result.Checkpoint, result.Position, result.Diagnostics);
    }

    internal static int Replay(string journalPath)
    {
        var result = ReplayModel(journalPath, ModelVersion);
        return Report(result.Checkpoint, result.Position, result.Diagnostics);
    }

    private static ScenarioRun ExecuteModel(Gate2ScenarioConfiguration configuration, string modelVersion,
        string scenarioHash, string journalPath, FleetDefinition? fleetDefinition = null)
    {
        using var session = CreateSession(configuration, modelVersion, scenarioHash, journalPath, fleetDefinition);
        return session.Complete();
    }

    private static SimulationSession CreateSession(Gate2ScenarioConfiguration configuration, string modelVersion,
        string scenarioHash, string journalPath, FleetDefinition? fleetDefinition = null,
        Gate3bScenarioConfiguration? production = null, string? snapshotPath = null, FaultExperiment? experiment = null,
        bool interactive = false)
    {
        var (handlers, reducer, planners) = CreateModel(configuration.RecipeCatalog, fleetDefinition is not null, production is not null);
        var commands = BuildCommands(configuration, fleetDefinition, production);
        var gate = production is not null ? "Gate 3B" : fleetDefinition is not null ? "Gate 3A" : "Gate 2";
        foreach (var command in commands)
            if (!handlers.ContainsKey(command.Type))
                throw new ScenarioConfigurationException($"Unknown {gate} command '{command.Type}'.");

        var manifest = new RunManifest(SimulationEngine.SchemaVersion, scenarioHash,
            CanonicalJson.Hash(SimulationState.Empty), SimulationEngine.KernelVersion, SimulationEngine.RandomAlgorithm,
            configuration.Seed, SimulationEngine.TimeUnit, configuration.MaxEventsPerTime, configuration.MaxDelta,
            modelVersion);

        var diagnostics = new RunDiagnostics();
        StoredSnapshot? snapshot = null;
        if (snapshotPath is not null)
        {
            snapshot = new JsonSnapshotStore(snapshotPath).Load();
            var log = JsonlJournal.Read(journalPath);
            if (log.HasIncompleteTail || log.Manifest != manifest || snapshot.Position != log.Position ||
                (experiment is null) != (snapshot.ExperimentState is null) ||
                !log.Entries.Take(commands.Length).Where(e => e.Record.Kind == CommitKind.Input).Select(e => CanonicalJson.Hash(e.Record.Input))
                    .SequenceEqual(commands.Select(c => CanonicalJson.Hash(c))))
                throw new InvalidDataException("Production checkpoint scenario, input stream or journal boundary mismatch.");
            var history = log.Entries.Skip(commands.Length).Select(entry => entry.Record);
            if (experiment is not null)
                experiment.Restore(history, snapshot);
            else if (history.Any(record => record.Kind == CommitKind.Input &&
                (!interactive || record.Input?.CommandId.StartsWith("live/", StringComparison.Ordinal) != true)))
                throw new InvalidDataException("Unexpected external input after production initialization.");
            var prefix = SimulationReplay.Restore(null, log.Entries.Select(e => e.Record), reducer,
                (record, _) => diagnostics.Observe(record));
            if (CanonicalJson.Hash(prefix) != CanonicalJson.Hash(snapshot.Checkpoint))
                throw new InvalidDataException("Production checkpoint differs from its committed journal prefix.");
        }
        var files = snapshot is null ? JsonlJournal.Create(journalPath, manifest)
            : JsonlJournal.OpenForAppend(journalPath, snapshot.Position, rejectIncompleteTail: true);
        try
        {
            var journal = new TrackingJournal(files, diagnostics);
            var engine = new SimulationEngine(manifest, journal, handlers, reducer, snapshot?.Checkpoint, planners);
            if (snapshot is null)
                foreach (var command in commands)
                    engine.Submit(command);
            return new SimulationSession(engine, files, diagnostics, new SimTime(configuration.UntilMicroseconds));
        }
        catch
        {
            files.Dispose();
            throw;
        }
    }

    private static ScenarioRun ReplayModel(string journalPath, string modelVersion, bool fleetMode = false,
        Action<CommitRecord, SimulationState>? onCommit = null, bool productionMode = false,
        Stopwatch? readTimer = null)
    {
        readTimer?.Start();
        var journal = JsonlJournal.Read(journalPath);
        readTimer?.Stop();
        if (productionMode && journal.HasIncompleteTail)
            throw new InvalidDataException("The production journal has an incomplete tail.");
        if (journal.Manifest.ModelVersion != modelVersion ||
            journal.Manifest.SchemaVersion != SimulationEngine.SchemaVersion ||
            journal.Manifest.KernelVersion != SimulationEngine.KernelVersion ||
            journal.Manifest.RandomAlgorithm != SimulationEngine.RandomAlgorithm ||
            journal.Manifest.TimeUnit != SimulationEngine.TimeUnit ||
            journal.Manifest.InitialStateHash != CanonicalJson.Hash(SimulationState.Empty))
            throw new InvalidDataException(productionMode ? "The journal manifest is incompatible with the Gate 3B production model."
                : fleetMode ? "The journal manifest is incompatible with the Gate 3A fleet model."
                    : "The journal manifest is incompatible with the Gate 2 virtual equipment model.");

        var (_, reducer, _) = CreateModel(fleetMode: fleetMode, productionMode: productionMode);
        var checkpoint = onCommit is null
            ? SimulationReplay.Restore(null, journal.Entries.Select(entry => entry.Record), reducer)
            : SimulationReplay.Restore(null, journal.Entries.Select(entry => entry.Record), reducer, onCommit);
        var diagnostics = new RunDiagnostics();
        foreach (var entry in journal.Entries)
            diagnostics.Observe(entry.Record);
        return new ScenarioRun(checkpoint, journal.Position, diagnostics);
    }

    private static (IReadOnlyDictionary<string, ICommandHandler>, IStateReducer, ImmutableArray<IDispatchPlanner>) CreateModel(
        ImmutableArray<string>? recipes = null, bool fleetMode = false, bool productionMode = false)
    {
        var material = new MaterialModule();
        var equipment = new EquipmentModule(material, new EapReportLink(),
            recipes is { } catalog ? new CatalogValidator(catalog) : null, productionMode) { BlockAfterReturn = productionMode ? EtchBridge.Block : null, StartBlocked = productionMode ? QueueProjection.Blocked : null, RecipeAuthority = productionMode ? new RecipeGateway() : null };
        var eap = new EapModule(equipment);
        var handlers = ImmutableDictionary.CreateBuilder<string, ICommandHandler>(StringComparer.Ordinal);
        handlers.AddRange(material.Handlers);
        handlers.AddRange(equipment.Handlers);
        handlers.AddRange(eap.Handlers);
        if (fleetMode)
        {
            var fleet = new FleetModule(material, equipment);
            var mcs = new McsModule(fleet);
            handlers.AddRange(fleet.Handlers);
            handlers.AddRange(mcs.Handlers);
            if (productionMode)
            {
                var rms = new RecipeModule();
                handlers.Add(RecipeModule.Publish,rms);
                handlers.Add(RecipeModule.Withdraw,rms);
                var mes = new MesModule(material, new Gate3bDispatchResources());
                var host = new ProductionHostBoundary(mes);
                foreach (var type in mes.Handlers.Keys)
                    handlers.Add(type, host);
                foreach (var type in handlers.Keys.ToArray())
                    handlers[type] = new LiveFaultRules.Observe(new EtchBridge(handlers[type]));
                var etch=new EtchModule();
                foreach(var type in new[]{EtchModule.Configure,EtchModule.Inject,EtchModule.Sample,EtchModule.Measure,EtchModule.Evaluate})
                    handlers.Add(type,etch);
                handlers.Add(LiveFaultRules.Arm, new LiveFaultRules());
                return (handlers.ToImmutable(), new ScenarioReducer(material, new EquipmentReducer(), fleet, eap, "fleet", mcs, mes),
                    [mcs, host, fleet]);
            }
            return (handlers.ToImmutable(), new ScenarioReducer(material, new EquipmentReducer(), fleet, eap, "fleet", mcs),
                [mcs, fleet]);
        }

        var amhs = new AmhsModule(material, equipment);
        handlers.AddRange(amhs.Handlers);
        return (handlers.ToImmutable(), new ScenarioReducer(material, new EquipmentReducer(), amhs, eap, "amhs"), []);
    }

    private static ImmutableArray<CommandEnvelope> BuildCommands(Gate2ScenarioConfiguration configuration, FleetDefinition? fleet,
        Gate3bScenarioConfiguration? production)
    {
        string source = production is not null ? ProductionInitializationSource : fleet is null ? InitializationSource : FleetInitializationSource;
        var commands = ImmutableArray.CreateBuilder<CommandEnvelope>();
        commands.Add(Seed("seed/material", MaterialModule.SeedCommand, MaterialModule.StateKey, configuration.Material, source));
        foreach (var equipment in configuration.Equipment)
            commands.Add(Seed($"seed/equipment/{equipment.Id.Value}", EquipmentCommands.Configure, equipment.Id.Value, equipment, source));
        if (fleet is not null)
            commands.Add(Seed("seed/fleet", FleetCommands.Configure, FleetModule.StateKey, fleet, source));
        if (configuration.Amhs is { } amhs)
            commands.Add(Seed("seed/amhs", AmhsCommands.Configure, AmhsModule.StateKey, amhs, source));
        if (configuration.Eap is { } eap)
            commands.Add(Seed("seed/eap", EapModule.Configure, EapModule.StateKey, eap, source));
        if (production is not null)
        {
            if (production.Rms is { } catalog)
                commands.Add(Seed("seed/rms",RecipeModule.Publish,RecipeState.Key,catalog,source));
            if(production.ProcessControl is {} profile)
            {
                var release=production.Rms!.Releases.Single(r=>r.Body.Id==profile.Recipe && r.Body.Revision==profile.Revision);
                commands.Add(Seed("seed/etch",EtchModule.Configure,EtchState.Key,new EtchSeed(profile,configuration.Seed,release),source));
            }
            commands.Add(Seed("seed/mes", MesCommands.Configure, MesModule.StateKey, production.Mes, source));
            foreach (var lot in production.Lots)
                commands.Add(Seed($"seed/lot/{lot.Id}", MesCommands.Admit, MesModule.StateKey, lot, source));
        }

        foreach (var command in configuration.Commands)
        {
            if (command.Type is EtchModule.Configure or EtchModule.Measure or EtchModule.Sample or EtchModule.Evaluate or RecipeModule.Publish or MaterialModule.SeedCommand or MaterialModule.AdmitCommand or LiveFaultRules.Arm or EquipmentCommands.Configure or AmhsCommands.Configure or
                EquipmentCommands.Finish or EquipmentCommands.CompleteTransfer or "equipment.advance-job" or "amhs.advance" or "amhs.timeout" or
                "equipment.batch.evaluate" or "equipment.metrology.finish" ||
                command.Type.StartsWith("eap.", StringComparison.Ordinal) && command.Type != EapModule.Send &&
                    !(production != null && command.Type == EapModule.ArmFault) ||
                command.Type.StartsWith("fleet.", StringComparison.Ordinal) && !IsExternalFleetCommand(command.Type) ||
                command.Type.StartsWith("mcs.", StringComparison.Ordinal) && !IsExternalMcsCommand(command.Type) ||
                command.Type.StartsWith("mes.", StringComparison.Ordinal) &&
                    (production is null || !IsExternalProductionCommand(command.Type)))
                throw new ScenarioConfigurationException($"'{command.Type}' must come from the configured model or an internal timer.");
            commands.Add(command);
        }
        return commands.ToImmutable();
    }

    private static CommandEnvelope Seed<T>(string id, string type, string target, T payload, string source) =>
        new(id, type, 1, target, source, default, EventPhase.Completion,
            CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(payload)));

    private static int Report(SimulationCheckpoint checkpoint, JournalPosition position, RunDiagnostics diagnostics)
    {
        var equipment = checkpoint.State.Values.Where(pair => pair.Key.StartsWith("equipment/", StringComparison.Ordinal))
            .Select(pair => CanonicalJson.Deserialize<EquipmentState>(pair.Value)).ToArray();
        var material = checkpoint.State.Get(MaterialModule.StateKey) is { } ledger
            ? CanonicalJson.Deserialize<MaterialState>(ledger) : MaterialState.Empty;
        var amhs = checkpoint.State.Get(AmhsModule.StateKey) is { } transportState
            ? CanonicalJson.Deserialize<AmhsState>(transportState) : null;
        var transport = amhs?.Active;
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
                ledger.ProcessJobs.Any(job => job.Status is ProcessJobStatus.Created or ProcessJobStatus.Queued or ProcessJobStatus.Running)) ||
            host?.Transactions.Any(transaction => transaction.State == HostRequestState.Pending) == true ||
            behaviors.Any(EquipmentModule.IsSpecialBusy);

        // A refusal or missing reply describes a request, even if later work succeeds.
        // The run status follows accepted work and any state still requiring recovery.
        bool failed = diagnostics.RejectedInitializationCommands > 0 || jobs.Any(ledger =>
            ledger.ControlJobs.Any(job => job.Status is ControlJobStatus.Failed or ControlJobStatus.Aborted) ||
            ledger.ProcessJobs.Any(job => job.Status is ProcessJobStatus.Failed or ProcessJobStatus.Aborted)) ||
            behaviors.Any(state => state.Batches.Any(batch => batch.Status is SpecialRunStatus.Expired or SpecialRunStatus.Aborted) ||
                state.Samples.Any(sample => sample.Status == SpecialRunStatus.Aborted));
        string status = failed ? "failed"
            : recoveryRequired ? "recoverable"
            : !checkpoint.Pending.IsEmpty ? "stopped-at-horizon"
            : unfinished ? "deadlocked"
            : "completed";

        Console.WriteLine(Encoding.UTF8.GetString(CanonicalJson.Serialize(new
        {
            status,
            rejectedCommands = diagnostics.RejectedCommands,
            rejectedInitializationCommands = diagnostics.RejectedInitializationCommands,
            hostRejectedRequests = host?.Transactions.Count(transaction => transaction.State == HostRequestState.Rejected) ?? 0,
            hostTimedOutRequests = host?.Transactions.Count(transaction => transaction.State == HostRequestState.TimedOut) ?? 0,
            e84RecoveryEvents = diagnostics.E84RecoveryEvents,
            cancelledTransfers = amhs?.Executions.Count(execution => execution.Phase == TransferPhase.Cancelled) ?? 0,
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

    private sealed class TrackingJournal(ICommitJournal journal, RunDiagnostics diagnostics) : ICommitJournal
    {
        public JournalPosition Position => journal.Position;

        public JournalPosition Append(CommitRecord record)
        {
            var position = journal.Append(record);
            diagnostics.Observe(record);
            return position;
        }
    }

    private sealed class RunDiagnostics
    {
        public CommitRecord? LastCommit { get; private set; }
        public long RejectedCommands { get; private set; }
        public long RejectedInitializationCommands { get; private set; }
        public long E84RecoveryEvents { get; private set; }

        public void Observe(CommitRecord record)
        {
            LastCommit = record;
            E84RecoveryEvents += record.Facts.Count(fact => fact.Module == "amhs" && fact.Type == AmhsModule.RecoveryRequiredFact);
            if (record.Kind != CommitKind.Execution || record.Outcome != CommitOutcome.Rejected ||
                record.Trigger?.Command is not { CausationId: null } command)
                return;

            if (command.Source is InitializationSource or FleetInitializationSource or ProductionInitializationSource)
                RejectedInitializationCommands++;
            else
                RejectedCommands++;
        }
    }

    private sealed class CatalogValidator(ImmutableArray<string> recipes) : IJobRecipeValidator
    {
        public string? Validate(IReadView view, EquipmentId equipment, string recipeId) =>
            recipes.Contains(recipeId, StringComparer.Ordinal) ? null : "The recipe is not present in the scenario catalog.";
    }

    private sealed record ScenarioRun(SimulationCheckpoint Checkpoint, JournalPosition Position, RunDiagnostics Diagnostics);

    private sealed class ScenarioReducer(IStateReducer material, IStateReducer equipment,
        IStateReducer amhs, IStateReducer eap, string transportModule, IStateReducer? mcs = null, IStateReducer? mes = null) : IStateReducer
    {
        private readonly RecipeModule rms = new();
        public SimulationState Apply(Fact fact, SimulationState state) => fact.Module switch
        {
            "etch" when mes is not null => EtchModule.Apply(fact,state),
            "rms" when mes is not null => rms.Apply(fact,state),
            "material" => material.Apply(fact, state),
            "equipment" => QueueProjection.Observe(fact,equipment.Apply(fact, state)),
            "mcs" when mcs is not null => mcs.Apply(fact, state),
            "mes" when mes is not null => mes.Apply(fact, state),
            "engineering" when mes is not null => LiveFaultRules.Apply(fact, state),
            _ when fact.Module == transportModule => amhs.Apply(fact, state),
            "eap" => eap.Apply(fact, state),
            _ => throw new InvalidDataException($"The scenario reducer cannot apply '{fact.Module}' facts.")
        };
    }
}
