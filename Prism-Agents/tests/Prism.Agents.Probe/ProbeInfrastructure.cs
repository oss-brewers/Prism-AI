using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Probe;

/// <summary>One statement of the probe: what was observed, and the value the design relies on (null for a statement that only informs).</summary>
public sealed record ProbeStatement(string Behaviour, string Id, string Text, bool Observed, bool? Relied)
{
    /// <summary>The line of the summary.</summary>
    public string Line => $"[{(Observed ? "TRUE " : "FALSE")}] {Id}: {Text}";
}

/// <summary>Ordered, thread-safe record of what happened in a run.</summary>
public sealed class EventLog
{
    private readonly List<string> _events = [];
    private readonly Lock _gate = new();

    public void Add(string e)
    {
        lock (_gate)
        {
            _events.Add(e);
        }
    }

    public List<string> Snapshot()
    {
        lock (_gate)
        {
            return [.. _events];
        }
    }
}

/// <summary>One answer of the scripted model, whole or as explicit streamed updates.</summary>
public sealed class ProbeTurn
{
    public required ChatResponse Response { get; init; }

    public IReadOnlyList<ChatResponseUpdate>? Updates { get; init; }

    public IReadOnlyList<ChatResponseUpdate> GetUpdates()
    {
        if (Updates is not null)
        {
            return Updates;
        }

        var list = Response.Messages.SelectMany(m => m.Contents.Select(c => new ChatResponseUpdate(m.Role, [c]) { ResponseId = Response.ResponseId, MessageId = m.MessageId })).ToList();
        var last = new ChatResponseUpdate { Role = ChatRole.Assistant, ResponseId = Response.ResponseId, FinishReason = Response.FinishReason };
        if (Response.Usage is not null)
        {
            last.Contents.Add(new UsageContent(Response.Usage));
        }

        list.Add(last);
        return list;
    }

    public static ProbeTurn Calls(string id, params AIContent[] contents) => new()
    {
        Response = new ChatResponse(new ChatMessage(ChatRole.Assistant, [.. contents]) { MessageId = "msg-" + id })
        {
            ResponseId = id,
            FinishReason = ChatFinishReason.ToolCalls,
            Usage = new UsageDetails { InputTokenCount = 10, OutputTokenCount = 5, TotalTokenCount = 15 },
        },
    };

    public static ProbeTurn Text(string id, string text) => new()
    {
        Response = new ChatResponse(new ChatMessage(ChatRole.Assistant, text) { MessageId = "msg-" + id }) { ResponseId = id, FinishReason = ChatFinishReason.Stop },
    };

    public static FunctionCallContent Call(string id, string name, params (string Key, object? Value)[] args) => new(id, name, args.ToDictionary(a => a.Key, a => a.Value));
}

/// <summary>The options an inner call received.</summary>
public sealed record ProbeInnerCall(int Number, bool Streaming, IReadOnlyList<ChatMessage> Messages, ChatOptions? Options);

/// <summary>A chat client that answers from a script in order, and logs every call and every streamed update.</summary>
public sealed class ProbeChatClient(IReadOnlyList<ProbeTurn> turns, EventLog log) : IChatClient
{
    private readonly Lock _gate = new();

    public List<ProbeInnerCall> Calls { get; } = [];

    public int CallCount { get { lock (_gate) { return Calls.Count; } } }

    public TimeSpan StreamDelay { get; init; } = TimeSpan.FromMilliseconds(15);

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var (n, turn) = Next(messages, options, streaming: false);
        await Task.Yield();
        log.Add($"inner#{n} RETURNS");
        return turn.Response;
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var (n, turn) = Next(messages, options, streaming: true);
        var updates = turn.GetUpdates();
        for (var i = 0; i < updates.Count; i++)
        {
            await Task.Delay(StreamDelay, cancellationToken);
            log.Add($"inner#{n} YIELD {i}: {Describe(updates[i])}");
            yield return updates[i];
        }

        log.Add($"inner#{n} stream END");
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    public static string Describe(ChatResponseUpdate u) => string.Join(",", u.Contents.Select(c => c switch
    {
        TextContent t => $"text({t.Text})",
        FunctionCallContent f => $"call({f.CallId})",
        FunctionResultContent r => $"result({r.CallId})",
        _ => c.GetType().Name,
    }));

    private (int Number, ProbeTurn Turn) Next(IEnumerable<ChatMessage> messages, ChatOptions? options, bool streaming)
    {
        lock (_gate)
        {
            var n = Calls.Count + 1;
            Calls.Add(new ProbeInnerCall(n, streaming, [.. messages.Select(m => m.Clone())], options?.Clone()));
            log.Add($"inner#{n} CALLED");
            return (n, n <= turns.Count ? turns[n - 1] : ProbeTurn.Text($"exhausted-{n}", $"<<SCRIPT EXHAUSTED at inner call {n}>>"));
        }
    }
}

/// <summary>Tools made with AIFunctionFactory; each counts its executions.</summary>
public sealed class ProbeTools
{
    private int _a;
    private int _b;
    private int _c;

    public ProbeTools(EventLog log, TimeSpan delay)
    {
        ToolA = AIFunctionFactory.Create(async (int x) => { Interlocked.Increment(ref _a); log.Add("tool toolA START"); await Task.Delay(delay); return $"A({x})"; }, "toolA", "Tool A");
        ToolB = AIFunctionFactory.Create(async (string s) => { Interlocked.Increment(ref _b); log.Add("tool toolB START"); await Task.Delay(delay); return $"B({s})"; }, "toolB", "Tool B");
        ToolC = AIFunctionFactory.Create(async () => { Interlocked.Increment(ref _c); log.Add("tool toolC START"); await Task.Delay(delay); return "C()"; }, "toolC", "Tool C");
    }

    public AIFunction ToolA { get; }

    public AIFunction ToolB { get; }

    public AIFunction ToolC { get; }

    public int A => Volatile.Read(ref _a);

    public int B => Volatile.Read(ref _b);

    public int C => Volatile.Read(ref _c);

    public IList<AITool> All => [ToolA, ToolB, ToolC];
}
