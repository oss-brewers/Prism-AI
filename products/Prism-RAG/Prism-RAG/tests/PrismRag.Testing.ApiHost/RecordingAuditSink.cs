using System.Collections.Concurrent;
using PrismRag.Abstractions.Hosting;

namespace PrismRag.Testing.ApiHost;

/// <summary>
/// An audit sink that keeps what the outbox delivers to it, for the tests that check what is audited (C3.5): a host's
/// records reach it a moment after the change, so a test waits for them with <see cref="WaitForAsync"/>.
/// </summary>
public sealed class RecordingAuditSink : IKnowledgeAuditSink
{
    private readonly ConcurrentQueue<KnowledgeAuditRecord> _records = new();

    /// <summary>The records delivered so far, in the order they came.</summary>
    public IReadOnlyList<KnowledgeAuditRecord> Records => [.. _records];

    /// <summary>Whether to refuse every record, as a sink that is down does.</summary>
    public bool Failing { get; set; }

    /// <inheritdoc />
    public ValueTask WriteAsync(KnowledgeAuditRecord record, CancellationToken cancellationToken)
    {
        if (Failing)
        {
            throw new InvalidOperationException("The audit sink is down.");
        }

        _records.Enqueue(record);
        return ValueTask.CompletedTask;
    }

    /// <summary>Waits until a record that matches has been delivered, and answers it.</summary>
    public async Task<KnowledgeAuditRecord> WaitForAsync(Func<KnowledgeAuditRecord, bool> match, TimeSpan? within = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(match);
        var deadline = TimeProvider.System.GetUtcNow() + (within ?? TimeSpan.FromSeconds(30));
        while (true)
        {
            if (_records.FirstOrDefault(match) is { } found)
            {
                return found;
            }

            if (TimeProvider.System.GetUtcNow() > deadline)
            {
                throw new TimeoutException($"No audit record matched within the time; delivered: {string.Join(", ", _records.Select(record => record.Action))}.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken).ConfigureAwait(false);
        }
    }
}
