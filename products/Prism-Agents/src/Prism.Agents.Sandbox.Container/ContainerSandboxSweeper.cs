using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Prism.Agents.Sandbox.Container;

/// <summary>Sweeps the containers and volumes of the container provider whose expiry has passed (design 10, sections 3 and 7): when the host
/// starts, which removes what a process that died left behind, and every <see cref="ContainerSandboxOptions.SweepInterval"/> after. A sweep that
/// fails, because the engine cannot be reached, is logged and tried again at the next interval; it never stops the host.</summary>
internal sealed partial class ContainerSandboxSweeper(ContainerSandboxProvider provider, ILogger<ContainerSandboxSweeper>? logger = null) : BackgroundService
{
    private readonly ILogger _logger = logger ?? NullLogger<ContainerSandboxSweeper>.Instance;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(provider.Options.SweepInterval, provider.Time);
        do
        {
            try
            {
                var removed = await provider.SweepAsync(stoppingToken).ConfigureAwait(false);
                if (removed > 0)
                {
                    Swept(removed);
                }
            }
            catch (PortException failure)
            {
                SweepFailed(failure.Message);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "The container sandbox removed {Count} expired containers.")]
    private partial void Swept(int count);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The container sandbox could not sweep its expired containers: {Reason}")]
    private partial void SweepFailed(string reason);
}
