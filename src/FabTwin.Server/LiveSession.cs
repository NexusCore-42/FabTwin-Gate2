using System.Diagnostics;
using System.Text.Json;
using FabTwin.Cim.Mes;
using FabTwin.Cli;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Amhs;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.Persistence;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Server;

public sealed record Intent(string CommandId, string RunId, long ExpectedVersion, JsonElement Payload);
public sealed record LiveEvent(long CommitSequence, int FactIndex, long VirtualTime, string Type, string Subject,
    string Module, JsonElement Payload, string? CorrelationId, string CausationId);

internal sealed class Evidence
{
    public readonly Gate3bAudit Audit = new();
    public readonly Dictionary<string,long> FaultCommits = [];
    public readonly List<LiveEvent> Events = [];
    // Older journals recorded the pick point on the Material move only.
    public readonly Dictionary<string,WaferLocation> PickPoints = [];
    public void Observe(CommitRecord record, SimulationState state)
    {
        Audit.Observe(record, state);
        foreach (var fact in record.Facts)
        {
            if (fact.Type == "EquipmentFaultRecorded")
                FaultCommits.TryAdd(fact.Payload.GetProperty("id").GetString()!, record.CommitSequence);
            if (fact.Type == EquipmentFacts.WaferTransferStarted)
            {
                var robot = CanonicalJson.Deserialize<RobotChanged>(fact.Payload);
                if (robot.Robot.Transfer is not { } transfer) continue;
                foreach (var movement in record.Facts.Where(f => f.Type == MaterialModule.TransferStartedFact))
                foreach (var move in movement.Payload.GetProperty("moves").EnumerateArray())
                    if (CanonicalJson.Deserialize<WaferLocation>(move.GetProperty("to")) == transfer.Effector)
                        PickPoints[transfer.OperationId] = CanonicalJson.Deserialize<WaferLocation>(move.GetProperty("from"));
            }
            if (fact.Type == EquipmentFacts.WaferTransferCompleted &&
                CanonicalJson.Deserialize<RobotChanged>(fact.Payload).CompletedTransfer is { } completed)
                PickPoints.Remove(completed.OperationId);
        }
        foreach (var fact in record.Facts)
            Events.Add(new(record.CommitSequence, fact.Id.FactIndex, fact.OccurredAt.Microseconds, fact.Type,
                fact.Subject, fact.Module, fact.Payload, fact.CorrelationId, fact.CausationId));
    }
}

// One writer per session. Wall time limits eligibility only; it never enters a domain command.
internal sealed partial class LiveSession : IDisposable
{
    private readonly object gate = new();
    private readonly IProductionSession? session;
    private readonly Gate3bScenarioConfiguration config;
    private readonly HistoryIndex history = new();
    private readonly Evidence evidence = new();
    private readonly Dictionary<string,long> changed = [];
    // Domain rejections consume the command identity in the kernel too.
    private readonly Dictionary<string, (string Fingerprint, string Reason)> rejections = [];
    private readonly Dictionary<string, (string Fingerprint, LiveSession Result)> receipts = [];
    private readonly string dir;
    private readonly long horizon;
    private readonly string scenarioHash;
    private readonly DateTimeOffset created;
    private SimulationCheckpoint clock;
    private string status = "Ready";
    private string business = "Ready";
    private string? error;
    private long revision = 1, until, epoch, startTime;
    private double speed = 1, actualSpeed;
    private bool accelerated, realTime, disposed;
    private string? saved;
    private DateTimeOffset progress = DateTimeOffset.UtcNow;
    public string Id { get; }
    public string ScenarioId { get; }
    private readonly string? comparisonKey;
    public string? ControlMode => config.ProcessControl?.Mode;
    public int? RecipeRevision => config.Rms?.SelectedRevision;
    public string? DispatchPolicy => config.Mes.Scheduling?.Policy;
    public string Journal => Path.Combine(dir, "events.jsonl");
    private long Time => clock.Now.Microseconds;
    private int Units => realTime ? 1_000_000 : 10;

