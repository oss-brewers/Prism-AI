using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using PrismRag.Conversations.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Completions;

/// <summary>The options of the completions, under <c>Prism:Rag:Conversations:Completions</c>.</summary>
internal sealed class CompletionOptions
{
    public const string Section = "Prism:Rag:Conversations:Completions";

    /// <summary>How long a stream may be quiet before a heartbeat is written.</summary>
    public TimeSpan Heartbeat { get; set; } = EventStreams.DefaultHeartbeat;

    /// <summary>How long an answer goes on with no client reading it before it is cancelled, so that a client may reconnect.</summary>
    public TimeSpan DisconnectGrace { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long the events of a finished answer are kept for a client that reconnects.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>The context window of a model that does not state one.</summary>
    public int DefaultContextWindow { get; set; } = 8192;

    /// <summary>The largest file attached to a conversation (FR-CHAT-013).</summary>
    public long MaximumAttachmentBytes { get; set; } = 20L * 1024 * 1024;
}

/// <summary>
/// One answer being given: its events in order, kept for clients that reconnect with <c>Last-Event-ID</c>, its
/// cancellation, and how it ended. When the last client reading it goes away it is cancelled after a grace period,
/// unless one comes back.
/// </summary>
internal sealed class CompletionRun : IDisposable
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly Lock _gate = new();
    private readonly List<ServerSentEvent> _events = [];
    private readonly CancellationTokenSource _cancellation = new();
    private readonly TaskCompletionSource<Result<CompletionStart>> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<Result<CompletionResponse>> _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _grace;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ITimer? _orphaned;
    private int _readers;

    public CompletionRun(ConversationId conversation, AssistantId assistant, UserId user, TimeProvider timeProvider, TimeSpan grace)
    {
        Conversation = conversation;
        Assistant = assistant;
        User = user;
        _timeProvider = timeProvider;
        _grace = grace;
    }

    public ConversationId Conversation { get; }

    public AssistantId Assistant { get; }

    public UserId User { get; }

    /// <summary>Cancelled when the answer is cancelled or abandoned.</summary>
    public CancellationToken Cancellation => _cancellation.Token;

    /// <summary>Whether the answer was started, or why it was refused before its first event.</summary>
    public Task<Result<CompletionStart>> Started => _started.Task;

    /// <summary>How the answer ended: the stored exchange, or the problem.</summary>
    public Task<Result<CompletionResponse>> Finished => _finished.Task;

    public bool IsFinished => _finished.Task.IsCompleted;

    public void Start(CompletionStart start) => _started.TrySetResult(start);

    /// <summary>Refuses the answer before it started; nothing was streamed.</summary>
    public void Refuse(Error error)
    {
        _started.TrySetResult(error);
        _finished.TrySetResult(error);
        Signal();
    }

    /// <summary>Adds an event and returns its id.</summary>
    public long Add(string name, CompletionEvent data)
    {
        lock (_gate)
        {
            var id = _events.Count + 1L;
            _events.Add(new ServerSentEvent(id.ToString(CultureInfo.InvariantCulture), name, JsonSerializer.Serialize(data, _json)));
            Signal();
            return id;
        }
    }

    /// <summary>The events so far, for the tests.</summary>
    public IReadOnlyList<ServerSentEvent> Events
    {
        get
        {
            lock (_gate)
            {
                return [.. _events];
            }
        }
    }

    public void Finish(Result<CompletionResponse> result)
    {
        _started.TrySetResult(Error.Unexpected(CompletionErrors.ModelFailed, "The answer ended before it started."));
        _finished.TrySetResult(result);
        Signal();
    }

    public void Cancel()
    {
        try
        {
            _cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It ended already.
        }
    }

