using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Agents.Hosting;
using Prism.Agents.PrismWorkflow;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;
using Prism.Workflows.Messaging.PostgreSql;
using Prism.Workflows.Stores.PostgreSql;

namespace Prism.Agents.IntegrationTests;

/// <summary>The Prism AI Workflow host on PostgreSQL (WP-4.12; design 08, section 3.1; STO-3, FLW-3): one database with the schemas
/// <c>prism_agents</c> and <c>prism_workflow</c>, both migrated with the owner's connection, the second through the run host's
/// <see cref="ISchemaMigration"/> as <c>prism-agents migrate</c> runs it; and processes over it, each a generic host with Prism-Agents' PostgreSQL
/// stores and Prism AI Workflow's PostgreSQL stores and messaging, and no other service. The runtime login holds the application role of each
/// schema.</summary>
internal static class PrismWorkflowOnPostgreSql
{
    public static readonly TenantId Tenant = new("tenant-pg");

    public static readonly JsonElement OrderSchema = JsonElement.Parse("""{"type":"object","properties":{"number":{"type":"string"}},"required":["number"],"additionalProperties":false}""");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A fresh database with both schemas; the owner's and the runtime login's connections.</summary>
    public static async Task<(string Owner, string App)> CreateDatabaseAsync(PostgresFixture db)
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await MigrateWorkflowAsync(owner);
        return (owner, app);
    }

    /// <summary>Migrates <c>prism_workflow</c> as the tool does: every <see cref="ISchemaMigration"/> that the host's composition registers, with the
    /// owner's connection; then grants the runtime login Prism AI Workflow's application role.</summary>
    /// <returns>The scripts applied, by schema.</returns>
    public static async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> MigrateWorkflowAsync(string owner)
    {
        var services = new ServiceCollection();
        services.AddPrismAgents().UsePrismWorkflowHost(host => host.MigrateSchemaWith(async (connection, ct) => (await new WorkflowMigrator(connection).MigrateAsync(ct)).Applied));
        await using var provider = services.BuildServiceProvider();
        var applied = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var migration in provider.GetServices<ISchemaMigration>())
        {
            applied[migration.Component] = await migration.MigrateAsync(owner, Ct);
        }

        await PostgresFixture.ExecuteAsync(owner, $"GRANT {PostgreSqlSchema.ApplicationRole} TO {PostgresFixture.AppLogin}");
        return applied;
    }

    /// <summary>The scripted model of the agent <c>support</c>.</summary>
    public static Task<GatewayTestHost> ModelsAsync(params ScriptedResponse[] script) =>
        GatewayTestHost.Create().WithTenant(Tenant.Value).StartingAt(DateTimeOffset.UtcNow).WithModel("helper", script).BuildAsync();

    /// <summary>The agent <c>support</c>, with <c>refund_order</c>, which needs the approval of <c>user:lead</c>.</summary>
    public static Action<PrismAgentsBuilder> Support(FakeTool refund) => agents => agents.AddAgent("support", a => a
        .WithInstructions("You resolve order problems.").UseModel("scripted/helper")
        .AddTool(refund, ToolRisk.StateChanging).AddTool(RuntimeTools.AskUser())
        .RequireApproval(r => r.ForTool(refund.Name).AssignTo("user:lead")));

    public static FakeTool Refund() => new FakeTool("refund_order", "Refunds an order.", OrderSchema).Returns("Refunded.");

    /// <summary>Starts a run of <c>support</c> for the user <c>cust-1</c>.</summary>
    public static async Task<RunHandle> StartRunAsync(PostgreSqlWorkflowProcess process, string text = "Refund order 42.") =>
        await process.Services.GetRequiredService<IAgentRunner>().StartAsync(new RunRequest
        {
            Agent = "support",
            Input = [new ChatMessage(ChatRole.User, text)],
            User = new RunPrincipal(new UserId("cust-1")),
        }, Ct);

    /// <summary>The run's state once it satisfies the condition, within 60 seconds.</summary>
    public static async Task<RunHostState> StateAsync(PostgreSqlWorkflowProcess process, RunId run, Func<RunHostState, bool> until)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(60));
        while (true)
        {
            if (await process.Host.GetStateAsync(Tenant, run, patience.Token) is { } state && until(state))
            {
                return state;
            }

            await Task.Delay(25, patience.Token);
        }
    }

    public static Task<RunHostState> ParkedAsync(PostgreSqlWorkflowProcess process, RunId run, RunStatus status = RunStatus.WaitingForApproval) =>
        StateAsync(process, run, s => s.Status == status && s.Pending.Count > 0);
}

/// <summary>A process of the host on PostgreSQL: Prism-Agents with its PostgreSQL stores, and the Prism AI Workflow host with Prism AI Workflow's
/// PostgreSQL stores and messaging over the same database.</summary>
internal sealed class PostgreSqlWorkflowProcess : IAsyncDisposable
{
    private readonly IHost _host;
    private int _stopped;

    private PostgreSqlWorkflowProcess(string name, IHost host)
    {
        Name = name;
        _host = host;
    }

    public string Name { get; }

    public IServiceProvider Services => _host.Services;

    public IRunHost Host => Services.GetRequiredService<IRunHost>();

    public static async Task<PostgreSqlWorkflowProcess> StartAsync(string app, string name, GatewayTestHost models, Action<PrismAgentsBuilder> agents,
        Action<PrismAgentsOptions>? options = null, Action<IServiceCollection>? services = null)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = "Test" });
        builder.Logging.ClearProviders();
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(30));
        var prism = builder.Services.AddPrismAgents(o =>
        {
            o.Tenancy.SingleTenant(PrismWorkflowOnPostgreSql.Tenant.Value);
            o.Approvals.DefaultExpiry = TimeSpan.FromHours(1);
            options?.Invoke(o);
        });
        prism.AddPostgreSqlStores(configure: o =>
        {
            o.ConnectionString = app;
            o.AllowInsecureTransport = true;
            o.ManagementConnectionString = PostgresFixture.ManagementOf(app);
        });
        agents(prism);
        prism.UsePrismWorkflowHost(host => host
            .ConfigureServices(s => s.AddPostgreSqlStores(app).AddPostgreSqlMessaging())
            .ConfigureWorkflow(w =>
            {
                w.ReplicaId = name;
                w.Lease.DurationSeconds = 3;
                w.Lease.RenewalSeconds = 1;
                w.Retry.BackoffBaseSeconds = 0.05;
                w.Retry.BackoffCapSeconds = 0.2;
                w.Approvals.PolicyCacheSeconds = 0;
            }));
        builder.Services.Configure<PrismWorkflowRunHostOptions>(o =>
        {
            o.HostInstance = name;
            o.DrainGrace = TimeSpan.FromSeconds(2);
            o.ProjectionSweepInterval = TimeSpan.FromMilliseconds(200);
        });
        builder.Services.AddSingleton(models.Gateway);
        builder.Services.AddSingleton(models.Catalogue);
        services?.Invoke(builder.Services);
        var host = builder.Build();
        await host.StartAsync();
        return new PostgreSqlWorkflowProcess(name, host);
    }

    /// <summary>A graceful stop: the drain asks every run to yield at its next step boundary.</summary>
    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 0)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await StopAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
