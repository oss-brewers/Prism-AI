using Prism.Agents.Tenancy;

namespace Prism.Agents.Sandbox;

/// <summary>What a sandbox is acquired for (design 10, sections 1 and 3): one tenant and one session, a language, the minimum isolation level,
/// the limits and the network in effect, and how long it may stay idle. The policy evaluator of the core makes it from the deployment's, the
/// tenant's and the agent's policies; a provider applies it as given.</summary>
/// <param name="Tenant">The tenant the sandbox belongs to.</param>
/// <param name="Session">The session the sandbox belongs to.</param>
/// <param name="Language">The language of the programs, such as <c>python</c>.</param>
/// <param name="MinimumIsolation">The level the sandbox must have; a provider that cannot give it refuses.</param>
/// <param name="Limits">The limits of each execution.</param>
/// <param name="Network">The network: none, or a list of destinations.</param>
/// <param name="IdleLimit">How long a kept sandbox may go unused before it is destroyed with its files.</param>
public sealed record SandboxSpec(TenantId Tenant, SessionId Session, string Language, SandboxIsolation MinimumIsolation,
    SandboxLimits Limits, SandboxNetwork Network, TimeSpan IdleLimit);
