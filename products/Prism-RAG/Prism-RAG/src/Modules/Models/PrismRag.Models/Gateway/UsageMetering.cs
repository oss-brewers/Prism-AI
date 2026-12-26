using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Operations;

namespace PrismRag.Models.Gateway;

/// <summary>
/// The usage records on their way to the sink: a bounded queue that never makes a caller wait. When the sink cannot
/// keep up, the oldest records are dropped and counted (<c>prismrag.models.usage.dropped</c>).
/// </summary>
internal sealed class UsageChannel : IDisposable
{
    /// <summary>The meter of the gateway.</summary>
    public const string MeterName = "Prism.Rag.Models";

    private readonly Channel<UsageRecord> _channel;
    private readonly Meter _meter = new(MeterName);
    private readonly Counter<long> _dropped;
    private long _droppedCount;

    public UsageChannel(IOptions<GatewayOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _dropped = _meter.CreateCounter<long>("prism.rag.models.usage.dropped", description: "Usage records dropped because the sink could not keep up.");
        _channel = Channel.CreateBounded<UsageRecord>(
            new BoundedChannelOptions(options.Value.UsageCapacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            _ =>
            {
                Interlocked.Increment(ref _droppedCount);
                _dropped.Add(1);
            });
    }

    /// <summary>How many records have been dropped.</summary>
    public long Dropped => Interlocked.Read(ref _droppedCount);

    public ChannelReader<UsageRecord> Reader => _channel.Reader;

    /// <summary>Queues a record; it never waits.</summary>
    public void Write(UsageRecord record) => _channel.Writer.TryWrite(record);

    public void Dispose() => _meter.Dispose();
}

/// <summary>
/// Writes the queued usage records to <see cref="IUsageSink"/> in batches: when a batch is full, or when its first
/// record has waited <see cref="GatewayOptions.UsageFlushInterval"/>. A batch the sink refuses is tried again, after a
/// delay that doubles, and dropped after the last try.
/// </summary>
internal sealed partial class UsageFlushService(UsageChannel channel, IUsageSink sink, IOptions<GatewayOptions> options, TimeProvider timeProvider, ILogger<UsageFlushService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (await FlushNextAsync(stoppingToken).ConfigureAwait(false))
        {
        }
    }

