using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Equipment;

public sealed record JobMaterial(WaferId Wafer, WaferLocation Origin);
public sealed record ProcessJob(string Id, CarrierId Carrier, string RecipeId, ImmutableArray<JobMaterial> Material,
    ProcessJobStatus Status, ImmutableArray<WaferId> Processed, string CreatedBy, string? ControlId = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<string>? ProcessingRuns { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Batch { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequestedDigest { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RecipeSnapshot? Snapshot { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<WaferId>? Interrupted { get; init; }
}
public sealed record ControlJob(string Id, CarrierId Carrier, ImmutableArray<string> ProcessJobs, ControlJobStatus Status,
    string CreatedBy, string? StartedBy = null, string? Reason = null);
public enum JobPhase { ChooseResources, Load, Process, Return, NextWafer, BufferIn, PumpDown, Vent, BufferOut, Align, VacuumReady, AtmosphereReady }
public sealed record InternalStage(WaferId Wafer, WaferLocation Location, SimTime Due, SimDuration Duration,
    SimDuration Remaining, bool IsPaused);
public sealed record JobExecution(string ControlId, int ProcessIndex, int WaferIndex, JobPhase Phase, long Version,
    string? Operation = null, ChamberId? Chamber = null, RobotId? Robot = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InternalStage? Stage { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SimTime? BoundaryPausedAt { get; init; }
}
public sealed record EquipmentJobs(ImmutableArray<ProcessJob> ProcessJobs, ImmutableArray<ControlJob> ControlJobs,
    JobExecution? Active, long Revision)
{
    public static string Key(EquipmentId equipment) => $"device-jobs/{equipment.Value}";
    public static EquipmentJobs Empty { get; } = new([], [], null, 0);
}

public sealed partial class EquipmentModule
{
    internal const string AdvanceJobCommand = "equipment.advance-job";
    internal const string JobCreatedFact = "DeviceJobCreated";
    internal const string JobChangedFact = "DeviceJobChanged";
    internal const string JobWorkAbortedFact = "DeviceJobWorkAborted";
    private sealed record AdvanceJob(EquipmentId Equipment, string ControlId, long Version);

    private EquipmentResponse? TryExchangeJob(EquipmentRequest request, EquipmentState equipment,
        IReadView view, ITransitionDraft draft)
    {
        var ledger = ReadJobs(view, request.Equipment);
        return request.Service switch
        {
            EquipmentServices.CreateProcessJob => CreateProcess(CanonicalJson.Deserialize<CreateProcessJob>(request.Payload)),
            EquipmentServices.CreateControlJob => CreateControl(CanonicalJson.Deserialize<CreateControlJob>(request.Payload)),
            EquipmentServices.StartControlJob => StartControl(CanonicalJson.Deserialize<ControlJobRequest>(request.Payload)),
            EquipmentServices.AbortControlJob => AbortControl(CanonicalJson.Deserialize<ControlJobRequest>(request.Payload)),
            EquipmentServices.ReadControlJob => ReadControl(CanonicalJson.Deserialize<ControlJobRequest>(request.Payload)),
            EquipmentServices.ReadProcessJob => ReadProcess(CanonicalJson.Deserialize<string>(request.Payload)),
            _ => null
        };

        EquipmentResponse Deny(CreateProcessJob job,string code)
        {
            var catalog = CanonicalJson.Deserialize<RecipeState>(view.Get(RecipeState.Key)!.Value);
            var denial = new RecipeDenial(code,request.Equipment.Value,job.RecipeId,catalog.Catalog.SelectedRevision,job.JobId,view.Now);
            draft.Publish(new(RecipeState.Denied,1,job.JobId,"rms",CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(denial))));
            return Reject(code);
        }

        string? Obtain(CreateProcessJob job,out RecipeRelease? release,out string? visit)
        {
            release=null;
            visit=null;
            if (view.Get(RecipeState.Key)==null) return null;
            if (RecipeAuthority==null) return "RMS_UNAVAILABLE";
            if (RecipeAuthority.Request(view,request.Equipment,job,out release,out visit) is { } error) return error;
            if (release==null || visit==null) return "RMS_VERSION_MISSING";
            var body=release.Body;
            var chamber=equipment.Chambers.SingleOrDefault(c=>c.Definition.Id.Value==body.Chamber);
            if (chamber==null || !chamber.IsUsable || FindRecipe(chamber,job.RecipeId) is not { } capability)
                return "RMS_CHAMBER_MISMATCH";
            return InWindow(capability,body.DurationUs) ? null : "RMS_PARAMETER_RANGE";
        }

        EquipmentResponse CreateProcess(CreateProcessJob job)
        {
            if (!HasNewJobId(ledger, job.JobId) || string.IsNullOrWhiteSpace(job.RecipeId) ||
                job.Wafers.IsDefaultOrEmpty || job.Wafers.Distinct().Count() != job.Wafers.Length)
                return Reject("Invalid or duplicate process job.");
            if (!equipment.Chambers.Any(chamber => FindRecipe(chamber, job.RecipeId) is not null))
                return Reject("Recipe does not match equipment and chamber capabilities.");
            if (_recipeValidator?.Validate(view, request.Equipment, job.RecipeId) is { } reason)
                return Reject(reason);
            var material = _material.Read(view);
            if (!HasVerifiedCarrier(equipment, view, material, job.Carrier))
                return Reject("Process material requires a verified carrier with access at a ready port.");
            var scope = job.Wafers.Select(material.FindWafer).ToArray();
            if (scope.Any(wafer => wafer is null || wafer.Location.Kind != WaferLocationKind.CarrierSlot ||
                wafer.Location.Owner != job.Carrier.Value))
                return Reject("Process material does not match the carrier slot map.");
            if (Obtain(job,out var release,out _) is { } denial) return Deny(job,denial);
            var process = new ProcessJob(job.JobId, job.Carrier, job.RecipeId,
                [.. scope.Select(wafer => new JobMaterial(wafer!.Id, wafer.Location))], ProcessJobStatus.Created, [], request.RequestId) { RequestedDigest=release?.Digest };
            ChangeJobs(view, draft, request.Equipment, ledger with { ProcessJobs = ledger.ProcessJobs.Add(process) }, JobCreatedFact);
            return new(request.RequestId, true, null);
        }

        EquipmentResponse CreateControl(CreateControlJob job)
        {
            if (!HasNewJobId(ledger, job.JobId) || job.ProcessJobs.IsDefaultOrEmpty ||
                job.ProcessJobs.Distinct(StringComparer.Ordinal).Count() != job.ProcessJobs.Length)
                return Reject("Invalid or duplicate control job.");
            if (!HasVerifiedCarrier(equipment, view, _material.Read(view), job.Carrier))
                return Reject("Control job requires a verified carrier with access at a ready port.");
            var children = job.ProcessJobs.Select(id => ledger.ProcessJobs.SingleOrDefault(item => item.Id == id)).ToArray();
            if (children.Any(child => child is not { Status: ProcessJobStatus.Created, ControlId: null } || child.Carrier != job.Carrier))
                return Reject("All process jobs must be unassigned and use the selected carrier.");
            var control = new ControlJob(job.JobId, job.Carrier, job.ProcessJobs, ControlJobStatus.Queued, request.RequestId);
            var revised = ledger with
            {
                ProcessJobs = [.. ledger.ProcessJobs.Select(item => job.ProcessJobs.Contains(item.Id)
                    ? item with { ControlId = job.JobId, Status = ProcessJobStatus.Queued } : item)],
                ControlJobs = ledger.ControlJobs.Add(control)
            };
            revised = ChangeJobs(view, draft, request.Equipment, revised, JobCreatedFact, control);
            return Accepted(revised, control);
        }

        EquipmentResponse StartControl(ControlJobRequest job)
        {
            var control = ledger.ControlJobs.FirstOrDefault(item => item.Status == ControlJobStatus.Queued);
            if (ledger.Active is not null || control is null || control.Id != job.JobId || !equipment.CanAcceptWork ||
                equipment.Chambers.Any(item => item.Work is not null) || equipment.Robots.Any(item => item.Transfer is not null) ||
                equipment.Control != EquipmentControl.Remote || IsSpecialBusy(ReadBehavior(view, request.Equipment)) ||
                !HasVerifiedCarrier(equipment, view, _material.Read(view), control.Carrier))
                return Reject("Only the head of the queue may start on an idle, ready device with verified material.");
            if (view.Get(RecipeState.Key)!=null)
            {
                foreach (var processId in control.ProcessJobs)
                {
                    var pj=ledger.ProcessJobs.Single(p=>p.Id==processId);
                    var intent=new CreateProcessJob(pj.Id,pj.Carrier,pj.RecipeId,[..pj.Material.Select(w=>w.Wafer)]);
                    if (Obtain(intent,out var release,out var visit) is { } denial) return Deny(intent,denial);
                    if (release!.Digest!=pj.RequestedDigest) return Deny(intent,"RMS_DIGEST_MISMATCH");
                    var snapshot=new RecipeSnapshot(release.Body,release.Digest,visit!,pj.Id,control.Id,view.Now);
                    ledger=ledger with { ProcessJobs=ledger.ProcessJobs.Replace(pj,pj with { Snapshot=snapshot }) };
                }
            }
            var active = new JobExecution(control.Id, 0, 0, JobPhase.ChooseResources, 1);
            var running = control with { Status = ControlJobStatus.Running, StartedBy = request.RequestId };
            var revised = ledger with { Active = active, ControlJobs = ledger.ControlJobs.Replace(control, running) };
            revised = ChangeJobs(view, draft, request.Equipment, revised, JobChangedFact, running);
            ScheduleJob(draft, request.Equipment, active, view.Now);
            return Accepted(revised, running);
        }

        EquipmentResponse AbortControl(ControlJobRequest job)
        {
            var control = ledger.ControlJobs.SingleOrDefault(item => item.Id == job.JobId);
            if (control?.Status is not (ControlJobStatus.Queued or ControlJobStatus.Running))
                return Reject("Only a queued or running control job can be aborted.");
            if (ledger.Active is { } active && active.ControlId == control.Id)
            {
                if (_productionMode)
                {
                    foreach (var robot in equipment.Robots)
                    {
                        if (robot.Transfer is not { } flight || flight.OperationId != active.Operation) continue;
                        var held = flight with { IsPaused = true, EngineeringHold = true,
                            Version = checked(flight.Version + 1),
                            Remaining = flight.IsPaused ? flight.Remaining : TimeLeft(flight.Due, view.Now) };
                        Publish(draft, EquipmentFacts.WaferTransferPaused, request.Equipment,
                            new RobotChanged(request.Equipment, robot with { Transfer = held }));
                    }
                }
                var chamber = equipment.Chambers.SingleOrDefault(item => item.Definition.Id == active.Chamber);
                if (chamber?.Work is { } work && work.OperationId == active.Operation)
                {
                    if (_productionMode && work.Kind == ChamberWorkKind.Process)
                    {
                        var pj = ledger.ProcessJobs.Single(p => p.Id == control.ProcessJobs[active.ProcessIndex]);
                        ledger = ledger with { ProcessJobs = ledger.ProcessJobs.Replace(pj, pj with { Interrupted = work.Wafers }) };
                    }
                    AbortChamberWork(draft, request.Equipment, chamber);
                }
            }
            var revised = EndJob(view, draft, request.Equipment, ledger, control, ControlJobStatus.Aborted, "Host abort.");
            return Accepted(revised, revised.ControlJobs.Single(item => item.Id == control.Id));
        }

        EquipmentResponse ReadControl(ControlJobRequest job) =>
            ledger.ControlJobs.SingleOrDefault(item => item.Id == job.JobId) is { } control
                ? Accepted(ledger, control) : Reject("Unknown control job.");

        EquipmentResponse ReadProcess(string id) =>
            ledger.ProcessJobs.SingleOrDefault(item => item.Id == id) is { } process
                ? new(request.RequestId, true, null, new EquipmentNotification(request.RequestId) { ProcessJob = ObserveProcess(process) })
                : Reject("Unknown process job.");

        EquipmentResponse Accepted(EquipmentJobs state, ControlJob control) => new(request.RequestId, true, null,
            new EquipmentNotification(request.RequestId, Job: ObserveJob(request.Equipment, state, control, view.Now)));
        EquipmentResponse Reject(string reason) => new(request.RequestId, false, reason);
    }

    private static bool InWindow(RecipeCapability recipe,long duration) =>
        recipe.Window is { MinUs: > 0 } bounds && recipe.Phases == null &&
        duration>=bounds.MinUs && duration<=bounds.MaxUs;

    public Func<CommandEnvelope,IReadView,ITransitionDraft,bool>? BlockAfterReturn { get; init; }

    private void PlanJobStep(CommandEnvelope command, AdvanceJob tick, IReadView view, ITransitionDraft draft)
    {
        var ledger = ReadJobs(view, tick.Equipment);
        if (command.CausationId is null || ledger.Active is not { } active ||
            active.ControlId != tick.ControlId || active.Version != tick.Version || active.BoundaryPausedAt != null)
            return;
        var control = ledger.ControlJobs.Single(item => item.Id == active.ControlId);
        var process = ledger.ProcessJobs.Single(item => item.Id == control.ProcessJobs[active.ProcessIndex]);
        var scope = process.Material[active.WaferIndex];
        if (Read(view, tick.Equipment) is not { } tool || !tool.CanAcceptWork || tool.Control != EquipmentControl.Remote)
        {
            Fail("The device cannot continue the job.");
            return;
        }

        var material = _material.Read(view);
        var chamber = tool.Chambers.SingleOrDefault(item => item.Definition.Id == active.Chamber);
        var robot = tool.Robots.SingleOrDefault(item => item.Definition.Id == active.Robot);
        if (active.Phase == JobPhase.ChooseResources)
        {
            chamber = tool.Chambers.FirstOrDefault(item => item.IsUsable && item.Work is null && HasProcessCapacity(tool, item, view) &&
                (process.Snapshot == null || item.Definition.Id.Value == process.Snapshot.Body.Chamber) &&
                FindRecipe(item, process.RecipeId) is not null && !material.Wafers.Any(wafer =>
                    IsChamberLocation(wafer.Location, tick.Equipment, item.Definition.Id)));
            robot = tool.Robots.FirstOrDefault(item => !item.Definition.Vacuum && item.Transfer is null);
            string? validationError = _recipeValidator?.Validate(view, tick.Equipment, process.RecipeId);
            if (validationError is not null || chamber is null || robot is null ||
                !HasVerifiedCarrier(tool, view, material, process.Carrier) || material.FindWafer(scope.Wafer)?.Location != scope.Origin)
            {
                Fail(validationError ?? "No qualified resources or accessible process material.");
                return;
            }

            var batch = FindRecipe(chamber,process.RecipeId)?.Batch;
            if (batch != null && (process.Material.Length > batch.Maximum ||
                process.Material.Length < batch.Minimum && !batch.Partial))
            {
                Fail("Unsafe batch size");
                return;
            }
            var running = process with { Status = ProcessJobStatus.Running, Batch = batch == null ? null : true };
            ledger = ledger with { ProcessJobs = ledger.ProcessJobs.Replace(process, running) };
            process = running;
            active = active with { Chamber = chamber.Definition.Id, Robot = robot.Definition.Id };
            if (chamber.Setup != ChamberSetup.Ready || chamber.CurrentRecipe != process.RecipeId)
            {
                Setup(command, new SetupChamber(tick.Equipment, chamber.Definition.Id, process.RecipeId), view, draft);
                Await(JobPhase.Load);
                return;
            }
        }
        if (chamber is null || robot is null || !chamber.IsUsable)
        {
            Fail("The assigned chamber or robot cannot continue the job.");
            return;
        }

        var location = new WaferLocation(WaferLocationKind.ChamberSlot, tick.Equipment.Value, chamber.Definition.Id.Value, process.Batch == true ? active.WaferIndex + 1 : 1);
        var environment = tool.Environment;
        if (environment is not null)
        {
            var vacuum = active.Phase is JobPhase.VacuumReady or JobPhase.Process or JobPhase.Return;
            robot = tool.Robots.Single(r => r.Definition.Vacuum == vacuum);
            active = active with { Robot = robot.Definition.Id };
        }
        var effector = new WaferLocation(WaferLocationKind.RobotEndEffector, tick.Equipment.Value, robot.Definition.Id.Value, 1);
        if (tool.Definition.Modules.Any(m => m.StageDuration.HasValue) && active.Phase is not (JobPhase.Process or JobPhase.NextWafer))
        {
            var buffer = tool.Definition.Modules.Single(m => m.StageDuration.HasValue && m.Kind == WaferLocationKind.BufferSlot);
            var loadLock = tool.Definition.Modules.Single(m => m.StageDuration.HasValue && m.Kind == WaferLocationKind.LoadLockSlot);
            WaferLocation Slot(PositionModuleDefinition module, int index = 1) =>
                new(module.Kind, tick.Equipment.Value, module.Id, index);
            var actual = material.FindWafer(scope.Wafer)?.Location;
            var aligner = tool.Definition.Modules.SingleOrDefault(m => m.Kind == WaferLocationKind.AlignerSlot);
            var stage = active.Stage;
            if (stage is not null && (stage.IsPaused || stage.Due != view.Now)) return;
            if (active.Phase is JobPhase.BufferIn or JobPhase.BufferOut or JobPhase.PumpDown or JobPhase.Vent or JobPhase.Align)
            {
                var module = active.Phase is JobPhase.BufferIn or JobPhase.BufferOut ? buffer :
                    active.Phase == JobPhase.Align ? aligner! : loadLock;
                if (actual is null || actual != Slot(module, actual.Slot) || !CanHandleLocation(tool, material, actual) ||
                    stage is not null && (stage.Location != actual || stage.Wafer != scope.Wafer))
                {
                    Fail("Missing physical wafer at the internal stage.");
                    return;
                }
                var duration = module.StageDuration!.Value;
                if (environment != null && StageEvidence(tool, material, active, scope,
                    stage ?? new(scope.Wafer,actual,view.Now + duration,duration,duration,false), stage == null) is { } error)
                {
                    draft.Reject(error);
                    return;
                }
                if (environment is not null && module == loadLock)
                {
                    var pump = active.Phase == JobPhase.PumpDown;
                    var target = (pump, stage is null) switch
                    {
                        (true, true) => Pressure.Pumping, (true, false) => Pressure.Vacuum,
                        (false, true) => Pressure.Venting, (false, false) => Pressure.Atmosphere
                    };
                    Publish(draft, LockEnvironment.Changed, tick.Equipment,
                        environment with { Pressure = target, Version = checked(environment.Version + 1) });
                    if (stage is not null)
                    {
                        var ready = active with { Phase = pump ? JobPhase.VacuumReady : JobPhase.AtmosphereReady,
                            Stage = null, Version = checked(active.Version + 1) };
                        ChangeJobs(view, draft, tick.Equipment, ledger with { Active = ready }, JobChangedFact);
                        ScheduleJob(draft, tick.Equipment, ready, view.Now);
                        return;
                    }
                }
                if (stage is null)
                {
                    var wait = active with { Version = checked(active.Version + 1), Operation = null,
                        Stage = new(scope.Wafer, actual, view.Now + duration, duration, duration, false) };
                    ChangeJobs(view, draft, tick.Equipment, ledger with { Active = wait }, JobChangedFact);
                    ScheduleJob(draft, tick.Equipment, wait, view.Now + duration);
                    return;
                }
            }
            var free = Enumerable.Range(1, buffer.Capacity).Select(i => Slot(buffer, i)).FirstOrDefault(Available);
            var (from, to, next) = active.Phase switch
            {
                JobPhase.ChooseResources or JobPhase.Load => (scope.Origin, free, JobPhase.BufferIn),
                JobPhase.BufferIn when aligner is not null => (actual, Slot(aligner), JobPhase.Align),
                JobPhase.BufferIn or JobPhase.Align => (actual, Slot(loadLock), JobPhase.PumpDown),
                JobPhase.PumpDown or JobPhase.VacuumReady => (Slot(loadLock), location, JobPhase.Process),
                JobPhase.Return => (location, Slot(loadLock), JobPhase.Vent),
                JobPhase.Vent or JobPhase.AtmosphereReady => (Slot(loadLock), free, JobPhase.BufferOut),
                JobPhase.BufferOut => (actual, scope.Origin, JobPhase.NextWafer),
                _ => throw new InvalidOperationException("Invalid internal route.")
            };
            if (from is null || actual != from || to is null || !Available(to) || !Available(effector) ||
                robot.Transfer is not null || !HasVerifiedCarrier(tool, view, material, process.Carrier) ||
                !CanHandleLocation(tool, material, from) || !CanHandleLocation(tool, material, to) ||
                active.Phase is JobPhase.ChooseResources or JobPhase.Load && !Available(Slot(loadLock)))
            {
                Fail("Internal transfer lacks a legal source, destination or resource.");
                return;
            }
            BeginTransfer(command, new(tick.Equipment, robot.Definition.Id, 1, scope.Wafer, from, to), view, draft, active, scope);
            active = active with { Stage = null };
            Await(next);
            return;
        }
        switch (active.Phase)
        {
            case JobPhase.ChooseResources:
            case JobPhase.Load:
                if (robot.Transfer is not null || material.FindWafer(scope.Wafer)?.Location != scope.Origin ||
                    !HasVerifiedCarrier(tool, view, material, process.Carrier) || !Available(location) || !Available(effector))
                {
                    Fail("Wafer could not be loaded into the assigned chamber.");
                    return;
                }
                BeginTransfer(command, new TransferWafer(tick.Equipment, robot.Definition.Id, 1, scope.Wafer, scope.Origin, location), view, draft);
                Await(JobPhase.Process);
                return;
            case JobPhase.Process:
                if (chamber.Work is not null || chamber.Setup != ChamberSetup.Ready || chamber.CurrentRecipe != process.RecipeId ||
                    !HasProcessCapacity(tool, chamber, view) ||
                    material.FindWafer(scope.Wafer)?.Location != location)
                {
                    Fail("The assigned wafer and recipe are no longer ready.");
                    return;
                }
                if (process.Batch == true && active.WaferIndex+1 < process.Material.Length)
                {
                    MoveIndex(active.WaferIndex+1, JobPhase.Load);
                    return;
                }
                if (process.Processed.IsEmpty && StartBlocked?.Invoke(view, control.Id) == true) return;
                var members = process.Batch == true ? process.Material.Select(x => x.Wafer).ToImmutableArray() : [scope.Wafer];
                Start(command, new StartProcessing(tick.Equipment, chamber.Definition.Id, process.RecipeId, members), view, draft, process.Snapshot);
                Await(JobPhase.Return);
                return;
            case JobPhase.Return:
                if (robot.Transfer is not null || material.FindWafer(scope.Wafer)?.Location != location ||
                    !Available(scope.Origin) || !Available(effector) || !CanHandleLocation(tool, material, scope.Origin))
                {
                    Fail("The processed wafer cannot return to its original slot.");
                    return;
                }
                BeginTransfer(command, new TransferWafer(tick.Equipment, robot.Definition.Id, 1, scope.Wafer, location, scope.Origin), view, draft);
                Await(JobPhase.NextWafer);
                return;
            case JobPhase.NextWafer:
                if (material.FindWafer(scope.Wafer)?.Location != scope.Origin || !process.Processed.Contains(scope.Wafer))
                {
                    Fail("Wafer return or confirmed process completion is missing.");
                    return;
                }
                if (process.Batch == true && active.WaferIndex > 0)
                {
                    MoveIndex(active.WaferIndex-1, JobPhase.Return);
                    return;
                }
                // The last wafer also requires quality disposition before job closure.
                if (process.Batch != true && BlockAfterReturn?.Invoke(command,view,draft)==true)return;
                if (process.Batch != true && active.WaferIndex + 1 < process.Material.Length)
                {
                    Next(active.ProcessIndex, active.WaferIndex + 1);
                    return;
                }
                ledger = ledger with { ProcessJobs = ledger.ProcessJobs.Replace(process, process with { Status = ProcessJobStatus.Completed }) };
                if (active.ProcessIndex + 1 < control.ProcessJobs.Length)
                    Next(active.ProcessIndex + 1, 0);
                else
                    EndJob(view, draft, tick.Equipment, ledger, control, ControlJobStatus.Completed, null);
                return;
        }

        bool Available(WaferLocation destination) => !material.Wafers.Any(wafer => wafer.Location == destination) &&
            !material.WaferReservations.Any(reservation => reservation.Destination == destination);
        void Fail(string reason) => EndJob(view, draft, tick.Equipment, ledger, control, ControlJobStatus.Failed, reason);
        void Await(JobPhase next) => ChangeJobs(view, draft, tick.Equipment,
            ledger with { Active = active with { Phase = next, Operation = command.CommandId, Version = checked(active.Version + 1) } },
            JobChangedFact, control);
        void MoveIndex(int index, JobPhase phase)
        {
            var next = active with { WaferIndex=index, Phase=phase, Operation=null, Version=checked(active.Version+1) };
            ChangeJobs(view,draft,tick.Equipment,ledger with { Active=next }, JobChangedFact,control);
            ScheduleJob(draft,tick.Equipment,next,view.Now);
        }
        void Next(int processIndex, int waferIndex)
        {
            var next = new JobExecution(control.Id, processIndex, waferIndex, JobPhase.ChooseResources, checked(active.Version + 1));
            ChangeJobs(view, draft, tick.Equipment, ledger with { Active = next }, JobChangedFact, control);
            ScheduleJob(draft, tick.Equipment, next, view.Now);
        }
    }

    private void ContinueJob(IReadView view, ITransitionDraft draft, EquipmentId equipment, string operation,
        ImmutableArray<WaferId> processed)
    {
        var ledger = ReadJobs(view, equipment);
        if (ledger.Active is not { } active || active.Operation != operation)
            return;
        if (!processed.IsEmpty)
        {
            var control = ledger.ControlJobs.Single(item => item.Id == active.ControlId);
            var process = ledger.ProcessJobs.Single(item => item.Id == control.ProcessJobs[active.ProcessIndex]);
            var updated = process with { Processed = process.Processed.AddRange(processed) };
            if (_productionMode)
                updated = updated with { ProcessingRuns = (process.ProcessingRuns ?? []).Add(operation) };
            ChangeJobs(view, draft, equipment, ledger with { ProcessJobs = ledger.ProcessJobs.Replace(process, updated) },
                JobChangedFact, control);
        }
        ScheduleJob(draft, equipment, active, view.Now);
    }

    private static void ScheduleJob(ITransitionDraft draft, EquipmentId equipment, JobExecution active, SimTime now) =>
        Schedule(draft, AdvanceJobCommand, equipment, new AdvanceJob(equipment, active.ControlId, active.Version), now);

    private bool HasVerifiedCarrier(EquipmentState equipment, IReadView view, MaterialState material, CarrierId carrier)
    {
        if (material.FindCarrier(carrier) is not { Location.Kind: CarrierLocationKind.LoadPort } physical)
            return false;
        var port = new LoadPortId(physical.Location.Owner);
        return PortIsReady(equipment, port) && CurrentVerification(view, equipment.Definition.Id, port, material, carrier) is
            { CarrierVerified: true, SlotMapVerified: true, AccessGranted: true };
    }

    private static bool HasNewJobId(EquipmentJobs ledger, string value) => !string.IsNullOrWhiteSpace(value) &&
        ledger.ControlJobs.All(item => item.Id != value) && ledger.ProcessJobs.All(item => item.Id != value);

    internal static EquipmentJobs ReadJobs(IReadView view, EquipmentId equipment) =>
        view.Get(EquipmentJobs.Key(equipment)) is { } value ? CanonicalJson.Deserialize<EquipmentJobs>(value) : EquipmentJobs.Empty;

    private static bool HoldsCarrier(IReadView view, EquipmentId equipment, CarrierId carrier) =>
        SpecialHoldsCarrier(ReadBehavior(view, equipment), carrier) ||
        ReadJobs(view, equipment).ControlJobs.Any(job => job.Carrier == carrier &&
            job.Status is ControlJobStatus.Queued or ControlJobStatus.Running);

    private static bool JobAllowsWork(CommandEnvelope command, EquipmentId equipment, IReadView view, ITransitionDraft draft)
    {
        if (!IsSpecialBusy(ReadBehavior(view, equipment)) &&
            (command.Type == AdvanceJobCommand || ReadJobs(view, equipment).Active is null))
            return true;
        draft.Reject("An active job, batch or metrology run owns the device's work resources.");
        return false;
    }

    private EquipmentJobs ChangeJobs(IReadView view, ITransitionDraft draft, EquipmentId equipment, EquipmentJobs ledger,
        string fact, ControlJob? control = null)
    {
        ledger = ledger with { Revision = checked(ledger.Revision + 1) };
        Publish(draft, fact, equipment, ledger);
        if (control is not null && (!_productionMode || control.Status != ControlJobStatus.Running ||
            ledger.Active?.Version == 1))
        {
            var observation = ObserveJob(equipment, ledger, control, view.Now);
            var id = FormattableString.Invariant($"job/{equipment.Value.Length}/{equipment.Value}/{ledger.Revision}");
            _reportPublisher?.StageReport(view, draft, new EquipmentNotification(id, Job: observation));
        }
        return ledger;
    }

    private EquipmentJobs EndJob(IReadView view, ITransitionDraft draft, EquipmentId equipment, EquipmentJobs ledger,
        ControlJob control, ControlJobStatus status, string? reason)
    {
        var updated = control with { Status = status, Reason = reason };
        var endProcess = status == ControlJobStatus.Aborted ? ProcessJobStatus.Aborted : ProcessJobStatus.Failed;
        return ChangeJobs(view, draft, equipment, ledger with
        {
            ControlJobs = ledger.ControlJobs.Replace(control, updated),
            Active = ledger.Active?.ControlId == control.Id ? null : ledger.Active,
            ProcessJobs = [.. ledger.ProcessJobs.Select(item => item.ControlId == control.Id && item.Status != ProcessJobStatus.Completed
                ? item with { Status = endProcess } : item)]
        }, JobChangedFact, updated);
    }

    private ProcessJobObservation ObserveProcess(ProcessJob process) =>
        new(process.Id, process.Status, process.Carrier, process.RecipeId,
            [.. process.Material.Select(item => item.Wafer)], process.Processed)
        {
            ProcessingRuns = process.ProcessingRuns, Batch = process.Batch, Snapshot = process.Snapshot,
            Interrupted = process.Interrupted,
            CreatedBy = _productionMode ? process.CreatedBy : null
        };

    private JobObservation ObserveJob(EquipmentId equipment, EquipmentJobs ledger, ControlJob job, SimTime now) =>
        new(equipment, job.Id, job.Status, job.Carrier,
            [.. job.ProcessJobs.Select(id => ObserveProcess(ledger.ProcessJobs.Single(item => item.Id == id)))],
            job.Reason, ledger.Revision)
        {
            Source = _productionMode ? new(job.CreatedBy, job.StartedBy, now) : null
        };

    private static void AbortChamberWork(ITransitionDraft draft, EquipmentId equipment, ChamberState chamber) =>
        PublishChamber(draft, JobWorkAbortedFact, equipment, chamber with
        {
            Processing = ChamberProcessing.Idle, Work = null,
            Setup = chamber.Work?.Kind == ChamberWorkKind.Setup ? ChamberSetup.Interrupted : chamber.Setup
        });
}
