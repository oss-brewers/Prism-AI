namespace Prism.Agents.Hosting;

/// <summary>The host's code told when a run starts, waits, resumes and ends (design 08, section 3.6; STA-8). Registered by the host as many times
/// as it likes. Each lifecycle event reaches each handler at least once, in order for a run; a handler that throws is retried and does not stop
/// the run.</summary>
public interface IRunLifecycleHandler
{
    /// <summary>Handles a lifecycle event.</summary>
    /// <param name="lifecycleEvent">The event; a repeat carries the same <see cref="RunLifecycleEvent.DeliveryId"/>.</param>
    /// <param name="ct">Cancels the handling.</param>
    /// <returns>A task that completes when the event is handled.</returns>
    ValueTask HandleAsync(RunLifecycleEvent lifecycleEvent, CancellationToken ct);
}
