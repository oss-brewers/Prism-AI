using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Catalogue.Mcp;

/// <summary>What the projection gives Prism-Agents of a workspace's MCP servers (L06, section 5): every enabled server an administrator accepted,
/// with the accepted hash as its pin.</summary>
public sealed class McpServerProjection(McpServerStore store) : IMcpServerProjectionReader
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<AgentMcpServer>> ReadAsync(WorkspaceId workspace, CancellationToken ct) =>
        [.. (await store.ReadAsync(workspace, null, ct)).Where(r => r.Enabled && r.Accepted).Select(r => r.Projection)];
}

/// <summary>The job <c>mcp-refresh</c> (L11, section 3): every hour, under its lease so that one instance runs it, each enabled server's list is read
/// and kept with its hash, as a refresh does. It never accepts a list: a change waits for an administrator.</summary>
public sealed partial class McpRefreshService(StudioDataSource source, SystemScope system, ILeaseStore leases, IServiceProvider services, TimeProvider time,
    ILogger<McpRefreshService> logger) : BackgroundService
{
    /// <summary>The lease.</summary>
    public const string Lease = "mcp-refresh";

    /// <summary>How long between passes.</summary>
    public static readonly TimeSpan Period = TimeSpan.FromHours(1);

    /// <summary>How long after the host starts the first pass is tried.</summary>
    public static readonly TimeSpan FirstPass = TimeSpan.FromMinutes(5);

    /// <summary>The most servers a pass reads, those read longest ago first.</summary>
    public const int Batch = 500;

    private readonly string _holder = $"{Environment.MachineName}/{Guid.NewGuid():N}";

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(FirstPass, time, stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await leases.TryAcquireAsync(Lease, _holder, Period, stoppingToken))
                {
                    await RefreshAllAsync(stoppingToken);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception.GetType().Name);
            }

            await Task.Delay(Period, time, stoppingToken);
        }
    }

    /// <summary>Reads the list of every enabled server of an active workspace; answers how many were read without failing.</summary>
    public async Task<int> RefreshAllAsync(CancellationToken ct)
    {
        IReadOnlyList<(WorkspaceId Workspace, string Slug)> due;
        using (system.Begin("mcp-refresh: servers"))
        {
            await using var tx = await source.BeginAsync(ct);
            due = await McpServerStore.EnabledAsync(tx, Batch, ct);
        }

        var read = 0;
        foreach (var (workspace, slug) in due)
        {
            try
            {
                using var scope = services.CreateScope();
                var servers = scope.ServiceProvider.GetRequiredService<McpServerService>();
                var by = new Principal(workspace, "system:mcp-refresh", PrincipalKind.System);
                if ((await servers.RefreshAsync(by, slug, ct)).IsSuccess)
                {
                    read++;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogServerFailed(logger, slug, exception.GetType().Name);
            }
        }

        return read;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A pass of the MCP refresh failed ({Error}); the next pass retries.")]
    private static partial void LogFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The list of the MCP server {Server} could not be read ({Error}).")]
    private static partial void LogServerFailed(ILogger logger, string server, string error);
}
