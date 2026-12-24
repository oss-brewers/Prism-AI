using Prism.Agents.Tenancy;

namespace Prism.Agents.Sandbox;

/// <summary>The one way to run code that a model or a user wrote (design 10, section 1; SBX-1): no package of the framework runs such code in
/// the host's process or directly on the host. A provider is a singleton called from many runs at once; several may be registered, and the
/// policy evaluator of the core chooses among them. An adapter throws the port exceptions of design 01, section 8, and retries nothing.</summary>
public interface ISandboxProvider
{
    /// <summary>What the provider says of itself.</summary>
    SandboxProviderDescriptor Descriptor { get; }

    /// <summary>Measures the isolation level the provider's runtime really gives on this machine, with a throw-away sandbox (SBX-3). The level
    /// that is reported is the level that runs, never the level that the configuration names.</summary>
    /// <param name="ct">Cancels the probe.</param>
    /// <returns>The level.</returns>
    ValueTask<SandboxIsolation> ProbeIsolationAsync(CancellationToken ct);

    /// <summary>Returns the sandbox kept for the spec's tenant, session and image, or makes one (design 10, section 3). A provider that keeps
    /// nothing between executions makes a new one each time and does not declare <see cref="SandboxCapabilities.Sessions"/>. A provider that
    /// cannot reach the spec's minimum level refuses.</summary>
    /// <param name="spec">The tenant, session, language, minimum level, limits, network and idle limit.</param>
    /// <param name="ct">Cancels the acquisition.</param>
    /// <returns>The sandbox, which the caller disposes of.</returns>
    ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct);

    /// <summary>Checks that the provider can serve.</summary>
    /// <param name="ct">Cancels the check.</param>
    /// <returns>The provider's health.</returns>
    ValueTask<SandboxHealth> CheckHealthAsync(CancellationToken ct);

    /// <summary>Ends a session (design 10, section 3): every sandbox the provider keeps for the tenant and the session is destroyed with its
    /// files, at once or, while one is in use, when it is released. A provider that keeps nothing between acquisitions has nothing to end.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="session">The session.</param>
    /// <param name="ct">Cancels the wait; the session is ended all the same.</param>
    /// <returns>Whether the provider kept a sandbox for the session.</returns>
    ValueTask<bool> EndSessionAsync(TenantId tenant, SessionId session, CancellationToken ct) => ValueTask.FromResult(false);
}
