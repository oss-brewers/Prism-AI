using System.Text.Json;
using Prism.Studio.Canvas.References;

namespace Prism.Studio.Nodes.Execution;

/// <summary>A rule of a node's configuration (L03, section 4), as a switch's case or a loop's <c>until</c> holds it, evaluated at run time: read from
/// the configuration as written, each operand resolved against the run's variables, then <see cref="RuleEvaluator"/> (T5.4) in place of the moved
/// text conditions.</summary>
public static class FlowRules
{
    /// <summary>Whether a rule holds; false for a value that is not a rule.</summary>
    public static async ValueTask<bool> HoldsAsync(JsonElement written, ReferenceResolver references, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(references);
        if (written.ValueKind != JsonValueKind.Object || RuleChecker.Read(written) is not { } rule)
        {
            return false;
        }

        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var operand in Operands(rule))
        {
            var key = operand.GetRawText();
            if (!values.ContainsKey(key))
            {
                values[key] = await references.ResolveValueAsync(operand, cancellationToken).ConfigureAwait(false);
            }
        }

        return RuleEvaluator.Evaluate(rule, operand => values.TryGetValue(operand.GetRawText(), out var value) ? value : operand);
    }

    /// <summary>The values of a rule's operands that do not read the event, resolved now against the run's variables, keyed by each operand as
    /// written; a wait-event keeps them with its question, so that its rule is judged on an event later without the run (T7.3, T9.4).</summary>
    public static async ValueTask<IReadOnlyDictionary<string, JsonElement>> ResolveBesidesEventAsync(JsonElement written, ReferenceResolver references,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(references);
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (written.ValueKind != JsonValueKind.Object || RuleChecker.Read(written) is not { } rule)
        {
            return values;
        }

        foreach (var operand in Operands(rule).Where(o => !ReadsEvent(o)))
        {
            values.TryAdd(operand.GetRawText(), await references.ResolveValueAsync(operand, cancellationToken).ConfigureAwait(false));
        }

        return values;
    }

    /// <summary>Whether an event holds a wait's rule: an operand that reads <c>{{event}}</c> or <c>{{event.a.b}}</c> takes the event's payload or
    /// its member, one kept with the wait takes that value, and any other is itself. A value that is not a rule holds for every event.</summary>
    public static bool EventHolds(JsonElement written, IReadOnlyDictionary<string, JsonElement> kept, JsonElement payload)
    {
        ArgumentNullException.ThrowIfNull(kept);
        if (written.ValueKind != JsonValueKind.Object || RuleChecker.Read(written) is not { } rule)
        {
            return true;
        }

        return RuleEvaluator.Evaluate(rule, operand => ReadsEvent(operand) ? EventValue(operand.GetString()!, payload)
            : kept.TryGetValue(operand.GetRawText(), out var value) ? value : operand);
    }

    private static bool ReadsEvent(JsonElement operand) =>
        operand.ValueKind == JsonValueKind.String && operand.GetString() is { } text && text.StartsWith("{{event", StringComparison.Ordinal) && text.EndsWith("}}", StringComparison.Ordinal)
        && (text.Length == "{{event}}".Length || text["{{event".Length] == '.');

    private static JsonElement EventValue(string reference, JsonElement payload)
    {
        var current = payload;
        foreach (var name in reference[2..^2].Split('.').Skip(1))
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(name, out current))
            {
                return default;
            }
        }

        return current;
    }

    private static IEnumerable<JsonElement> Operands(Rule rule) => rule switch
    {
        RuleGroup group => group.Rules.SelectMany(Operands),
        RuleLeaf leaf => leaf.Right is { } right ? [leaf.Left, right] : [leaf.Left],
        _ => [],
    };
}