    /// <summary>Waits for a record, fills a batch and writes it. False when the channel is done or the service stops.</summary>
    public async Task<bool> FlushNextAsync(CancellationToken cancellationToken)
    {
        var reader = channel.Reader;
        try
        {
            if (!await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        var settings = options.Value;
        var batch = new List<UsageRecord>(settings.UsageBatchSize);
        using (var interval = new CancellationTokenSource(settings.UsageFlushInterval, timeProvider))
        using (var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, interval.Token))
        {
            while (batch.Count < settings.UsageBatchSize)
            {
                if (reader.TryRead(out var record))
                {
                    batch.Add(record);
                    continue;
                }

                try
                {
                    if (!await reader.WaitToReadAsync(waiting.Token).ConfigureAwait(false))
                    {
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    // The interval is over, or the service stops: what has been gathered is written.
                    break;
                }
            }
        }

        await WriteAsync(batch, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task WriteAsync(List<UsageRecord> batch, CancellationToken cancellationToken)
    {
        var retries = options.Value.UsageSinkRetries;
        var delay = TimeSpan.FromSeconds(1);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                // A stopping host still writes what it gathered.
                await sink.WriteAsync(batch, CancellationToken.None).ConfigureAwait(false);
                return;
            }
            catch (Exception exception) when (attempt < retries)
            {
                LogRetry(logger, batch.Count, attempt + 1, exception);
                try
                {
                    await Task.Delay(delay, timeProvider, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Stopping: one more try without waiting.
                }

                delay += delay;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                LogDropped(logger, batch.Count, exception);
                return;
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The usage sink refused a batch of {Count} records; try {Attempt} follows.")]
    private static partial void LogRetry(ILogger logger, int count, int attempt, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "The usage sink refused a batch of {Count} records after every try; the batch is dropped.")]
    private static partial void LogDropped(ILogger logger, int count, Exception exception);
}

/// <summary>What a metering decorator records for a call.</summary>
internal static class UsageRecords
{
    public static UsageRecord Of(ModelCallContext context, UsageKind kind, UsageDetails? usage, TimeSpan duration, UsageOutcome outcome, DateTimeOffset at) => new()
    {
        Workspace = context.Workspace,
        User = context.User,
        Kind = kind,
        Provider = context.Model.Provider,
        Instance = context.Model.Instance,
        Model = context.Model.Model,
        Source = context.Use.Feature,
        Resource = context.Use.ResourceId,
        InputTokens = usage?.InputTokenCount ?? 0,
        OutputTokens = usage?.OutputTokenCount ?? 0,
        CachedInputTokens = usage?.CachedInputTokenCount ?? 0,
        ReasoningTokens = usage?.ReasoningTokenCount ?? 0,
        Duration = duration,
        Outcome = outcome,
        OccurredAt = at,
    };

    public static UsageOutcome OutcomeOf(Exception exception, CancellationToken cancellationToken) =>
        exception is OperationCanceledException && cancellationToken.IsCancellationRequested ? UsageOutcome.Cancelled : UsageOutcome.Failed;
}

/// <summary>
/// The outermost decorator of a chat call: records one usage record per call, with the tokens the provider reports
/// (summed over the updates of a stream), how long it took and how it ended, tagged with the workspace, the user, the
/// feature and the resource. It never makes the call wait for the record. Disposing it leaves the pipeline beneath
/// open: what it wraps is a selector whose disposal does nothing, as the client cache owns the pipelines. A member of a
/// model group that another follows records a failure its group fails over on as <see cref="UsageOutcome.FailedOver"/>.
/// </summary>
internal sealed class UsageMeteringChatClient(IChatClient inner, ModelCallContext context, UsageChannel channel, TimeProvider timeProvider, bool failsOver = false) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var started = timeProvider.GetTimestamp();
        try
        {
            var response = await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
            Record(response.Usage, started, UsageOutcome.Succeeded);
            return response;
        }
        catch (Exception exception)
        {
            Record(null, started, Outcome(exception, begun: false, cancellationToken));
            throw;
        }
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var started = timeProvider.GetTimestamp();
        UsageDetails? usage = null;
        var outcome = UsageOutcome.Failed;
        var begun = false;
        var enumerator = base.GetStreamingResponseAsync(messages, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
        try
        {
            while (true)
            {
                ChatResponseUpdate update;
                try
                {
                    if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
                    {
                        outcome = UsageOutcome.Succeeded;
                        break;
                    }

                    update = enumerator.Current;
                }
                catch (Exception exception)
                {
                    outcome = Outcome(exception, begun, cancellationToken);
                    throw;
                }

                foreach (var content in update.Contents.OfType<UsageContent>())
                {
                    usage ??= new UsageDetails();
                    usage.Add(content.Details);
                }

                begun = true;
                yield return update;
            }
        }
        finally
        {
            await enumerator.DisposeAsync().ConfigureAwait(false);

            // A caller that stops reading early has cancelled the call.
            Record(usage, started, outcome == UsageOutcome.Failed && cancellationToken.IsCancellationRequested ? UsageOutcome.Cancelled : outcome);
        }
    }

    private void Record(UsageDetails? usage, long started, UsageOutcome outcome) =>
        channel.Write(UsageRecords.Of(context, UsageKind.Chat, outcome == UsageOutcome.Succeeded ? usage : null, timeProvider.GetElapsedTime(started), outcome, timeProvider.GetUtcNow()));

    private UsageOutcome Outcome(Exception exception, bool begun, CancellationToken cancellationToken) =>
        failsOver && !begun && ModelGroupFailoverChatClient.FailsOver(exception, cancellationToken) ? UsageOutcome.FailedOver : UsageRecords.OutcomeOf(exception, cancellationToken);
}

/// <summary>The outermost decorator of an embedding call: one usage record per call, as for chat.</summary>
internal sealed class UsageMeteringEmbeddingGenerator(IEmbeddingGenerator<string, Embedding<float>> inner, ModelCallContext context, UsageChannel channel, TimeProvider timeProvider)
    : DelegatingEmbeddingGenerator<string, Embedding<float>>(inner)
{
    public override async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var started = timeProvider.GetTimestamp();
        try
        {
            var embeddings = await base.GenerateAsync(values, options, cancellationToken).ConfigureAwait(false);
            channel.Write(UsageRecords.Of(context, UsageKind.Embedding, embeddings.Usage, timeProvider.GetElapsedTime(started), UsageOutcome.Succeeded, timeProvider.GetUtcNow()));
            return embeddings;
        }
        catch (Exception exception)
        {
            channel.Write(UsageRecords.Of(context, UsageKind.Embedding, null, timeProvider.GetElapsedTime(started), UsageRecords.OutcomeOf(exception, cancellationToken), timeProvider.GetUtcNow()));
            throw;
        }
    }
}
