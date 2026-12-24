using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Diagnostics;
using Prism.Agents.PrismWorkflow;
using Prism.Agents.Sandbox;
using Prism.Agents.Security;
using Prism.Agents.Server;
using Prism.Agents.Tenancy;

namespace Prism.Agents.DocumentationTests.Snippets.Operations;

// The code of docs/operations/deployment.md, health.md and sandbox-setup.md. Each region is shown on its page.
internal static class Hosting
{
    #region composition
    // The host's composition of Prism-Agents, in one public type: the host calls it at start, and `prism-agents --host <assembly>` runs
    // exactly the same registrations for content rekey, sandbox probe, trace, the tenants commands and eval.
    public sealed class SupportComposition : IPrismAgentsComposition
    {
        public void Compose(PrismAgentsBuilder agents, IConfiguration configuration)
        {
            agents.Services.AddSingleton<IPermissionAuthorizer, MyAuthorizer>();
            agents
                .UseTenantResolver(TenantResolvers.FromClaim("tenant_id"))
                .AddPostgreSqlStores(configuration)
                .UseKeyProvider<MyKeyProvider>()
                .UsePrismWorkflowHost(configuration, host => host.RunBackgroundServices(RoleOf(configuration)))
                .AddContainerSandbox(configuration);
        }

        // One build, several shapes: the role comes from the deployment's own setting.
        private static RunHostRole RoleOf(IConfiguration configuration) =>
            Enum.TryParse<RunHostRole>(configuration["MyApp:Role"], out var role) ? role : RunHostRole.All;
    }
    #endregion

    public static WebApplication Program(string[] args)
    {
        #region program
        var builder = WebApplication.CreateBuilder(args);
        var agents = builder.Services.AddPrismAgents(builder.Configuration);
        new SupportComposition().Compose(agents, builder.Configuration);
        builder.Services.AddPrismAgentsServer();   // the HTTP routes' services and the health checks
        builder.Services.AddAuthentication();      // the deployment's own schemes
        builder.Services.AddAuthorization();

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapPrismAgents("/agents-api").RequireAuthorization();   // also maps /health/live and /health/ready
        #endregion
        return app;
    }

    public static WebApplication HealthWithoutServer(string[] args)
    {
        #region health
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddPrismAgents(builder.Configuration);
        builder.Services.AddHealthChecks().AddPrismAgentsHealthChecks(timeout: TimeSpan.FromSeconds(2));

        var app = builder.Build();
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = c => c.Tags.Contains(PrismAgentsHealthTags.Live) });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains(PrismAgentsHealthTags.Ready) });
        #endregion
        return app;
    }

    public static void Sandboxes(IServiceCollection services, IConfiguration configuration)
    {
        #region container-sandbox
        services.AddPrismAgents(configuration, o => o.Sandbox.MinimumIsolation = SandboxIsolation.UserSpaceKernel)
            .AddContainerSandbox(configuration, o => o.Runtime = "runsc");   // gVisor
        #endregion
    }

    public static void RemoteSandbox(IServiceCollection services, IConfiguration configuration)
    {
        #region remote-sandbox
        services.AddPrismAgents(configuration)
            .AddRemoteSandbox(configuration);   // Prism:Agents:Sandbox:Remote: Url, TokenSecret, TrustedIsolation
        #endregion
    }

    private sealed class MyAuthorizer : IPermissionAuthorizer
    {
        public ValueTask<bool> IsGrantedAsync(System.Security.Claims.ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
            ValueTask.FromResult(false);
    }

    private sealed class MyKeyProvider : IKeyProvider
    {
        public ValueTask<DataKey> GetCurrentKeyAsync(TenantId tenant, string purpose, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<DataKey?> GetKeyAsync(TenantId tenant, string purpose, string keyId, CancellationToken ct) => throw new NotSupportedException();
    }
}
