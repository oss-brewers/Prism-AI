using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents.Sandbox;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing.Sandbox;

namespace Prism.Agents.Tests.Sandboxes;

/// <summary>A container of Prism-Agents with sandbox providers, and the requests that the tests of WP-6.1 share.</summary>
internal static class Sandboxes
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TenantId Acme { get; } = new("acme");

    public static (ServiceProvider Services, PolicyServices Policy) Create(Action<PrismAgentsOptions>? configure = null, ILoggerProvider? logs = null, params ISandboxProvider[] providers)
    {
        var services = new ServiceCollection();
        foreach (var provider in providers)
        {
            services.AddSingleton(provider);
        }

        if (logs is not null)
        {
            services.AddLogging(b => b.AddProvider(logs));
        }

        services.AddPrismAgents(o => configure?.Invoke(o));
        services.AddSingleton<Prism.Agents.Security.IPermissionAuthorizer>(Tests.Authorization.GrantAllAuthorizer.Instance);
        var built = services.BuildServiceProvider();
        return (built, PolicyServices.Of(built));
    }

    public static SandboxAcquireRequest Request(TenantId? tenant = null, SandboxPolicy? agent = null) =>
        new(tenant ?? Acme, SessionId.New(TimeProvider.System), FakeSandboxProvider.Language) { Agent = agent };

    public static AgentDefinition CodeAgent(SandboxPolicy? policy = null) =>
        new Prism.Agents.Definition.AgentBuilder("coder").WithInstructions("Compute.").UseModel("scripted/helper")
            .AddTool(Definition.Agents.WithSchema("run_code", """{"type":"object"}"""), Tools.ToolRisk.StateChanging, t => t.RequiresSandbox = true)
            .WithSandbox(policy ?? new SandboxPolicy()).Build();
}