    public LiveSession(string directory, string scenarioId, Gate3bScenarioConfiguration scenario,
        string? restore = null, long? archiveSequence = null, string? dormant = null)
    {
        if(scenarioId is "protocol" or "process" or "fdc") endpoint=new(this,gate);
        dir = directory;
        Id = Path.GetFileName(dir);
        ScenarioId = scenarioId;
        config = scenario;
        scenarioHash = CanonicalJson.Hash(config);
        if (config.Mes.Scheduling is { } policy)
            comparisonKey = CanonicalJson.Hash(config with { Mes=config.Mes with { Scheduling=policy with { Policy="FIFO" } } });
        if (config.ProcessControl is {} process)
            comparisonKey=CanonicalJson.Hash(config with { ProcessControl=process with { Mode="Off" } });
        horizon = until = scenario.Logistics.Scenario.UntilMicroseconds;
        Directory.CreateDirectory(dir);
        created = Directory.GetCreationTimeUtc(dir);
        if (dormant != null)
        {
            saved = dormant;
            var snapshot = new JsonSnapshotStore(Path.Combine(saved, "snapshot.json")).Load();
            clock = ProductionSessions.Inspect(Path.Combine(saved, "events.jsonl"),
                snapshot.Checkpoint.CommitSequence, evidence.Observe);
            if (CanonicalJson.Hash(clock) != CanonicalJson.Hash(snapshot.Checkpoint))
                throw new InvalidDataException("Saved session does not match checkpoint.");
            status = "Saved";
            business = Classify(clock, false);
            return;
        }
        if (archiveSequence.HasValue)
        {
            clock = ProductionSessions.Inspect(Journal, archiveSequence.Value, evidence.Observe);
            status = "Archived";
            var header = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(dir, "archive.json")));
            if (header.GetProperty("hash").GetString() != CanonicalJson.Hash(clock.State))
                throw new InvalidDataException("Archive has an unexpected terminal state.");
            business = Classify(clock, clock.Pending.IsEmpty);
            return;
        }
        if (restore != null)
        {
            File.Copy(Path.Combine(restore, "events.jsonl"), Journal);
            session = ProductionSessions.RestoreInteractive(config, Journal, Path.Combine(restore, "snapshot.json"));
            clock = session.QueryState();
            ProductionSessions.Inspect(Journal, clock.CommitSequence, evidence.Observe);
            status = "Paused";
        }
        else
        {
            session = ProductionSessions.Create(config, Journal);
            clock = session.QueryState();
            // The CLI submitted the seed commands before returning the session. Include
            // those input commits in the queue high-water mark just as replay does.
            ProductionSessions.Inspect(Journal, clock.CommitSequence, evidence.Observe);
            while (Advance(0, false) != null) { }
        }
        business = Classify(clock, false);
        File.WriteAllBytes(Path.Combine(dir, "scenario.json"), CanonicalJson.Serialize(config));
        File.WriteAllText(Path.Combine(dir, "scenario.id"), scenarioId);
    }

    private CommitRecord? Advance(long through, bool oneCommit)
    {
        var record = session!.Advance(new(through), true);
        if (record == null) return null;
        var previous = clock.State;
        clock = session.QueryState();
        evidence.Observe(record, clock.State);
        progress = DateTimeOffset.UtcNow;
        revision++;
        if (!ReferenceEquals(previous, clock.State))
            foreach (var entry in clock.State.Values)
                if (!Nullable.Equals(previous.Get(entry.Key), entry.Value)) changed[entry.Key] = revision;
        if (!evidence.Audit.Passed)
            throw new InvalidDataException("Invariant violation at commit " + clock.CommitSequence);
        if (endpoint != null) endpoint.Observe(record,previous);
        if (!oneCommit && record.Kind == CommitKind.Dispatch)
            return Advance(through, true);
        return record;
    }

    private static string Classify(SimulationCheckpoint c, bool drained) =>
        ProductionStateClassifier.Evaluate(c,drained).State;

    private Dictionary<string, object?> Meta(SimulationCheckpoint c, bool past = false) => new()
    {
        ["id"] = Id, ["runId"] = Id, ["scenarioId"] = ScenarioId, ["scenarioRevision"] = scenarioHash,
        ["seed"] = config.Logistics.Scenario.Seed, ["modelVersion"] = "gate3b-production-v1",
        ["comparisonKey"] = comparisonKey, ["dispatchPolicy"] = DispatchPolicy, ["policyVersion"] = config.Logistics.Fleet.Routing.ToString(), ["created"] = created,
        ["lastProgress"] = past ? null : progress, ["virtualTime"] = c.Now.Microseconds,
        ["commitSequence"] = c.CommitSequence, ["stateVersion"] = c.StateVersion, ["revision"] = past ? -1 : revision,
        ["pendingCount"] = c.Pending.Length, ["status"] = past ? "Historical" : status,
        ["business"] = Classify(c, c.Now.Microseconds >= horizon), ["speed"] = speed, ["actualSpeed"] = actualSpeed,
        ["accelerated"] = accelerated, ["realTime"] = realTime, ["unitsPerSecond"] = Units,
        ["horizon"] = horizon, ["checkpoint"] = saved != null, ["error"] = past ? null : error,
        ["journal"] = Id + "/events.jsonl"
    };

    public object Summary() { lock (gate) return Meta(clock); }
    public object Events(long after) { lock (gate) return evidence.Events.Where(e => e.CommitSequence > after).Take(1000).ToArray(); }

    private object Project(SimulationCheckpoint c, Evidence source, bool past)
    {
        var frame = Meta(c, past);
        frame["state"] = c.State.Values;
        frame["pickPoints"] = new Dictionary<string,WaferLocation>(source.PickPoints);
        frame["faultCommits"] = new Dictionary<string,long>(source.FaultCommits);
        var progressSummary = ProductionStateClassifier.Evaluate(c, c.Now.Microseconds >= horizon);
        frame["production"] = progressSummary;
        frame["business"] = progressSummary.State;
        frame["blockers"] = progressSummary.Blockers;
        frame["events"] = source.Events.TakeLast(60).ToArray();
        frame["options"] = LiveOperations.Options(config, c);
        frame["auditPassed"] = source.Audit.Passed;
        frame["metrics"] = source.Audit.DomainMetrics();
        if (past || status is "Completed" or "Archived" or "Stopped")
            frame["stateHash"] = CanonicalJson.Hash(c.State);
        return frame;
    }

    public object Frame(long? since = null)
    {
        lock (gate)
        {
            var frame = (Dictionary<string,object?>)Project(clock, evidence, false);
            if (since is > 0 && since <= revision)
            {
                frame["state"] = clock.State.Values.Where(kv => changed.GetValueOrDefault(kv.Key) > since)
                    .ToDictionary(kv => kv.Key, kv => kv.Value);
                frame["delta"] = true;
                frame["previousVersion"] = since;
            }
            return frame;
        }
    }
    private (string Path,long Sequence) HistorySource(long sequence)
    {
        lock(gate)
        {
            if(sequence < 1 || sequence > clock.CommitSequence) throw new ArgumentException("Unknown commit.");
            return (status == "Saved" ? Path.Combine(saved!, "events.jsonl") : Journal,clock.CommitSequence);
        }
    }

    private static string EvidenceHash(Dictionary<string,object?> frame) =>
        CanonicalJson.Hash(new[] { "stateHash","virtualTime","commitSequence","stateVersion","metrics",
            "events","business","production","pickPoints","faultCommits","auditPassed","pendingCount" }
            .ToDictionary(k=>k,k=>frame[k]));

    public object History(long sequence)
    {
        var (path,current) = HistorySource(sequence);
        var result = history.Query(path,scenarioHash,current,sequence);
        Dictionary<string,object?> frame;
        lock(gate)
        {
            frame = (Dictionary<string,object?>)Project(result.Clock,new Evidence(),true);
            var n = result.EventCount;
            frame["events"] = evidence.Events.GetRange(Math.Max(0,n-60),Math.Min(60,n)).ToArray();
        }
        frame["metrics"] = result.Meta.GetProperty("metrics");
        frame["pickPoints"] = result.Meta.GetProperty("pickPoints");
        frame["faultCommits"] = result.Meta.GetProperty("faultCommits");
        frame["historyProof"] = EvidenceHash(frame);
        frame["journalEnd"] = result.Offset;
        frame["replayed"] = result.Replayed;
        frame["indexBytes"] = history.CacheBytes;
        return frame;
    }

    // Diagnostic reference path deliberately uses neither the index nor live evidence.
    public object Reference(string commits)
    {
        var targets = commits.Split(',').Select(long.Parse).ToHashSet();
        if (targets.Count > 128 || targets.Min()<1) throw new ArgumentException("Invalid reference range.");
        var (path,_) = HistorySource(targets.Max());
        var journal = JsonlJournal.Read(path);
        var source = new Evidence();
        var hashes = new SortedDictionary<long,string>();
        ProductionSessions.ReadRange(null,journal.Entries.Take(checked((int)targets.Max())).Select(e=>e.Record),
            source.Observe,targets.Contains,c =>
            {
                var f=(Dictionary<string,object?>)Project(c,source,true);
                hashes.Add(c.CommitSequence,EvidenceHash(f));
            });
        if(hashes.Count!=targets.Count) throw new InvalidDataException("Incomplete reference.");
        return hashes;
    }

    private void Pace()
    {
        epoch = Stopwatch.GetTimestamp();
        startTime = Time;
        actualSpeed = 0;
    }

    private void Drained()
    {
        var done = Classify(clock, true);
        if (done == "Completed" && clock.Pending.IsEmpty)
        {
            AdvanceWindow(horizon);
            status = "Completed";
        }
        else status = "Paused";
        business = done;
        revision++;
    }

    // The caller has already drained every eligible event. Only a real kernel Clock
    // commit can extend the KPI denominator beyond the final business observation.
    private void AdvanceWindow(long target)
    {
        if (Time >= target) return;
        var before = clock.CommitSequence;
        if (target == horizon) session!.Resume();
        else session!.RunThroughTime(new SimTime(target));
        clock = session!.QueryState();
        if (session.LastCommit is not { Kind: CommitKind.Clock } tick || tick.CommitSequence != before + 1)
            throw new InvalidDataException("Unexpected commit while closing the observation window.");
        evidence.Observe(tick, clock.State);
    }

    public bool Tick()
    {
        lock (gate)
        {
            if (disposed || status != "Running") return false;
            try
            {
                var elapsed = Stopwatch.GetElapsedTime(epoch).TotalSeconds;
                var limit = accelerated ? until : Math.Min(until, startTime + (long)(elapsed * Units * speed));
                var record = Advance(limit, false);
                if (elapsed > .01) actualSpeed = (Time - startTime) / elapsed / Units;
                if (record != null)
                {
                    if (ScenarioId=="protocol" && record.Facts.Any(f=>f.Type==EquipmentFacts.ProcessingStarted) ||
                        ScenarioId=="fdc" && record.Facts.Any(f=>f.Type=="ProcessQualityEvaluated" &&
                            f.Payload.GetProperty("run").GetProperty("number").GetInt32()==1) ||
                        config.ProcessControl!=null && record.Facts.Any(f=>f.Type==MesModule.HeldFact))
                    {
                        status="Paused";
                        business=Classify(clock,false);
                    }
                    var fleetStop = record.Facts.Any(f => f.Type == "FleetRecoveryRequired");
                    if (fleetStop || record.Facts.Any(f => f.Type is "EquipmentFaultRecorded" or "ChamberWorkPaused" or "RobotWaferTransferPaused"))
                    {
                        business = Classify(clock, false);
                        if (business == "RecoveryRequired") status = "Paused";
                    }
                    return true;
                }
                if (clock.Pending.IsEmpty || limit >= until)
                {
                    if (until < horizon && !clock.Pending.IsEmpty)
                    {
                        AdvanceWindow(until);
                        status = "Paused";
                        revision++;
                    }
                    else Drained();
                }
                return false;
            }
            catch (Exception ex)
            {
                status = "Faulted";
                error = ex.Message;
                revision++;
                return false;
            }
        }
    }

    public LiveSession Apply(string action, Intent input, Func<string, string?, LiveSession> create)
    {
        if(action is "process-pause" or "process-resume")
            throw new InvalidOperationException("HSMS remote command only.");
        return ApplyCore(action,input,create);
    }

    private LiveSession ApplyCore(string action, Intent input, Func<string, string?, LiveSession> create)
    {
        lock (gate)
        {
            if (disposed || input.RunId != Id || string.IsNullOrWhiteSpace(input.CommandId) || input.CommandId.Length > 120)
                throw new ArgumentException("Invalid session or command identity.");
            var fingerprint = CanonicalJson.Hash(new { action, input });
            if (rejections.TryGetValue(input.CommandId, out var failed))
                throw new InvalidOperationException(failed.Fingerprint == fingerprint ? failed.Reason : "Command ID conflict.");
            if (receipts.TryGetValue(input.CommandId, out var prior))
                return prior.Fingerprint == fingerprint ? prior.Result : throw new InvalidOperationException("Command ID conflict.");
            var p = input.Payload;
            var result = this;
            try
            {
                if (status == "Archived" || status == "Saved" && action != "restore")
                    throw new InvalidOperationException("Read-only evidence. Restore a checkpoint into a new session.");
                if (input.ExpectedVersion != revision && !(status == "Running" && action is "pause" or "stop" &&
                    input.ExpectedVersion > 0 && input.ExpectedVersion < revision))
                    throw new InvalidOperationException("Stale session version. Refresh and retry.");
                if (status is "Completed" or "Stopped" or "Faulted" && action is not ("restart" or "archive" or "restore"))
                    throw new InvalidOperationException("Run has ended.");
                if (endpoint==null && action is "process-pause" or "process-resume")
                    throw new InvalidOperationException("Protocol Lab only");
                switch (action)
                {
                    case "start" or "resume" or "run-until":
                        if (config.ProcessControl!=null && clock.State.Get("etch/control") is {} control &&
                            control.GetProperty("blocked").ValueKind!=JsonValueKind.Null)
                            throw new InvalidOperationException("Release the held lot first.");
                        if (ProtocolHold) throw new InvalidOperationException("Send RESUME to the held device first.");
                        if (status == "Running") throw new InvalidOperationException("Already running.");
                        var target = action == "run-until" ? p.GetProperty("until").GetInt64() : horizon;
                        if (target < Time || target > horizon) throw new ArgumentException("Target outside simulation window.");
                        until = target;
                        status = "Running";
                        Pace();
                        break;
                    case "speed":
                        var multiplier = p.GetProperty("speed").GetDouble();
                        if (multiplier is not (.25 or .5 or 1 or 2 or 5 or 10 or 25 or 50 or 100))
                            throw new ArgumentException("Unsupported speed.");
                        speed = multiplier;
                        accelerated = p.TryGetProperty("accelerated", out var fast) && fast.GetBoolean();
                        realTime = p.TryGetProperty("realTime", out var seconds) && seconds.GetBoolean();
                        Pace();
                        break;
                    case "pause":
                        if (status != "Running") throw new InvalidOperationException("Run is not active.");
                        status = "Paused";
                        break;
                    case "step" or "step-commit":
                        if (status == "Running") throw new InvalidOperationException("Pause before stepping.");
                        status = "Paused";
                        if (Advance(horizon, action == "step-commit") == null) Drained();
                        else business = Classify(clock, false);
                        break;
                    case "stop": endpoint?.Dispose(); status = "Stopped"; break;
                    case "checkpoint":
                        if (status == "Running") throw new InvalidOperationException("Pause before saving.");
                        var path = Path.Combine(dir, Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(path);
                        session!.Save(Path.Combine(path, "snapshot.json"));
                        File.Copy(Journal, Path.Combine(path, "events.jsonl"));
                        saved = path;
                        File.WriteAllText(Path.Combine(dir, "latest.txt"), Path.GetFileName(path));
                        break;
                    case "restore":
                        if (saved is null || status == "Running") throw new InvalidOperationException("No paused checkpoint available.");
                        result = create(ScenarioId, saved);
                        break;
                    case "restart": result = create(ScenarioId, null); break;
                    case "archive":
                        if (status is not ("Completed" or "Stopped")) throw new InvalidOperationException("Stop or complete before archiving.");
                        File.WriteAllBytes(Path.Combine(dir, "audit.json"), CanonicalJson.Serialize(evidence.Audit.InvariantReport));
                        File.WriteAllText(Path.Combine(dir, "archive.json"), JsonSerializer.Serialize(new { sequence = clock.CommitSequence, business, hash = CanonicalJson.Hash(clock.State) }));
                        session!.Dispose();
                        endpoint?.Dispose();
                        status = "Archived";
                        break;
                    default:
                        if (action is "withdraw-recipe" or "authorize-recovery" or "clear-fault" or "ack-fault" or "equipment-recover" or "chamber-recover" && (!p.TryGetProperty("confirmed", out var confirmed) ||
                            confirmed.ValueKind != JsonValueKind.True || !p.TryGetProperty("operator", out _) ||
                            !p.TryGetProperty("reason", out _)))
                            throw new ArgumentException("Explicit operator, reason and confirmation required.");
                        var actor = p.TryGetProperty("operator", out var user) ? user.GetString() : "local-engineer";
                        var reason = p.TryGetProperty("reason", out var why) ? why.GetString() : "Studio operation";
                        var cmd = LiveOperations.Build(config, clock, "live/" + Id + "/" + input.CommandId, action, p,
                            actor ?? "", reason ?? "");
                        if (cmd.Due.Microseconds > horizon) throw new ArgumentException("Outside scenario horizon.");
                        session!.Submit(cmd);
                        clock = session.QueryState();
                        if (session.LastCommit is not { Kind: CommitKind.Input } inputCommit)
                            throw new InvalidDataException("Missing command receipt.");
                        evidence.Observe(inputCommit, clock.State);
                        revision++;
                        while (Advance(Time, false) is { } execution)
                        {
                            if (execution.Trigger?.Command.CommandId != cmd.CommandId) continue;
                            if (execution.Outcome == CommitOutcome.Rejected)
                            {
                                var rejection = execution.Reason ?? "Domain command rejected.";
                                rejections.Add(input.CommandId, (fingerprint, rejection));
                                throw new InvalidOperationException(rejection);
                            }
                            break;
                        }
                        if (ProtocolHold && status=="Running") status="Paused";
                        business = Classify(clock, false);
                        break;
                }
                revision++;
                receipts.Add(input.CommandId, (fingerprint, result));
                Log("Accepted", null);
                return result;
            }
            catch (Exception ex)
            {
                Log("Rejected", ex.Message);
                throw;
            }
            void Log(string outcome, string? reason) => File.AppendAllText(Path.Combine(dir, "controls.jsonl"),
                JsonSerializer.Serialize(new { action, input, revision, clock.CommitSequence, outcome, reason }) + "\n");
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (!disposed && status != "Archived") session?.Dispose();
            endpoint?.Dispose();
            disposed = true;
            history.Dispose();
        }
    }
}
