namespace Prism.Agents.PrismRag;

/// <summary>What a run does when its knowledge cannot be had (design 07, section 6.8; CTX-10).</summary>
public enum KnowledgeFailure
{
    /// <summary>The run ends failed with <c>knowledge.unavailable</c>: an agent built to answer from documents does not answer without them. The
    /// default.</summary>
    FailRun,

    /// <summary>The run goes on without the passages, and the model is told that knowledge was not available and why.</summary>
    Continue,
}

/// <summary>Why knowledge could not be had (design 07, section 6.8; CTX-10): the error says which.</summary>
public enum KnowledgeFailureCause
{
    /// <summary>Prism-RAG did not answer within the time a call may take.</summary>
    Timeout,

    /// <summary>Prism-RAG, the outbound guard or the identity rules refused the call: a credential it does not accept, a dataset the identity may
    /// not read, an address the guard blocks, or no identity to retrieve as.</summary>
    Refused,

    /// <summary>Prism-RAG could not be reached, failed, or answered with what the recorded contract does not allow.</summary>
    Unavailable,
}

/// <summary>Knowledge could not be had from Prism-RAG (design 07, section 6.8; CTX-10): <c>knowledge.unavailable</c>, with the cause in its
/// message and its metadata (<c>cause</c>: <c>timeout</c>, <c>refused</c> or <c>unavailable</c>).</summary>
public sealed class KnowledgeUnavailableException : AgentException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="cause">Why.</param>
    /// <param name="message">What happened, for the operator and the model; never a credential or a passage.</param>
    /// <param name="inner">The failure underneath.</param>
    public KnowledgeUnavailableException(KnowledgeFailureCause cause, string message, Exception? inner = null)
        : base(AgentErrorCatalogue.Create(AgentErrorCodes.KnowledgeUnavailable, message,
            metadata: new Dictionary<string, object?> { ["cause"] = CauseName(cause) }), inner)
    {
        Cause = cause;
    }

    /// <summary>Why.</summary>
    public KnowledgeFailureCause Cause { get; }

    /// <summary>The name of a cause as the error and the telemetry carry it: <c>timeout</c>, <c>refused</c> or <c>unavailable</c>.</summary>
    /// <param name="cause">The cause.</param>
    /// <returns>Its name.</returns>
    public static string CauseName(KnowledgeFailureCause cause) => cause switch
    {
        KnowledgeFailureCause.Timeout => "timeout",
        KnowledgeFailureCause.Refused => "refused",
        _ => "unavailable",
    };
}
