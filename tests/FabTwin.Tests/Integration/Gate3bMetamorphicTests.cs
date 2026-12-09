using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using FabTwin.Cim.Mcs;
using FabTwin.Cim.Mes;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class Gate3bMetamorphicTests
{
    [Fact]
    public async Task ReorderingSemanticallyUnorderedYamlCollectionsPreservesTheJournalAndState()
    {
        using var fixture = new IntegrationFixture();
        var lines = File.ReadAllLines(SingleLot).ToList();
        foreach (var section in new[] { "equipment", "nodes", "segments", "zones", "vehicles", "endpoints",
                     "carriers", "wafers", "routes", "tools", "lots" })
            ReverseRows(lines, section);
        var permuted = fixture.Write("permuted.yaml", string.Join("\n", lines));
        Assert.False(File.ReadAllLines(SingleLot).SequenceEqual(lines));
        var originalJournal = fixture.At("original.jsonl");
        var permutedJournal = fixture.At("permuted.jsonl");
        var original = await Run(SingleLot, originalJournal);
        var variant = await Run(permuted, permutedJournal);
        Assert.Equal(original, variant);
        Assert.Equal(FileHash(originalJournal), FileHash(permutedJournal));
    }

    [Fact]
    public async Task ASeedChangeWithoutRandomConsumersChangesTheManifestOnly()
    {
        using var fixture = new IntegrationFixture();
        var originalJournal = fixture.At("original.jsonl");
        var variantJournal = fixture.At("seed-change.jsonl");
        var replacement = new Regex("^seed: \\d+$", RegexOptions.Multiline | RegexOptions.CultureInvariant);
        var changed = replacement.Replace(File.ReadAllText(SingleLot).ReplaceLineEndings("\n"), "seed: 930", 1);
        var path = fixture.Write("seed-change.yaml", changed);
        var original = await Run(SingleLot, originalJournal);
        var variant = await Run(path, variantJournal);
        var log = JsonlJournal.Read(originalJournal);
        var otherLog = JsonlJournal.Read(variantJournal);
        Assert.NotEqual(log.Manifest.Seed, otherLog.Manifest.Seed);
        Assert.NotEqual(FileHash(originalJournal), FileHash(variantJournal));
        Assert.Equal(log.Entries.Select(entry => CanonicalJson.Hash(entry.Record)),
            otherLog.Entries.Select(entry => CanonicalJson.Hash(entry.Record)));
        Assert.All(otherLog.Entries, entry => Assert.Empty(entry.Record.RandomChanges));
        using var reference = JsonDocument.Parse(original.StandardOutput);
        using var changedSummary = JsonDocument.Parse(variant.StandardOutput);
        foreach (var property in new[] { "stateHash", "checkpointHash" })
            Assert.Equal(reference.RootElement.GetProperty(property).GetString(),
                changedSummary.RootElement.GetProperty(property).GetString());
    }

    [Fact]
    public async Task ANewQualifiedToolDoesNotCreateADuplicateDispatchOrVisit()
    {
        using var fixture = new IntegrationFixture();
        var configured = File.ReadAllText(SingleLot);
        var tools = configured[configured.IndexOf("  - id: etch-a", StringComparison.Ordinal)..configured.IndexOf("  - id: etch-b", StringComparison.Ordinal)];
        var added = tools.Replace("etch-a", "etch-0", StringComparison.Ordinal)
            .Replace("lp-a", "lp-0", StringComparison.Ordinal);
        var newTool = """
            tools:
              - group: ETCH
                equipment: etch-0
                port: lp-0
            """;
        var endpoint = """
              - kind: LoadPort
                owner: lp-0
                slot: 1
                node: port-a-node
                equipment: etch-0
            carriers:
            """;
        var path = fixture.Write("added-tool.yaml", configured.Replace("nodes:", added + "nodes:", StringComparison.Ordinal)
            .Replace("carriers:", endpoint, StringComparison.Ordinal)
            .Replace("tools:", newTool, StringComparison.Ordinal));
        var journal = fixture.At("added-tool.jsonl");
        var summary = await Run(path, journal);
        using var result = JsonDocument.Parse(summary.StandardOutput);
        var root = result.RootElement;
        var visit = CanonicalJson.Deserialize<OperationVisit>(Assert.Single(root.GetProperty("visits").EnumerateArray()));
        var decision = Assert.Single(root.GetProperty("dispatchDecisions").EnumerateArray());
        Assert.Equal("etch-0", visit.Equipment!.Value.Value);
        Assert.Equal("etch-0", decision.GetProperty("selected").GetProperty("equipment").GetProperty("value").GetString());
        Assert.Equal(2, decision.GetProperty("candidates").GetArrayLength());
        Assert.Single(Facts(journal), fact => fact.Type == MesModule.VisitCompletedFact);
    }

    [Fact]
    public async Task AnotherOhtCanBeAssignedWithoutChangingMaterialMembership()
    {
        using var fixture = new IntegrationFixture();
        var additionalOht = """
              - id: oht-0
                initialNode: stock-node
            endpoints:
            """;
        var path = fixture.Write("added-oht.yaml",
            File.ReadAllText(SingleLot).Replace("endpoints:", additionalOht, StringComparison.Ordinal));
        var journal = fixture.At("added-oht.jsonl");
        await Run(path, journal);
        var config = Gate3bScenarioConfiguration.Load(path);
        Assert.Equal(3, config.Logistics.Fleet.Vehicles.Length);
        var pickup = Facts(journal).First(fact => fact.Type == MaterialModule.CarrierMovedFact &&
            fact.Payload.GetProperty("to").GetProperty("kind").GetString() == nameof(CarrierLocationKind.Oht));
        Assert.Equal("oht-0", pickup.Payload.GetProperty("to").GetProperty("owner").GetString());
        var final = AssertMaterialAcrossBatches(journal, config);
        Assert.All(final.Wafers, wafer => Assert.Equal(WaferLocationKind.CarrierSlot, wafer.Location.Kind));
        Assert.Equal(config.Logistics.Scenario.Material.Carriers.Single(carrier => carrier.Id.Value == "foup-a").Location,
            final.Carriers.Single(carrier => carrier.Id.Value == "foup-a").Location);
    }

    [Fact]
    public async Task ReducingAnOccupiedBufferToOneSlotPreservesLegalCapacityAndBackpressureRecovery()
    {
        using var fixture = new IntegrationFixture();
        var scenario = PathToScenario("gate3b_transport_backpressure.yaml");
        var spare = """
              - kind: BufferSlot
                owner: buffer
                slot: 2
                node: buffer-node
            carriers:
            """;
        var expanded = fixture.Write("buffer-two-slots.yaml",
            File.ReadAllText(scenario).Replace("carriers:", spare, StringComparison.Ordinal));
        var expandedJournal = fixture.At("buffer-two-slots.jsonl");
        await Run(expanded, expandedJournal);
        var reducedJournal = fixture.At("buffer-one-slot.jsonl");
        await Run(scenario, reducedJournal);
        foreach (var (path, journal, capacity) in new[] { (expanded, expandedJournal, 2), (scenario, reducedJournal, 1) })
        {
            var config = Gate3bScenarioConfiguration.Load(path);
            Assert.Equal(capacity, config.Logistics.Fleet.Endpoints.Count(item => item.Location.Kind == CarrierLocationKind.BufferSlot));
            var final = AssertMaterialAcrossBatches(journal, config);
            var buffer = Assert.Single(final.Carriers, carrier => carrier.Location.Kind == CarrierLocationKind.BufferSlot);
            Assert.Equal(1, buffer.Location.Slot);
            Assert.Single(Facts(journal), fact => fact.Type == MesModule.VisitCompletedFact);
        }
    }

    [Fact]
    public async Task DelayingLotReleaseCannotAllowEarlierMovementDispatchOrProcessing()
    {
        using var fixture = new IntegrationFixture();
        var originalRelease = Assert.Single(Gate3bScenarioConfiguration.Load(SingleLot).Lots).ReleaseTime.Microseconds;
        var delayedRelease = originalRelease + 31;
        var source = File.ReadAllText(SingleLot);
        var path = fixture.Write("later-release.yaml", source.Replace(FormattableString.Invariant($"releaseMicroseconds: {originalRelease}"),
            FormattableString.Invariant($"releaseMicroseconds: {delayedRelease}"), StringComparison.Ordinal));
        var journal = fixture.At("later-release.jsonl");
        await Run(path, journal);
        var facts = Facts(journal);
        var released = Assert.Single(facts, fact => fact.Type == MesModule.ReleasedFact);
        Assert.Equal(delayedRelease, released.OccurredAt.Microseconds);
        var work = facts.Where(fact => fact.Type == MesModule.DispatchDecisionFact || fact.Type == McsModule.RequestedFact ||
            fact.Type == MaterialModule.CarrierMovedFact || fact.Type == EquipmentFacts.ProcessingStarted).ToArray();
        Assert.Contains(work, fact => fact.Type == EquipmentFacts.ProcessingStarted);
        Assert.All(work, fact => Assert.True(fact.Id.CommitSequence > released.Id.CommitSequence &&
            fact.OccurredAt.Microseconds >= delayedRelease));
    }

    private static MaterialState AssertMaterialAcrossBatches(string journal, Gate3bScenarioConfiguration config)
    {
        var expected = config.Logistics.Scenario.Material;
        var reducer = new MaterialModule();
        var state = SimulationState.Empty;
        foreach (var commit in JsonlJournal.Read(journal).Entries.Select(entry => entry.Record))
        {
            var changes = commit.Facts.Where(fact => fact.Module == "material").ToArray();
            if (changes.Length == 0)
                continue;
            foreach (var fact in changes)
                state = reducer.Apply(fact, state);
            var ledger = ReadMaterial(state);
            Assert.Equal(expected.Wafers.Select(item => item.Id).OrderBy(id => id.Value, StringComparer.Ordinal),
                ledger.Wafers.Select(item => item.Id).OrderBy(id => id.Value, StringComparer.Ordinal));
            Assert.Equal(expected.Carriers.Select(item => item.Id).OrderBy(id => id.Value, StringComparer.Ordinal),
                ledger.Carriers.Select(item => item.Id).OrderBy(id => id.Value, StringComparer.Ordinal));
            Assert.Equal(ledger.Carriers.Length, ledger.Carriers.Select(item => item.Location).Distinct().Count());
            Assert.Equal(ledger.Wafers.Length, ledger.Wafers.Select(item => item.Location).Distinct().Count());
            var buffer = ledger.Carriers.Where(item => item.Location.Kind == CarrierLocationKind.BufferSlot).ToArray();
            Assert.All(buffer, carrier => Assert.Contains(config.Logistics.Fleet.Endpoints, item => item.Location == carrier.Location));
        }
        return ReadMaterial(state);
    }

    private static MaterialState ReadMaterial(SimulationState state) =>
        CanonicalJson.Deserialize<MaterialState>(state.Get(MaterialModule.StateKey)!.Value);

    private static async Task<ProcessResult> Run(string scenario, string journal)
    {
        var result = await IntegrationFixture.RunAsync("gate3b-run", scenario, journal);
        result.AssertSuccess();
        return result;
    }

    private static void ReverseRows(List<string> lines, string section)
    {
        var start = lines.IndexOf(section + ":");
        if (start < 0)
            return;
        var end = lines.FindIndex(start + 1, line => line.Length > 0 && !char.IsWhiteSpace(line[0]) && line[0] != '#');
        if (end < 0)
            end = lines.Count;
        var rowStarts = Enumerable.Range(start + 1, end - start - 1)
            .Where(index => lines[index].StartsWith("  - ", StringComparison.Ordinal)).Append(end).ToArray();
        if (rowStarts.Length <= 2)
            return;
        var rows = rowStarts.Zip(rowStarts.Skip(1), (from, to) => lines.GetRange(from, to - from))
            .Reverse().SelectMany(row => row).ToArray();
        lines.RemoveRange(rowStarts[0], end - rowStarts[0]);
        lines.InsertRange(rowStarts[0], rows);
    }

    private static Fact[] Facts(string journal) =>
        JsonlJournal.Read(journal).Entries.SelectMany(entry => entry.Record.Facts).ToArray();

    private static byte[] FileHash(string path)
    {
        using var stream = File.OpenRead(path);
        return SHA256.HashData(stream);
    }

    private static string PathToScenario(string filename) =>
        Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance", filename);

    private static string SingleLot => PathToScenario("gate3b_single_lot.yaml");
}
