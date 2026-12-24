using System.Collections.Concurrent;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Tests.Contexts;

/// <summary>A context provider that supplies fixed context and records what it was asked and told: the messages it saw, each call, and each
/// notice of what was said.</summary>
internal sealed class NoteProvider(string text, string? instructions = null, AITool? tool = null, string? stateKey = null) : AIContextProvider
{
    private int _provided;
    private int _stored;

    /// <inheritdoc />
    public override IReadOnlyList<string> StateKeys => [stateKey ?? nameof(NoteProvider)];

    /// <summary>The calls for context so far.</summary>
    public int Provided => Volatile.Read(ref _provided);

    /// <summary>The notices of what was said so far.</summary>
    public int Stored => Volatile.Read(ref _stored);

    /// <summary>The messages each call saw, after the provider's input filter.</summary>
    public ConcurrentQueue<IReadOnlyList<ChatMessage>> Seen { get; } = new();

    /// <summary>What each notice carried: the request and the response.</summary>
    public ConcurrentQueue<(IReadOnlyList<ChatMessage> Request, IReadOnlyList<ChatMessage> Response)> Told { get; } = new();

    /// <summary>A failure to throw instead of answering.</summary>
    public Exception? Failure { get; set; }

    /// <summary>Signalled when a call for context begins.</summary>
    public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Whether a call waits until it is cancelled.</summary>
    public bool Hangs { get; set; }

    protected override async ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _provided);
        Seen.Enqueue([.. context.AIContext.Messages ?? []]);
        Asked.TrySetResult();
        if (Hangs)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        if (Failure is { } failure)
        {
            throw failure;
        }

        return new AIContext
        {
            Instructions = instructions,
            Messages = [new ChatMessage(ChatRole.System, text)],
            Tools = tool is null ? null : [tool],
        };
    }

    protected override ValueTask StoreAIContextAsync(InvokedContext context, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _stored);
        Told.Enqueue(([.. context.RequestMessages], [.. context.ResponseMessages ?? []]));
        return ValueTask.CompletedTask;
    }
}

/// <summary>A context provider that keeps a count in the session's state, and supplies it.</summary>
internal sealed class CountingProvider : AIContextProvider
{
    private readonly ProviderSessionState<CountState> _state = new(_ => new CountState(), nameof(CountingProvider));

    public override IReadOnlyList<string> StateKeys => [nameof(CountingProvider)];

    protected override ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        var state = _state.GetOrInitializeState(context.Session!);
        state.Count++;
        _state.SaveState(context.Session!, state);
        return ValueTask.FromResult(new AIContext { Messages = [new ChatMessage(ChatRole.User, $"asked {state.Count} times")] });
    }

    public sealed class CountState
    {
        public int Count { get; set; }
    }
}
