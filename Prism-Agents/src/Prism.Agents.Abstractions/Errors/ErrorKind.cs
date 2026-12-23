namespace Prism.Agents;

/// <summary>The kind of an <see cref="AgentError"/>: what went wrong, in terms that a caller can act on (design 01, section 8; EXT-6).</summary>
public enum ErrorKind
{
    /// <summary>A failure that was not foreseen. Its message says nothing of the cause; the cause is logged.</summary>
    Unexpected,

    /// <summary>The input or the configuration is not valid.</summary>
    Validation,

    /// <summary>The caller may not do this.</summary>
    Forbidden,

    /// <summary>What was named does not exist, or is not visible to the caller.</summary>
    NotFound,

    /// <summary>The request conflicts with the current state.</summary>
    Conflict,

    /// <summary>The request is well formed but cannot be carried out as it is.</summary>
    Unprocessable,

    /// <summary>A dependency refused for load; a retry after a delay can succeed.</summary>
    RateLimited,

    /// <summary>A limit, a budget or a quota was reached.</summary>
    LimitExceeded,

    /// <summary>A policy, a guardrail or a hook denied it.</summary>
    PolicyDenied,

    /// <summary>A dependency failed or could not be reached.</summary>
    DependencyFailed,

    /// <summary>The operation was cancelled.</summary>
    Cancelled,
}
