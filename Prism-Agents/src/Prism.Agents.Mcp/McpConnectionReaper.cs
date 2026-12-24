using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Prism.Agents.Mcp;

/// <summary>Closes idle and aged connections to MCP servers every <see cref="McpOptions.ReaperInterval"/> (design 06, section 7; SEC-12): an
/// idle one after <see cref="McpOptions.IdleTimeout"/>, and every one at <c>Prism:Agents:Secrets:MaxAge</c>, so that a rotated credential takes
/// effect with no restart. It runs on the host's clock.</summary>
internal sealed class McpConnectionReaper(McpConnectionPool pool, IOptions<McpOptions> options, TimeProvider time, ILogger<McpConnectionReaper>? logger = null) : BackgroundService
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    /// <summary>Raised after each sweep with how many connections it closed, for the tests.</summary>
    internal event Action<int>? Swept;

    private PeriodicTimer? _timer;

    // The timer is made when the host starts the reaper, before ExecuteAsync runs on its own task, so that no tick of the clock is missed.
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _timer ??= new PeriodicTimer(options.Value.ReaperInterval, time);
        return base.StartAsync(cancellationToken);
    }

    public override void Dispose()
    {
        _timer?.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var timer = _timer ??= new PeriodicTimer(options.Value.ReaperInterval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    var closed = await pool.CloseExpiredAsync(stoppingToken);
                    Swept?.Invoke(closed);
                }
                catch (Exception failure) when (failure is not OperationCanceledException)
                {
                    _logger.LogWarning(failure, "The sweep of idle connections to MCP servers failed; it runs again at the next interval.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping.
        }
    }
}
