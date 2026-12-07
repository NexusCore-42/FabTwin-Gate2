using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FabTwin.Contracts;

public sealed record SimulationState
{
    public static SimulationState Empty { get; } = new(ImmutableSortedDictionary<string, JsonElement>.Empty);

    [JsonConstructor]
    public SimulationState(ImmutableSortedDictionary<string, JsonElement> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        Values = values.WithComparers(StringComparer.Ordinal);
    }

    public ImmutableSortedDictionary<string, JsonElement> Values { get; }

    public JsonElement? Get(string key) => Values.TryGetValue(key, out var value) ? value : null;

    public SimulationState Set(string key, JsonElement value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return new(Values.SetItem(key, value.Clone()));
    }

    public SimulationState Remove(string key) => new(Values.Remove(key));
}
