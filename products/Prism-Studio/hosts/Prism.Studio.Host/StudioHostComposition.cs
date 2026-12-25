using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using Prism.Agents;
using Prism.Agents.Diagnostics;
using Prism.Agents.PrismWorkflow;
using Prism.Gateway;
using Prism.Gateway.Diagnostics;
using Prism.Studio.Planes.InProcess;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;
using Prism.Workflows.Messaging.PostgreSql;
using Prism.Workflows.Stores.PostgreSql;

namespace Prism.Studio.Host;

/// <summary>The composition of the host (L11, section 2). The order is the specification: a later registration depends on an earlier one.</summary>
public static class StudioHostComposition
{
    /// <summary>The tag of the checks that <c>/health/live</c> runs.</summary>
    public const string LiveTag = "live";

    /// <summary>The tag of the checks that <c>/health/ready</c> runs.</summary>
    public const string ReadyTag = "ready";

    /// <summary>Composes the host for the roles that configuration names. Throws <see cref="StudioConfigurationException"/>, naming each key,
    /// when the configuration is wrong.</summary>
    public static StudioHostSettings AddPrismStudioHost(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var settings = StudioHostSettings.Read(builder.Configuration);
        var services = builder.Services;
        services.AddSingleton(settings);
        services.AddSingleton(TimeProvider.System);
        services.Configure<HostOptions>(o => o.ShutdownTimeout = settings.ShutdownGrace);

        // Foundations: the data source that every part of the host shares, and the health checks.
        var health = services.AddHealthChecks()
            .AddCheck("prism-studio-live", () => HealthCheckResult.Healthy(), [LiveTag]);
        if (settings.ConnectionString is not null)
        {
            services.AddSingleton(_ => new NpgsqlDataSourceBuilder(settings.ConnectionString) { Name = "prism-studio" }.Build());
            services.AddPrismStudioStores();
            health.AddCheck<StudioStoreHealthCheck>(StudioStoreHealthCheck.Name, HealthStatus.Unhealthy, [ReadyTag]);
            if (settings.Has(HostRoles.Design) || settings.Has(HostRoles.Apps))
            {
                services.AddPrismStudioOutboxDispatch();
                services.AddPrismStudioWorkspaces(settings.Tenancy);
            }
        }

        // The components, lowest first. Each is registered once and shared by everything above it.
        if (settings.LoadsComponents)
        {
            AddComponents(builder, settings, health);
        }

        return settings;
    }

    private static void AddComponents(WebApplicationBuilder builder, StudioHostSettings settings, IHealthChecksBuilder health)
    {
        var services = builder.Services;
        var configuration = builder.Configuration;
        var connection = settings.ConnectionString!;

        // The components' own sections (Prism:Gateway:*, Prism:Agents:*) keep their own settings; the shared connection string fills
        // only what they leave empty.
        // Prism Gateway, on the shared data source; the providers a deployment names in Prism:Gateway:Connections.
        services.AddPrismGateway(configuration)
            .AddPostgreSqlStores(configuration, o => o.ConnectionString ??= connection)
            .AddAnthropic()
            .AddOpenAI()
            .AddOllama();
        health.AddPrismGatewayStore();

        // Prism-Agents, on Prism AI Workflow's durable run host, both on PostgreSQL.
        var agents = services.AddPrismAgents(configuration);
        agents.AddPostgreSqlStores(configuration, o => o.ConnectionString ??= connection);
        agents.UsePrismWorkflowHost(configuration, host =>
        {
            host.ConfigureServices(s => s.AddPostgreSqlStores(connection).AddPostgreSqlMessaging());
            host.MigrateSchemaWith(async (owner, ct) => (await new WorkflowMigrator(owner).MigrateAsync(ct)).Applied);
        });
        agents.UseStudioComponentIdentity();
        health.AddPrismAgentsHealthChecks();

        // The planes over them: every module reaches a component only through these (L06, section 2.1).
        services.AddStudioInProcessPlanes();
    }

    /// <summary>Maps what every host serves: <c>/health/live</c> and <c>/health/ready</c>.</summary>
    public static WebApplication MapPrismStudioHost(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (app.Services.GetService<StudioTenancyOptions>() is not null)
        {
            app.UsePrismStudioWorkspaces();
        }

        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = r => r.Tags.Contains(LiveTag) });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = r => r.Tags.Contains(ReadyTag) || r.Tags.Contains(LiveTag) });
        return app;
    }
}
