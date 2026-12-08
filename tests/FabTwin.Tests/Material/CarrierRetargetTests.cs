using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Contracts.Logistics;
using FabTwin.Material;
using FabTwin.Simulation;
using Xunit;

namespace FabTwin.Tests.Material;

public sealed class CarrierRetargetTests
{
    private static readonly CarrierId Carrier = new("foup");
    private static readonly CarrierLocation Source = new(CarrierLocationKind.StockerSlot, "stock", 1);
    private static readonly CarrierLocation Vehicle = new(CarrierLocationKind.Oht, "oht", 1);
    private static readonly CarrierLocation Destination = new(CarrierLocationKind.BufferSlot, "buffer", 1);
    private static readonly CarrierLocation Alternate = new(CarrierLocationKind.BufferSlot, "buffer", 2);
    private static readonly CarrierLocation Occupied = new(CarrierLocationKind.StockerSlot, "stock", 2);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetargetIsAtomicAndOldLeaseCannotReleaseNewDestination(bool loaded)
    {
        var material = new MaterialModule();
        var journal = new Journal();
        var handlers = material.Handlers.ToDictionary();
        var transitions = new Transitions(material);
        foreach (var type in new[] { "reserve", "move", "redirect", "release" })
            handlers.Add(type, transitions);
        var manifest = new RunManifest(1, CanonicalJson.Hash("retarget"), CanonicalJson.Hash(SimulationState.Empty),
            SimulationEngine.KernelVersion, SimulationEngine.RandomAlgorithm, 5, SimulationEngine.TimeUnit, 100, 50);
        var sim = new SimulationEngine(manifest, journal, handlers, material);
        Submit("seed", MaterialModule.SeedCommand, 0, new MaterialSeed(
            [new(Carrier, 25, Source), new(new("parked"), 25, Occupied)], [], [], [Source, Vehicle, Destination, Alternate, Occupied]));
        var old = new CarrierReservation("lease-1", Carrier, Source, Vehicle, Destination, new("order", "exec", 1, new(1)));
        Submit("request", "reserve", 1, old);
        if (loaded)
            Submit("pick", "move", 2, new Leg(old.ReservationId, Source, Vehicle));
        var actual = loaded ? Vehicle : Source;
        long version = loaded ? 1 : 0;
        var blocked = old with { ReservationId = "occupied-lease", Destination = Occupied, Stamp = new("order", "exec", 2, new(3)) };
        Submit("occupied", "redirect", 3, new RetargetCarrierReservation(old.ReservationId, 1, version, actual, blocked));
        sim.RunUntil(new(3));
        Assert.Equal(old, Assert.Single(State().CarrierReservations));
        Assert.Equal(actual, State().FindCarrier(Carrier)!.Location);
        Assert.Equal(CommitOutcome.Rejected, Commit("occupied").Outcome);

        var newLease = old with { ReservationId = "lease-2", Destination = Alternate, Stamp = new("order", "exec", 2, new(5)) };
        Submit("stale-version", "redirect", 4, new RetargetCarrierReservation(old.ReservationId, 1, version + 1, actual, newLease));
        Submit("retarget", "redirect", 5, new RetargetCarrierReservation(old.ReservationId, 1, version, actual, newLease));
        Submit("cancel-old", "release", 6, new Release(old.ReservationId, actual));
        sim.RunUntil(new(6));

        Assert.Equal(CommitOutcome.Rejected, Commit("stale-version").Outcome);
        Assert.Single(Commit("retarget").Facts, fact => fact.Type == MaterialModule.CarrierRetargetedFact);
        Assert.Equal(CommitOutcome.Rejected, Commit("cancel-old").Outcome);
        Assert.Equal(newLease, Assert.Single(State().CarrierReservations));
        Assert.Equal(actual, State().FindCarrier(Carrier)!.Location);
        Assert.Equal(version, State().FindCarrier(Carrier)!.Version);
        if (!loaded)
            Submit("pick-later", "move", 7, new Leg(newLease.ReservationId, Source, Vehicle));
        Submit("deliver", "move", 8, new Leg(newLease.ReservationId, Vehicle, Alternate));
        Submit("release-new", "release", 9, new Release(newLease.ReservationId, Alternate));
        sim.RunUntil(new(10));
        Assert.Equal(Alternate, State().FindCarrier(Carrier)!.Location);
        Assert.Empty(State().CarrierReservations);
        Assert.Equal(CanonicalJson.Hash(sim.GetCheckpoint()),
            CanonicalJson.Hash(SimulationReplay.Restore(null, journal.Records, material)));

        MaterialState State() => CanonicalJson.Deserialize<MaterialState>(sim.GetCheckpoint().State.Get(MaterialModule.StateKey)!.Value);
        CommitRecord Commit(string id) => journal.Records.Single(item => item.Trigger?.Command.CommandId == id);
        void Submit<T>(string id, string type, long at, T payload) =>
            sim.Submit(new(id, type, 1, "test", "test", new(at), EventPhase.Domain,
                CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(payload))));
    }

    private sealed record Leg(string Token, CarrierLocation From, CarrierLocation To);
    private sealed record Release(string Token, CarrierLocation Location);
    private sealed class Transitions(MaterialModule material) : ICommandHandler
    {
        public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
        {
            string? error = command.Type switch
            {
                "reserve" => material.ReserveCarrier(view, draft, CanonicalJson.Deserialize<CarrierReservation>(command.Payload)),
                "redirect" => material.RetargetCarrier(view, draft, CanonicalJson.Deserialize<RetargetCarrierReservation>(command.Payload)),
                "move" => Move(CanonicalJson.Deserialize<Leg>(command.Payload)),
                "release" => End(CanonicalJson.Deserialize<Release>(command.Payload)),
                _ => throw new InvalidDataException("Unknown fixture command.")
            };
            if (error is not null)
                draft.Reject(error);

            string? Move(Leg leg) => material.MoveReservedCarrier(view, draft, leg.Token, Carrier, leg.From, leg.To);
            string? End(Release release) => material.ReleaseCarrierReservation(view, draft, release.Token, Carrier, release.Location);
        }
    }

    private sealed class Journal : ICommitJournal
    {
        public List<CommitRecord> Records { get; } = [];
        public JournalPosition Position { get; private set; } = new(0, CanonicalJson.Hash("retarget"));
        public JournalPosition Append(CommitRecord record)
        {
            Records.Add(record);
            return Position = new(record.CommitSequence, CanonicalJson.Hash(record));
        }
    }
}
