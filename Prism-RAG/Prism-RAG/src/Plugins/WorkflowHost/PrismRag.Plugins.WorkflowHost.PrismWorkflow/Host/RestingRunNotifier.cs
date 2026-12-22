using Microsoft.Extensions.Logging;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Host;

/// <summary>
/// Calls <see cref="PrismRag.Abstractions.Agents.IHostRunObserver"/> when an instance comes to rest — suspends,
/// completes, fails, is cancelled or expires — from the replica that made the transition. Prism Workflow writes the instance's
/// status first and the event that says so after it; the observer is told between the two, so that by the time an
/// observer of the run's events reads the resting event, the platform's projection of the run is written. An observer
/// that reads the run's events while it is being told reads up to the resting event and no further.
/// </summary>
internal sealed partial class RestingRunNotifier(INotificationSink inner, Func<PrismWorkflowRuntime> runtime, ILogger<RestingRunNotifier> logger) : INotificationSink
{
    private static readonly AsyncLocal<bool> _reporting = new();

    /// <summary>True while the observer is being told of a rest, in the flow that tells it.</summary>
    public static bool Reporting => _reporting.Value;

    public async ValueTask PublishAsync(EventEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (PrismWorkflowEventMapper.RestingTypes.Contains(envelope.EventType) && runtime().Parts.Observer is { } observer)
        {
            await TellAsync(observer, envelope, cancellationToken).ConfigureAwait(false);
        }

        await inner.PublishAsync(envelope, cancellationToken).ConfigureAwait(false);
    }

    private async Task TellAsync(PrismRag.Abstractions.Agents.IHostRunObserver observer, EventEnvelope envelope, CancellationToken cancellationToken)
    {
        var host = runtime();
        try
        {
            var instance = await host.Instances.GetAsync(envelope.InstanceId, cancellationToken).ConfigureAwait(false);
            if (instance is null || host.RunOf(instance) is not { } run || !IsResting(instance.Status))
            {
                return;
            }

            var state = await host.StateOfAsync(instance, run.Run, run.Workspace, envelope.Sequence, cancellationToken).ConfigureAwait(false);
            _reporting.Value = true;
            try
            {
                await observer.OnRestingAsync(state, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _reporting.Value = false;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The rest is written either way; an observer that failed is told again by the next rest, or reads the run.
            LogFailed(logger, exception, envelope.InstanceId);
        }
    }

    private static bool IsResting(InstanceStatus status) => status is InstanceStatus.AwaitingInput or InstanceStatus.AwaitingApproval
        or InstanceStatus.Completed or InstanceStatus.Failed or InstanceStatus.DeadStopped or InstanceStatus.Cancelled;

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The observer of runs failed when it was told that instance {InstanceId} came to rest")]
    private static partial void LogFailed(ILogger logger, Exception exception, string instanceId);
}
