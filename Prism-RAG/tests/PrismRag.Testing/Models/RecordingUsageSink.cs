using PrismRag.Abstractions.Operations;

namespace PrismRag.Testing.Models;

/// <summary>A usage sink that keeps every record it is given, and can be told to refuse the next batches.</summary>
public sealed class RecordingUsageSink : IUsageSink
{
    private readonly Lock _gate = new();
    private readonly List<IReadOnlyList<UsageRecord>> _batches = [];
    private int _failures;

    /// <summary>The batches written, in order.</summary>
    public IReadOnlyList<IReadOnlyList<UsageRecord>> Batches
    {
        get
        {
            lock (_gate)
            {
                return [.. _batches];
            }
        }
    }

    /// <summary>Every record written, in order.</summary>
    public IReadOnlyList<UsageRecord> Records => [.. Batches.SelectMany(batch => batch)];

    /// <summary>How many times a write was attempted, refused ones included.</summary>
    public int Attempts { get; private set; }

    /// <summary>Makes the next writes fail.</summary>
    public void FailNext(int count)
    {
        lock (_gate)
        {
            _failures = count;
        }
    }

    /// <inheritdoc />
    public Task WriteAsync(IReadOnlyList<UsageRecord> batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        lock (_gate)
        {
            Attempts++;
            if (_failures > 0)
            {
                _failures--;
                throw new InvalidOperationException("The usage store is down.");
            }

            _batches.Add([.. batch]);
        }

        return Task.CompletedTask;
    }
}
