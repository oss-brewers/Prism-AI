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

    private static IEnumerable<JsonElement> Operands(Rule rule) => rule switch
    {
        RuleGroup group => group.Rules.SelectMany(Operands),
        RuleLeaf leaf => leaf.Right is { } right ? [leaf.Left, right] : [leaf.Left],
        _ => [],
    };
}
