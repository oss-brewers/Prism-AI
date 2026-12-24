namespace Prism.Agents.Guardrails;

/// <summary>A check on a tool call at screening, after the tool policy and before the approval rules (design 06, sections 3 and 9; SEC-1). A
/// change replaces the arguments, a block denies the call, and an escalation makes it wait for approval.</summary>
public interface IToolCallGuardrail
{
    /// <summary>The guardrail's identifier, unique among the guardrails of its stage.</summary>
    string Id { get; }

    /// <summary>Judges a call.</summary>
    /// <param name="context">The call.</param>
    /// <param name="ct">Cancelled when the guardrail's time is up.</param>
    /// <returns>The verdict.</returns>
    ValueTask<GuardrailVerdict> CheckAsync(ToolCallGuardrailContext context, CancellationToken ct);
}
