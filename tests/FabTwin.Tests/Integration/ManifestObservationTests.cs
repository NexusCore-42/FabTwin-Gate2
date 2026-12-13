using FabTwin.Cim.Mes;
using FabTwin.Contracts;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class ManifestObservationTests
{
    [Theory]
    [InlineData("5,7", "", true)]
    [InlineData("5,11", "", false)]
    [InlineData("7,5", "", true)]
    [InlineData("7,5", "\"identifyWafers\":true", false)]
    [InlineData("5,7", "\"quality\":\"Failed\"", false)]
    [InlineData("5,7", "\"quality\":\"Stale\"", false)]
    [InlineData("5,7", "\"quality\":\"Unknown\"", false)]
    [InlineData("5,7", "\"reportedId\":\"wrong\"", false)]
    [InlineData("5,7", "\"reportedSlots\":[5]", false)]
    [InlineData("5,7", "\"reportedSlots\":[5,7,8]", false)]
    [InlineData("5,7", "\"reportedSlots\":[5,7,7]", false)]
    [InlineData("5,7", "\"reportedSlots\":[]", false)]
    public async Task SensorAndManifestAreIndependentOfCustody(string slots, string sensor, bool accepted)
    {
        await Check(slots, sensor, accepted, false);
    }

    [Fact]
    public Task PhysicalShiftDoesNotMoveTheFrozenExpectation() => Check("5,7", "", false, true);

    private static async Task Check(string slots, string sensor, bool accepted, bool shift)
    {
        using var fixture = new IntegrationFixture();
        var yaml = File.ReadAllText(Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance", "gate3b_single_lot.yaml"))
            .Replace("    wafers: [", $"    expectedSlots: [{slots}]\n    wafers: [", StringComparison.Ordinal)
            .Replace("\"accessMode\":", "\"sensor\":{" + sensor + "},\"accessMode\":", StringComparison.Ordinal);
        if (shift)
            yaml = yaml.Replace("    slot: 7", "    slot: 11", StringComparison.Ordinal);
        var journal = fixture.At("observation.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3b-run", fixture.Write("observation.yaml", yaml), journal);
        if (accepted) run.AssertSuccess();
        var facts = JsonlJournal.Read(journal).Entries.SelectMany(entry => entry.Record.Facts).ToArray();
        var admission = Assert.Single(facts, fact => fact.Type == MesModule.AdmittedFact);
        var manifest = CanonicalJson.Deserialize<ProductionLot>(admission.Payload).Manifest!;
        Assert.Equal("Scenario", manifest.Source);
        Assert.Equal(slots.Split(',').Select(int.Parse).Order(), manifest.Assignments.Select(entry => entry.Slot));
        var observations = facts.Where(fact => fact.Type == "DeviceCarrierVerificationChanged").ToArray();
        Assert.NotEmpty(observations);
        if (shift)
        {
            var reading = observations.First(o => o.Payload.TryGetProperty("observedSlots", out _));
            Assert.Equal(new[] { 5, 11 }, reading.Payload.GetProperty("observedSlots").EnumerateArray().Select(n => n.GetInt32()));
        }
        Assert.Equal(accepted, observations.Any(f => f.Payload.GetProperty("accessGranted").GetBoolean()));
        Assert.Equal(accepted, facts.Any(f => f.Type == "DeviceJobCreated"));
        Assert.Equal(accepted, facts.Any(f => f.Type == MesModule.VisitCompletedFact));
        if (!accepted) Assert.DoesNotContain(facts, f => f.Type == "ProcessingStarted");
    }
}
