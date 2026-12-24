namespace PrismRag.LoadTests.Scale;

/// <summary>
/// The rule the Scale profile's autoscaler applies to the ingestion workers (KEDA's <c>postgresql</c> trigger over the
/// queue's rows, in <c>deploy/kubernetes/base/worker-ingestion.yaml</c>, under the horizontal pod autoscaler): as many
/// workers as the queue's jobs divided by the target per worker, rounded up, within the fewest and the most; up at once,
/// down only to the most the queue asked for over the stabilisation window, so that a dip does not take workers away.
/// </summary>
/// <param name="Minimum">The fewest workers.</param>
/// <param name="Maximum">The most workers.</param>
/// <param name="TargetPerWorker">The queue's jobs each worker is meant to have (<c>targetQueryValue</c>).</param>
/// <param name="Stabilisation">How long the queue must ask for fewer before workers are removed.</param>
public sealed record AutoscalePolicy(int Minimum, int Maximum, int TargetPerWorker, TimeSpan Stabilisation)
{
    /// <summary>The workers the queue's length asks for, within the bounds.</summary>
    public int Desired(long queueLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(queueLength);
        return (int)Math.Clamp((queueLength + TargetPerWorker - 1) / TargetPerWorker, Minimum, Maximum);
    }
}

/// <summary>
/// Applies an <see cref="AutoscalePolicy"/> over time: given the workers running and the queue's length now, how many to
/// run next. It keeps what the queue asked for over the stabilisation window and nothing older.
/// </summary>
public sealed class QueueAutoscaler(AutoscalePolicy policy, TimeProvider timeProvider)
{
    private readonly Queue<(long At, int Desired)> _recent = new();

    /// <summary>The policy.</summary>
    public AutoscalePolicy Policy { get; } = policy ?? throw new ArgumentNullException(nameof(policy));

    /// <summary>The workers to run next.</summary>
    public int Next(int current, long queueLength)
    {
        var now = timeProvider.GetTimestamp();
        var desired = Policy.Desired(queueLength);
        _recent.Enqueue((now, desired));
        while (_recent.Count > 0 && timeProvider.GetElapsedTime(_recent.Peek().At, now) > Policy.Stabilisation)
        {
            _recent.Dequeue();
        }

        // Up at once; down to the most asked for within the window.
        return desired >= current ? desired : Math.Max(desired, Math.Min(current, _recent.Max(item => item.Desired)));
    }
}
