using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace PrismRag.Testing.Models;

/// <summary>One request a scripted chat client received.</summary>
/// <param name="Messages">The messages, as they were when the request arrived.</param>
/// <param name="Options">The options of the request.</param>
/// <param name="Streaming">True when the caller asked for a streamed response.</param>
public sealed record ScriptedChatRequest(IReadOnlyList<ChatMessage> Messages, ChatOptions? Options, bool Streaming)
{
    /// <summary>The text of the last user message, or an empty string.</summary>
    public string LastUserText => Messages.LastOrDefault(message => message.Role == ChatRole.User)?.Text ?? string.Empty;
}

/// <summary>
/// A chat client that answers from a script and records what it was asked. A test queues turns (text,
/// streamed chunks, tool calls, errors, delays), runs the code under test, and then checks the requests.
/// A request for which the script has no turn left fails, so a test never passes on an answer it did not script.
/// </summary>
public sealed class ScriptedChatClient(TimeProvider? timeProvider = null) : IChatClient
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly Queue<Turn> _turns = new();
    private readonly List<ScriptedChatRequest> _requests = [];
    private readonly Lock _gate = new();
    private TimeSpan _pendingDelay;
    private int _callIds;
    private int _responseIds;

    /// <summary>The requests the client received, in order.</summary>
    public IReadOnlyList<ScriptedChatRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>The number of scripted turns that have not been used yet.</summary>
    public int RemainingTurns
    {
        get
        {
            lock (_gate)
            {
                return _turns.Count;
            }
        }
    }

    /// <summary>The model id reported in responses.</summary>
    public string ModelId { get; init; } = "scripted";

    /// <summary>
    /// When true, a request the script has no turn for is answered by echoing its last user message, streamed in two
    /// chunks, instead of failing; for tests that drive the client from outside the process, such as the playground's.
    /// </summary>
    public bool EchoWhenUnscripted { get; init; }

    /// <summary>When set, a request the script has no turn for throws this, as a provider that is down does.</summary>
    public Func<Exception>? FailWhenUnscripted { get; init; }

    /// <summary>Scripts a text answer.</summary>
    public ScriptedChatClient Reply(string text) => Reply(new ChatMessage(ChatRole.Assistant, text));

    /// <summary>Scripts an answer with any content.</summary>
    public ScriptedChatClient Reply(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return Enqueue(new Turn { Message = message });
    }

    /// <summary>Scripts an answer that is streamed in the given chunks. A caller that does not stream gets them joined.</summary>
    public ScriptedChatClient ReplyStreaming(params string[] chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        return Enqueue(new Turn { Message = new ChatMessage(ChatRole.Assistant, string.Concat(chunks)), Chunks = [.. chunks] });
    }

    /// <summary>Scripts a tool call. The next request then carries the result, and the next turn answers it.</summary>
    public ScriptedChatClient CallTool(string name, IDictionary<string, object?>? arguments = null, string? callId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var call = new FunctionCallContent(callId ?? $"call_{Interlocked.Increment(ref _callIds)}", name, arguments);
        return Enqueue(new Turn { Message = new ChatMessage(ChatRole.Assistant, [call]), FinishReason = ChatFinishReason.ToolCalls });
    }

    /// <summary>Scripts a failure: the next request throws the exception.</summary>
    public ScriptedChatClient Throw(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return Enqueue(new Turn { Error = exception });
    }

    /// <summary>Makes the turn scripted next wait before it answers. With a fake time provider the wait is under the test's control.</summary>
    public ScriptedChatClient Delay(TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        lock (_gate)
        {
            _pendingDelay += delay;
        }

        return this;
    }

    /// <summary>Fails unless every scripted turn was used.</summary>
    public void VerifyExhausted()
    {
        var remaining = RemainingTurns;
        if (remaining > 0)
        {
            throw new ScriptedModelException($"The script still holds {remaining} turn(s) that no request asked for. The client received {Requests.Count} request(s).");
        }
    }

    /// <summary>Fails unless the client received exactly the given number of requests.</summary>
    public void VerifyRequestCount(int expected)
    {
        var actual = Requests.Count;
        if (actual != expected)
        {
            throw new ScriptedModelException($"The client received {actual} request(s), not {expected}.");
        }
    }

    /// <summary>Fails unless some request holds a message with the given text in it.</summary>
    public void VerifyReceived(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        if (!Requests.Any(request => request.Messages.Any(message => message.Text.Contains(text, StringComparison.Ordinal))))
        {
            throw new ScriptedModelException($"No request held a message with the text '{text}'. The client received {Requests.Count} request(s).");
        }
    }

    /// <inheritdoc />
    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var turn = await NextAsync(messages, options, streaming: false, cancellationToken).ConfigureAwait(false);
        return ToResponse(turn);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var turn = await NextAsync(messages, options, streaming: true, cancellationToken).ConfigureAwait(false);

        if (turn.Chunks is null)
        {
            foreach (var update in ToResponse(turn).ToChatResponseUpdates())
            {
                yield return update;
            }

            yield break;
        }

        var responseId = NextResponseId();
        foreach (var chunk in turn.Chunks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new ChatResponseUpdate(ChatRole.Assistant, chunk) { ResponseId = responseId, ModelId = ModelId };
        }

        yield return new ChatResponseUpdate
        {
            ResponseId = responseId,
            ModelId = ModelId,
            FinishReason = ChatFinishReason.Stop,
            Contents = [new UsageContent(UsageOf(turn))],
        };
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }

    // Counted, not random, so that a recorded transcript of a test run is the same every time.
    private string NextResponseId() => $"resp_{Interlocked.Increment(ref _responseIds)}";

    private ScriptedChatClient Enqueue(Turn turn)
    {
        lock (_gate)
        {
            turn.Delay = _pendingDelay;
            _pendingDelay = TimeSpan.Zero;
            _turns.Enqueue(turn);
        }

        return this;
    }

    private async Task<Turn> NextAsync(IEnumerable<ChatMessage> messages, ChatOptions? options, bool streaming, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        cancellationToken.ThrowIfCancellationRequested();

        Turn? turn;
        var request = new ScriptedChatRequest([.. messages], options, streaming);
        lock (_gate)
        {
            _requests.Add(request);
            _turns.TryDequeue(out turn);
        }

        if (turn is null && FailWhenUnscripted is { } fail)
        {
            throw fail();
        }

        if (turn is null && EchoWhenUnscripted)
        {
            turn = new Turn { Message = new ChatMessage(ChatRole.Assistant, $"You said: {request.LastUserText}"), Chunks = ["You said: ", request.LastUserText] };
        }

        if (turn is null)
        {
            throw new ScriptedModelException(
                $"The script has no turn left for request {Requests.Count}. Its last user message was: '{request.LastUserText}'.");
        }

        if (turn.Delay > TimeSpan.Zero)
        {
            await Task.Delay(turn.Delay, _timeProvider, cancellationToken).ConfigureAwait(false);
        }

        return turn.Error is null ? turn : throw turn.Error;
    }

    private ChatResponse ToResponse(Turn turn) => new(turn.Message!)
    {
        ResponseId = NextResponseId(),
        ModelId = ModelId,
        FinishReason = turn.FinishReason,
        Usage = UsageOf(turn),
    };

    // A fixed rule, so that code that meters usage has stable numbers to assert on: one token for every four characters.
    private UsageDetails UsageOf(Turn turn)
    {
        long input;
        lock (_gate)
        {
            input = _requests[^1].Messages.Sum(message => (long)message.Text.Length) / 4;
        }

        var output = Math.Max(1, (turn.Message?.Text.Length ?? 0) / 4);
        return new UsageDetails { InputTokenCount = input, OutputTokenCount = output, TotalTokenCount = input + output };
    }

    private sealed class Turn
    {
        public ChatMessage? Message { get; init; }

        public IReadOnlyList<string>? Chunks { get; init; }

        public Exception? Error { get; init; }

        public ChatFinishReason FinishReason { get; init; } = ChatFinishReason.Stop;

        public TimeSpan Delay { get; set; }
    }
}

/// <summary>Thrown by a scripted double when the code under test asks for something the script does not hold, or when a verification fails.</summary>
public sealed class ScriptedModelException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ScriptedModelException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public ScriptedModelException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public ScriptedModelException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
