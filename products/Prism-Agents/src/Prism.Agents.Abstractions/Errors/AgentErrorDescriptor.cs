namespace Prism.Agents;

/// <summary>What one code of the catalogue means: its kind, whether a retry can succeed, and its default message.</summary>
/// <param name="Code">The stable code.</param>
/// <param name="Kind">The kind of failure.</param>
/// <param name="Retryable">Whether a retry of the same request can succeed.</param>
/// <param name="DefaultMessage">The message used when the caller gives none.</param>
public sealed record AgentErrorDescriptor(string Code, ErrorKind Kind, bool Retryable, string DefaultMessage);
