namespace Prism.Agents.Guardrails;

/// <summary>A check on a run's input, before anything of it reaches a model (design 06, section 9; SEC-1). Guardrails of a stage run in
/// registration order; a change feeds the next one, and the first block ends the stage.</summary>
public interface IInputGuardrail
{
    /// <summary>The guardrail's identifier, unique among the guardrails of its stage: in events, audit records and the configuration hash.</summary>
    string Id { get; }

    /// <summary>Judges the input.</summary>
    /// <param name="context">The input and whose run it is.</param>
    /// <param name="ct">Cancelled when the guardrail's time is up.</param>
    /// <returns>The verdict.</returns>
    ValueTask<GuardrailVerdict> CheckAsync(InputGuardrailContext context, CancellationToken ct);
}
