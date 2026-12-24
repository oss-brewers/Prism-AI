namespace Prism.Agents.Guardrails;

/// <summary>A check on a run's final answer, before the run ends with it (design 06, section 9; SEC-1). A change replaces the output, and a
/// block ends the run failed and withholds the output from the result.</summary>
public interface IOutputGuardrail
{
    /// <summary>The guardrail's identifier, unique among the guardrails of its stage.</summary>
    string Id { get; }

    /// <summary>Judges the output.</summary>
    /// <param name="context">The output and whose run it is.</param>
    /// <param name="ct">Cancelled when the guardrail's time is up.</param>
    /// <returns>The verdict.</returns>
    ValueTask<GuardrailVerdict> CheckAsync(OutputGuardrailContext context, CancellationToken ct);
}
