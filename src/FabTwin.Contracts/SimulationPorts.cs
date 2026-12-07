using System.Text.Json;

namespace FabTwin.Contracts;

public interface ISimClock
{
    SimTime Now { get; }
}

public interface IReadView : ISimClock
{
    long StateVersion { get; }
    JsonElement? Get(string key);
}

public interface ISimulationRunner
{
    CommitRecord? RunNext();
    void RunUntil(SimTime time);
}

public interface ICommandIngress
{
    long Submit(CommandEnvelope command);
}

public interface ICommandHandler
{
    void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft);
}

public interface ICommandHandler<in TCommand> : ICommandHandler
{
    void Plan(TCommand command, IReadView view, ITransitionDraft draft);

    void ICommandHandler.Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft) =>
        Plan(CanonicalJson.Deserialize<TCommand>(command.Payload), view, draft);
}

public interface ISimScheduler
{
    void ScheduleAt(CommandEnvelope command, SimTime due);
    void ScheduleAfter(CommandEnvelope command, SimDuration delay);
    void Cancel(string commandId);
}

public interface ITransitionDraft : ISimScheduler
{
    void Publish(FactDraft fact);
    void Schedule(CommandEnvelope command);
    ulong NextRandom(string stream);
    void Reject(string reason);
}

public interface IStateReducer
{
    SimulationState Apply(Fact fact, SimulationState state);
}

public interface ITransitionParticipant<in TIntent>
{
    void Prepare(TIntent intent, IReadView view, ITransitionDraft draft);
}

public interface IEventBus
{
    void Publish(FactDraft fact);
    IDisposable Subscribe(Action<FactBatch> observer);
}

public interface IDispatchPlanner
{
    CommandEnvelope? Propose(IReadView view);
}

public interface ICommitJournal
{
    JournalPosition Position { get; }
    JournalPosition Append(CommitRecord record);
}

public interface ISnapshotStore
{
    void Save(SimulationCheckpoint checkpoint, JournalPosition position);
    StoredSnapshot Load();
}
