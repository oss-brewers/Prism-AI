using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using PrismRag.Abstractions.Messaging;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Messaging;

/// <summary>
/// The job queue of a broker plugin (design document 02, section 8): the jobs' rows stay in PostgreSQL, where the
/// <c>queue.postgres</c> plugin enqueues, leases, renews, completes and sets them aside, so status, attempts and dead
/// letters behave exactly as they do without a broker. The broker carries each job's id, queue and fair-share key to
/// the workers listening on the queue, which wakes them at once; a worker that hears nothing looks anyway after the
/// poll interval, so a broker outage delays work and never loses it, because the rows are still there.
/// </summary>
internal abstract class SignalledJobQueue(IJobQueue rows, TimeSpan pollInterval) : IJobQueue, IDeadLetterQueue
{
    /// <summary>The longest a signal may take. A broker that does not answer must not hold up a job whose row is written.</summary>
    internal static readonly TimeSpan SignalTimeout = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public QueueCapabilities Capabilities => rows.Capabilities | QueueCapabilities.PushSignals;

    /// <inheritdoc />
    public async Task EnqueueAsync(JobEnvelope job, EnqueueOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        await rows.EnqueueAsync(job, options, cancellationToken).ConfigureAwait(false);
        if (options?.Delay is not { } delay || delay <= TimeSpan.Zero)
        {
            await TrySignalAsync(new JobSignal(job.JobId, job.Queue, job.FairShareKey), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<LeasedJob>> LeaseAsync(LeaseRequest request, CancellationToken cancellationToken) => rows.LeaseAsync(request, cancellationToken);

    /// <inheritdoc />
    public Task RenewAsync(LeaseToken token, TimeSpan extension, CancellationToken cancellationToken) => rows.RenewAsync(token, extension, cancellationToken);

    /// <inheritdoc />
    public Task CompleteAsync(LeaseToken token, CancellationToken cancellationToken) => rows.CompleteAsync(token, cancellationToken);

    /// <inheritdoc />
    public Task AbandonAsync(LeaseToken token, TimeSpan? delay, string? reason, CancellationToken cancellationToken) => rows.AbandonAsync(token, delay, reason, cancellationToken);

    /// <inheritdoc />
    public Task DeadLetterAsync(LeaseToken token, string reason, CancellationToken cancellationToken) => rows.DeadLetterAsync(token, reason, cancellationToken);

    /// <inheritdoc />
    public Task ReleaseAsync(LeaseToken token, CancellationToken cancellationToken) => rows.ReleaseAsync(token, cancellationToken);

    /// <inheritdoc />
    public Task<QueueStats> GetStatsAsync(string queue, CancellationToken cancellationToken) => rows.GetStatsAsync(queue, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<DeadLetter>> ListDeadLettersAsync(string? queue, string? after, int limit, CancellationToken cancellationToken) =>
        rows is IDeadLetterQueue letters ? letters.ListDeadLettersAsync(queue, after, limit, cancellationToken) : Task.FromResult<IReadOnlyList<DeadLetter>>([]);

    /// <summary>Re-drives a dead letter in the rows, and wakes the workers of its queue as an enqueue does.</summary>
    public async Task<JobEnvelope?> RedriveAsync(string id, CancellationToken cancellationToken)
    {
        if (rows is not IDeadLetterQueue letters || await letters.RedriveAsync(id, cancellationToken).ConfigureAwait(false) is not { } job)
        {
            return null;
        }

        await TrySignalAsync(new JobSignal(job.JobId, job.Queue, job.FairShareKey), cancellationToken).ConfigureAwait(false);
        return job;
    }

    /// <inheritdoc />
    public Task<bool> DiscardAsync(string id, CancellationToken cancellationToken) =>
        rows is IDeadLetterQueue letters ? letters.DiscardAsync(id, cancellationToken) : Task.FromResult(false);

    /// <inheritdoc />
    public async IAsyncEnumerable<QueueSignal> WaitForWorkAsync(string queue, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queue);

        // Work that arrived before the worker started listening must not be missed.
        yield return new QueueSignal(queue);

        var heard = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var listening = ListenAsync(queue, () => heard.Writer.TryWrite(true), stop.Token);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await WaitAsync(heard.Reader, cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested)
                {
                    yield break;
                }

                yield return new QueueSignal(queue);
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            try
            {
                await listening.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException || IsBrokerFailure(exception))
            {
                // The listener ended with the wait, perhaps while it was reaching the broker.
            }
        }
    }

    /// <summary>Tells the workers listening on the queue that the job is there. A failure is the broker's alone: the row is written.</summary>
    protected abstract Task SignalAsync(JobSignal signal, CancellationToken cancellationToken);

    /// <summary>
    /// Calls back for every signal of the queue until the token is cancelled, reconnecting after a failure; and once each
    /// time it starts to listen, since a job signalled before then reached no one.
    /// </summary>
    protected abstract Task ListenAsync(string queue, Action heard, CancellationToken cancellationToken);

    /// <summary>Called when a signal could not be sent; the job waits for the next poll.</summary>
    protected abstract void SignalFailed(JobSignal signal, Exception exception);

    /// <summary>True for an exception that means the broker could not be reached or refused the signal.</summary>
    protected abstract bool IsBrokerFailure(Exception exception);

    private async Task TrySignalAsync(JobSignal signal, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(SignalTimeout);
        try
        {
            await SignalAsync(signal, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            SignalFailed(signal, exception);
        }
        catch (Exception exception) when (IsBrokerFailure(exception))
        {
            SignalFailed(signal, exception);
        }
    }

    // Waits for a signal or the poll interval, whichever comes first.
    private async Task WaitAsync(ChannelReader<bool> heard, CancellationToken cancellationToken)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(pollInterval);
        try
        {
            await heard.ReadAsync(wait.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The interval passed without a signal: the worker looks anyway.
        }
    }
}

/// <summary>What a broker carries for a job: its id and what routes it, never its payload.</summary>
/// <param name="JobId">The id of the job's row.</param>
/// <param name="Queue">The queue.</param>
/// <param name="FairShareKey">The fair-share key, normally the workspace.</param>
internal sealed record JobSignal(string JobId, string Queue, string? FairShareKey)
{
    /// <summary>The signal as JSON.</summary>
    public byte[] Encode()
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("jobId", JobId);
            writer.WriteString("queue", Queue);
            if (FairShareKey is not null)
            {
                writer.WriteString("fairKey", FairShareKey);
            }

            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }
}

/// <summary>An integration event as the brokers carry it: JSON, every field by name.</summary>
internal static class BrokerEvents
{
    public static byte[] Encode(IntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("id", integrationEvent.Id);
            writer.WriteString("type", integrationEvent.Type);
            writer.WriteString("occurredAt", integrationEvent.OccurredAt);
            writer.WriteString("payload", integrationEvent.Payload);
            if (integrationEvent.Workspace is { } workspace)
            {
                writer.WriteString("workspace", workspace.ToString());
            }

            if (integrationEvent.TraceParent is { } trace)
            {
                writer.WriteString("traceParent", trace);
            }

            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    /// <exception cref="JsonException">The bytes are not an event.</exception>
    public static IntegrationEvent Decode(ReadOnlySpan<byte> bytes)
    {
        var reader = new Utf8JsonReader(bytes);
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        string Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new JsonException($"The event has no '{name}'.");
        return new IntegrationEvent
        {
            Id = Text("id"),
            Type = Text("type"),
            OccurredAt = root.GetProperty("occurredAt").GetDateTimeOffset(),
            Payload = Text("payload"),
            Workspace = root.TryGetProperty("workspace", out var workspace) && WorkspaceId.TryParse(workspace.GetString(), out var parsed) ? parsed : null,
            TraceParent = root.TryGetProperty("traceParent", out var trace) ? trace.GetString() : null,
        };
    }
}

/// <summary>Names and timings the broker plugins share.</summary>
internal static class BrokerNames
{
    /// <summary>
    /// A name the broker accepts for a subscription or a queue: the name itself when it is made of ASCII letters,
    /// digits, '-' and '_' and is short enough, and otherwise a readable part of it and a hash of the whole, so that
    /// two names never meet.
    /// </summary>
    public static string Safe(string name, int maximumLength = 120)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var plain = name.Length <= maximumLength && name.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
        if (plain)
        {
            return name;
        }

        var readable = new string([.. name.Select(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' ? character : '_').Take(maximumLength - 33)]);
        return readable + "_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..32];
    }

    /// <summary>The wait before an event's next delivery after a failed one: it doubles from the first delay up to the longest.</summary>
    public static TimeSpan Backoff(int failedDeliveries, TimeSpan first, TimeSpan longest)
    {
        var exponent = Math.Clamp(failedDeliveries - 1, 0, 20);
        var delay = TimeSpan.FromTicks(first.Ticks * (1L << exponent));
        return delay > longest ? longest : delay;
    }
}