    /// <summary>The events after the one given, then each as it comes, until the answer ends or the reader leaves.</summary>
    public async IAsyncEnumerable<ServerSentEvent> ReadAsync(long after, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Attach();
        try
        {
            var next = (int)Math.Max(after, 0);
            while (true)
            {
                Task changed;
                List<ServerSentEvent> fresh;
                bool done;
                lock (_gate)
                {
                    fresh = next < _events.Count ? _events.GetRange(next, _events.Count - next) : [];
                    next = _events.Count;
                    done = IsFinished;
                    changed = _changed.Task;
                }

                foreach (var item in fresh)
                {
                    yield return item;
                }

                if (done)
                {
                    yield break;
                }

                await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            Detach();
        }
    }

    public void Dispose()
    {
        _orphaned?.Dispose();
        _cancellation.Dispose();
    }

    private void Signal()
    {
        lock (_gate)
        {
            var changed = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            changed.TrySetResult();
        }
    }

    private void Attach()
    {
        lock (_gate)
        {
            _readers++;
            _orphaned?.Dispose();
            _orphaned = null;
        }
    }

    // The last reader left an answer that is still running: it is cancelled unless a reader comes back in time.
    private void Detach()
    {
        lock (_gate)
        {
            _readers--;
            if (_readers == 0 && !IsFinished)
            {
                _orphaned = _timeProvider.CreateTimer(_ => Abandon(), null, _grace, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void Abandon()
    {
        lock (_gate)
        {
            if (_readers > 0)
            {
                return;
            }
        }

        Cancel();
    }
}

/// <summary>What a started answer is: its conversation and the id its answer is stored under.</summary>
/// <param name="Conversation">The conversation.</param>
/// <param name="Message">The answer's id.</param>
internal sealed record CompletionStart(ConversationId Conversation, Guid Message);

/// <summary>The answers being given, one at most for each conversation, and kept a while after they end.</summary>
internal sealed class CompletionRuns(TimeProvider timeProvider, IOptions<CompletionOptions> options)
{
    private readonly ConcurrentDictionary<ConversationId, CompletionRun> _runs = new();

    /// <summary>Starts a run for a conversation, unless one is running for it already.</summary>
    public CompletionRun? TryBegin(ConversationId conversation, AssistantId assistant, UserId user)
    {
        var run = new CompletionRun(conversation, assistant, user, timeProvider, options.Value.DisconnectGrace);
        while (true)
        {
            if (_runs.TryAdd(conversation, run))
            {
                return run;
            }

            if (_runs.TryGetValue(conversation, out var existing))
            {
                if (!existing.IsFinished)
                {
                    run.Dispose();
                    return null;
                }

                // A finished run kept for reconnecting clients gives way to a new answer.
                _runs.TryRemove(new KeyValuePair<ConversationId, CompletionRun>(conversation, existing));
            }
        }
    }

    /// <summary>The run of a conversation of the user, running or kept.</summary>
    public CompletionRun? Find(ConversationId conversation, AssistantId assistant, UserId user) =>
        _runs.TryGetValue(conversation, out var run) && run.Assistant == assistant && run.User == user ? run : null;

    /// <summary>Whether an answer of the conversation is running.</summary>
    public bool IsRunning(ConversationId conversation) => _runs.TryGetValue(conversation, out var run) && !run.IsFinished;

    /// <summary>Whether an answer of the conversation is running and has given its first event.</summary>
    public bool IsStreaming(ConversationId conversation) => _runs.TryGetValue(conversation, out var run) && !run.IsFinished && run.Started.IsCompleted;

    /// <summary>Keeps a finished run for <see cref="CompletionOptions.Retention"/>, then forgets it.</summary>
    public void Retire(CompletionRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        ITimer? timer = null;
        timer = timeProvider.CreateTimer(
            _ =>
            {
                _runs.TryRemove(new KeyValuePair<ConversationId, CompletionRun>(run.Conversation, run));
                run.Dispose();
                timer?.Dispose();
            },
            null,
            options.Value.Retention,
            Timeout.InfiniteTimeSpan);
    }
}
