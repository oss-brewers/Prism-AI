namespace Prism.Agents;

/// <summary>A failure, as a value with a stable code (design 01, section 8; EXT-6). Every code is a constant of
/// <see cref="AgentErrorCodes"/> and is described in the <see cref="AgentErrorCatalogue"/>.</summary>
/// <param name="Code">The stable code, such as <c>run.step_limit</c>.</param>
/// <param name="Kind">What went wrong, in terms a caller can act on.</param>
/// <param name="Message">A message for a person. It carries no content of the run and no secret.</param>
/// <param name="Retryable">Whether a retry of the same request can succeed.</param>
/// <param name="RetryAfter">How long to wait before a retry, where the dependency said.</param>
/// <param name="Metadata">Further facts about the failure, such as the setting or the limit concerned.</param>
public sealed record AgentError(string Code, ErrorKind Kind, string Message, bool Retryable,
    TimeSpan? RetryAfter = null, IReadOnlyDictionary<string, object?>? Metadata = null);
