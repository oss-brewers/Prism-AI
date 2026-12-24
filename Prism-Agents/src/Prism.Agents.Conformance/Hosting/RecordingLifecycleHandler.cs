using System.Collections.Concurrent;
using Prism.Agents.Hosting;

namespace Prism.Agents.Conformance.Hosting;

/// <summary>A lifecycle handler that records what it is told, for <c>TCK-RUNHOST</c>'s lifecycle group (design 08, section 8): a fixture
/// registers it with its host and returns it from <see cref="IRunHostUnderTest.Lifecycle"/>. It can be made to fail a number of times first, to
/// show that a handler that throws is retried and does not stop the run.</summary>
public sealed class RecordingLifecycleHandler : IRunLifecycleHandler
{
    private readonly ConcurrentQueue<RunLifecycleEvent> _received = new();
    private int _failures;

    /// <summary>Every delivery, in the order it came, repeats included.</summary>
    public IReadOnlyList<RunLifecycleEvent> Received => [.. _received];

    /// <summary>Makes the next deliveries fail.</summary>
    /// <param name="count">How many fail before the handler takes one again.</param>
    public void FailNext(int count) => Interlocked.Exchange(ref _failures, count);

    /// <inheritdoc />
    public ValueTask HandleAsync(RunLifecycleEvent lifecycleEvent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(lifecycleEvent);
        if (Interlocked.Decrement(ref _failures) >= 0)
        {
            throw new InvalidOperationException("The handler fails, as the case asked.");
        }

        _received.Enqueue(lifecycleEvent);
        return ValueTask.CompletedTask;
    }
}
