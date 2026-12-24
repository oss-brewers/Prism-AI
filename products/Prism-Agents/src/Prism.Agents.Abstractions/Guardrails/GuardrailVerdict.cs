using System.Text.Json;

namespace Prism.Agents.Guardrails;

/// <summary>What a guardrail decides (design 06, section 9; SEC-1): allow what it judged, change it, block it, or escalate it to a person. A
/// guardrail that throws, or does not answer within its time, blocks (SEC-9).</summary>
public abstract record GuardrailVerdict
{
    private protected GuardrailVerdict()
    {
    }

    /// <summary>Allow what was judged, as it is.</summary>
    public static GuardrailVerdict Allowed { get; } = new Allow();

    /// <summary>What was judged passes.</summary>
    public sealed record Allow : GuardrailVerdict;

    /// <summary>What was judged is replaced: the input's text (a JSON string), a tool call's arguments (a JSON object), or the output (a JSON string,
    /// or the structured output).</summary>
    /// <param name="Replacement">What replaces it.</param>
    /// <param name="Reason">Why.</param>
    public sealed record Change(JsonElement Replacement, string Reason) : GuardrailVerdict;

    /// <summary>What was judged is stopped: the run ends failed with <c>guardrail.blocked</c> for the input or the output; a tool call is denied, and
    /// the model reads the reason.</summary>
    /// <param name="Reason">Why, in words the model or the caller may read.</param>
    public sealed record Block(string Reason) : GuardrailVerdict;

    /// <summary>A person decides: a tool call waits for approval under the approval rule the guardrail's registration names.</summary>
    /// <param name="Reason">Why, for the approver.</param>
    public sealed record Escalate(string Reason) : GuardrailVerdict;
}
