namespace Prism.Agents.Guardrails;

/// <summary>When the deltas of a final answer reach the caller of an agent with output guardrails (design 06, section 9; NFR-PERF-2).</summary>
public enum OutputRelease
{
    /// <summary>As the model writes them; a block arrives after them as <c>run.failed</c>, and the result withholds the output. The default.</summary>
    Streaming,

    /// <summary>Only after the output guardrails have passed the answer; nothing that is later blocked is released, at the price of the delay.</summary>
    AfterGuardrails,
}
