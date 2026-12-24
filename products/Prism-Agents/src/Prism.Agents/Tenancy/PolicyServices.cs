using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Prism.Agents.Sandbox;
using Prism.Agents.Security;
using Prism.Agents.Storage;

namespace Prism.Agents.Tenancy;

/// <summary>The services of the core that apply a tenant's settings, its secrets and the sandbox policy, one set for each container: the
/// settings in effect with their cache, the secret cache, the isolation probe, the policy evaluator and the sandboxes of sessions. They are not registered, because each
/// registration of the core is an extension point a host may replace (design 03, section 4), and these are its own machinery; each component
/// that needs them finds them here, from any service provider of the container.</summary>
internal sealed class PolicyServices
{
    private static readonly ConditionalWeakTable<object, PolicyServices> Sets = [];

    private PolicyServices(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<PrismAgentsOptions>>();
        var time = services.GetRequiredService<TimeProvider>();
        var loggers = services.GetService<ILoggerFactory>();
        Settings = new TenantSettingsProvider(services.GetRequiredService<ITenantStore>(), options, time, loggers);
        Secrets = new SecretCache(services, options, time);
        Probe = new SandboxIsolationProbe(loggers);
        Sandbox = new SandboxPolicyEvaluator(services.GetServices<ISandboxProvider>(), Probe, Settings, options, Diagnostics.AgentMetrics.Of(services), time);
        SandboxSessions = new SandboxSessionManager(Sandbox, services.GetServices<ISandboxProvider>(), time);
    }

    public TenantSettingsProvider Settings { get; }

    public SecretCache Secrets { get; }

    public SandboxIsolationProbe Probe { get; }

    public SandboxPolicyEvaluator Sandbox { get; }

    public SandboxSessionManager SandboxSessions { get; }

    /// <summary>The set of a container. Every provider of one container, its root and its scopes, has one scope factory, which keys the set.</summary>
    public static PolicyServices Of(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var key = (object?)services.GetService<IServiceScopeFactory>() ?? services;
        return Sets.GetValue(key, _ => new PolicyServices(services));
    }
}
