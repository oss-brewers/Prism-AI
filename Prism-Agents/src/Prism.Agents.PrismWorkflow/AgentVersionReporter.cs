using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Prism.Agents.PrismWorkflow;

/// <summary>Reports the versions of agents this process holds (design 08, section 3.9): every <see cref="PrismWorkflowRunHostOptions.VersionReportInterval"/>
/// it moves <c>last_seen_at</c> of each registered version forward, so that another process of a rolling deployment knows that a run of such a
/// version can still resume here, within <see cref="PrismWorkflowRunHostOptions.VersionGrace"/>. The catalogue records them first at start-up.</summary>
internal sealed class AgentVersionReporter(IAgentCatalog catalog, IAgentVersionStore versions, IOptions<PrismWorkflowRunHostOptions> options, TimeProvider time,
    ILogger<AgentVersionReporter>? logger = null) : BackgroundService
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    /// <summary>Reports every registered version once.</summary>
    public async Task ReportAsync(CancellationToken ct)
    {
        foreach (var agent in catalog.Registered)
        {
            if (await versions.GetAsync(agent.Name, agent.Version, ct) is { } seen)
            {
                await versions.RecordAsync(seen with { LastSeenAt = time.GetUtcNow() }, ct);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.VersionReportInterval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await ReportAsync(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _logger.LogWarning(e, "The versions of the agents this process holds were not reported; the next report is in {Interval}.", options.Value.VersionReportInterval);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }
}
