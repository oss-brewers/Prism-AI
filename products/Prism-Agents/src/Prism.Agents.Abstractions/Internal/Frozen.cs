using System.Collections.ObjectModel;
using System.Text.Json;

namespace Prism.Agents.Internal;

/// <summary>Copies a collection given to an immutable value, so that a caller who keeps the original cannot change the value afterwards.</summary>
internal static class Frozen
{
    public static IReadOnlyList<T> List<T>(IEnumerable<T>? items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var copy = items.ToArray();
        return copy.Length == 0 ? [] : Array.AsReadOnly(copy);
    }

    public static IReadOnlyDictionary<string, string> Map(IReadOnlyDictionary<string, string>? items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(items, StringComparer.Ordinal));
    }

    public static IReadOnlyDictionary<string, string> Headers(IReadOnlyDictionary<string, string>? items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(items, StringComparer.OrdinalIgnoreCase));
    }

    public static IReadOnlyDictionary<string, JsonElement> Json(IReadOnlyDictionary<string, JsonElement>? items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return new ReadOnlyDictionary<string, JsonElement>(items.ToDictionary(p => p.Key, p => p.Value.Clone(), StringComparer.Ordinal));
    }

    public static bool SameJson(IReadOnlyDictionary<string, JsonElement> a, IReadOnlyDictionary<string, JsonElement> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var other) && JsonElement.DeepEquals(p.Value, other));

    public static bool SameMap(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var other) && string.Equals(p.Value, other, StringComparison.Ordinal));
}
