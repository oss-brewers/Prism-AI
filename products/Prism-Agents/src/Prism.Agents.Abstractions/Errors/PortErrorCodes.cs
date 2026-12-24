namespace Prism.Agents;

/// <summary>The codes that the failures of one port map to (design 01, section 8). Each property is a code of
/// <see cref="AgentErrorCodes"/>; a failure with no code of its own takes <see cref="Unavailable"/>.</summary>
/// <param name="Unavailable">The code of a failure that may pass, and of any failure with no code of its own.</param>
/// <param name="RateLimited">The code of a refusal for load.</param>
/// <param name="Timeout">The code of a call that did not answer in time.</param>
/// <param name="Rejected">The code of a request that can never succeed as it is.</param>
/// <param name="AuthenticationFailed">The code of a refused credential.</param>
/// <param name="CapabilityMissing">The code of a capability the adapter lacks.</param>
public sealed record PortErrorCodes(
    string Unavailable,
    string? RateLimited = null,
    string? Timeout = null,
    string? Rejected = null,
    string? AuthenticationFailed = null,
    string? CapabilityMissing = null)
{
    /// <summary>The codes of a model.</summary>
    public static PortErrorCodes Model { get; } = new(AgentErrorCodes.ModelUnavailable, AgentErrorCodes.ModelRateLimited, AgentErrorCodes.ModelTimeout,
        AgentErrorCodes.ModelBadRequest, AgentErrorCodes.ModelAuthFailed, AgentErrorCodes.ModelCapabilityMissing);

    /// <summary>The codes of a store.</summary>
    public static PortErrorCodes Store { get; } = new(AgentErrorCodes.StoreUnavailable);

    /// <summary>The codes of a sandbox provider.</summary>
    public static PortErrorCodes Sandbox { get; } = new(AgentErrorCodes.SandboxUnavailable, CapabilityMissing: AgentErrorCodes.SandboxControlUnavailable);

    /// <summary>The codes of a knowledge source.</summary>
    public static PortErrorCodes Knowledge { get; } = new(AgentErrorCodes.KnowledgeUnavailable);

    /// <summary>The codes of a tool.</summary>
    public static PortErrorCodes Tool { get; } = new(AgentErrorCodes.ToolFailed);
}
