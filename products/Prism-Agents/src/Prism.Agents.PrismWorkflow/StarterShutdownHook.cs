using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Prism.Workflows.Dispatch;

namespace Prism.Agents.PrismWorkflow;

/// <summary>The drain of a process with the role <see cref="RunHostRole.Starter"/> (design 08, section 3.8; finding N21): such a process runs no
/// dispatcher, and so no drain of Prism AI Workflow's, yet an interactive start claims its run directly. On stop it claims nothing more, asks
/// every run it holds to yield at its next step boundary, and waits for them within the drain's grace; a run that yields is claimable from the
/// checkpoint it has just committed, on another process.</summary>
internal sealed class StarterShutdownHook(DispatcherService dispatcher, IOptions<PrismWorkflowRunHostOptions> options, TimeProvider time) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        dispatcher.StopClaiming();
        dispatcher.RequestYieldAll();
        using var grace = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        grace.CancelAfter(options.Value.DrainGrace);
        try
        {
            while (dispatcher.RunningCount > 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), time, grace.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // The grace has passed: what still runs is stopped with the process, and resumes from its last checkpoint elsewhere.
        }
    }
}
