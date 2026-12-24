using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Prism.Agents.Lifecycle;

/// <summary>Runs <see cref="RetentionService"/> every <c>Prism:Agents:Retention:Interval</c> in a host process (design 02, section 10), and
/// nothing when the interval is not set: the operator then runs <c>prism-agents retention purge</c>. One process at a time runs a pass, under
/// the store's lock; a pass that fails is logged and the next one tries again.</summary>
internal sealed class RetentionHostedService(IServiceProvider services) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = services.GetRequiredService<IOptions<PrismAgentsOptions>>().Value.Retention;
        if (options?.Interval is not { } interval)
        {
            return;
        }

        var time = services.GetRequiredService<TimeProvider>();
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger<RetentionHostedService>() ?? (ILogger)NullLogger.Instance;
        var retention = RetentionService.Create(services);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(interval, time, stoppingToken);
                await retention.RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "A pass of the retention service failed; the next one tries again.");
            }
        }
    }
}
