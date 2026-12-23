using Prism.Agents.Sandbox;

namespace Prism.Agents;

/// <summary>The deployment's sandbox policy, under <c>Prism:Agents:Sandbox</c> (design 10, sections 2 to 5). A tenant's settings and an
/// agent's definition may tighten it and never loosen it.</summary>
public sealed class SandboxOptions
{
    /// <summary>The id of the provider to use, such as <c>container</c>; when null, the first registered provider that runs the language and
    /// reaches the minimum level.</summary>
    public string? Provider { get; set; }

    /// <summary>The minimum isolation level of every sandbox (SBX-2): at least <see cref="SandboxIsolation.SharedKernel"/>. When null,
    /// <see cref="SandboxIsolation.UserSpaceKernel"/> in a multi-tenant deployment and <see cref="SandboxIsolation.SharedKernel"/> where the
    /// host is single-tenant. A multi-tenant deployment that sets shared kernel on purpose is warned of it at every start.</summary>
    public SandboxIsolation? MinimumIsolation { get; set; }

    /// <summary>The limits of one execution (<c>Prism:Agents:Sandbox:Limits</c>).</summary>
    public SandboxLimitsOptions Limits { get; set; } = new();

    /// <summary>The network destinations a tenant's policy may allow, each as <c>host:port</c>; none by default, so no sandbox has a network.</summary>
    public IList<string> AllowedDestinations { get; set; } = [];

    /// <summary>How long a session's sandbox may go unused before it is destroyed with its files. Positive. Default: 10 minutes.</summary>
    public TimeSpan IdleLimit { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>The minimum level in effect: <see cref="MinimumIsolation"/>, or the default for the tenancy mode.</summary>
    /// <param name="tenancy">The tenancy settings.</param>
    /// <returns>The level.</returns>
    public SandboxIsolation EffectiveMinimum(TenancyOptions tenancy)
    {
        ArgumentNullException.ThrowIfNull(tenancy);
        return MinimumIsolation ?? (tenancy.Mode == TenancyMode.SingleTenant ? SandboxIsolation.SharedKernel : SandboxIsolation.UserSpaceKernel);
    }
}
