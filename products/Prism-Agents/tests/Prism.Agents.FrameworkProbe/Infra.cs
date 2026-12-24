using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Prism.Agents.FrameworkProbe;

/// <summary>Ordered, thread-safe record of what happened in a run.</summary>
public sealed class EventLog
{
    private readonly List<string> _events = [];
    private readonly object _gate = new();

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

/// <summary>One pre-set answer of the scripted model.</summary>
public sealed class ScriptedTurn
{
    public required ChatResponse Response { get; init; }

    /// <summary>Explicit streaming shape. When null the updates are derived from <see cref="Response"/>: one update per content item plus a closing update.</summary>
    public IReadOnlyList<ChatResponseUpdate>? Updates { get; init; }

    public IReadOnlyList<ChatResponseUpdate> GetUpdates()
    {
        if (Updates is not null)
        {
            return Updates;
        }

        var list = new List<ChatResponseUpdate>();
        foreach (ChatMessage m in Response.Messages)
        {
            foreach (AIContent c in m.Contents)
            {
                list.Add(new ChatResponseUpdate(m.Role, [c]) { ResponseId = Response.ResponseId, MessageId = m.MessageId, ModelId = Response.ModelId });
            }
        }

        var last = new ChatResponseUpdate
        {
            Role = ChatRole.Assistant,
            ResponseId = Response.ResponseId,
            MessageId = Response.Messages.LastOrDefault()?.MessageId,
            FinishReason = Response.FinishReason,
            ModelId = Response.ModelId,
        };
        if (Response.Usage is not null)
        {
            last.Contents.Add(new UsageContent(Response.Usage));
        }

        list.Add(last);
        return list;
    }
}

public sealed record InnerCall(int Number, bool Streaming, IReadOnlyList<string> Messages, string Options);

/// <summary>A chat client that returns pre-set responses in order, counts calls and records what it was given.</summary>
public sealed class ScriptedChatClient : IChatClient
{
    private readonly List<ScriptedTurn> _turns;
    private readonly EventLog _log;
    private readonly object _gate = new();
    private int _callCount;

    public ScriptedChatClient(List<ScriptedTurn> turns, EventLog log)
    {
        _turns = turns;
        _log = log;
    }

    public List<InnerCall> Calls { get; } = [];

    public int CallCount => Volatile.Read(ref _callCount);

    public int ScriptedTurns => _turns.Count;

    public TimeSpan StreamDelay { get; set; } = TimeSpan.FromMilliseconds(15);

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        (int n, ScriptedTurn turn) = Next(messages, options, streaming: false);
        await Task.Yield();
        _log.Add($"inner#{n} RETURNS response {turn.Response.ResponseId}");
        return turn.Response;
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        (int n, ScriptedTurn turn) = Next(messages, options, streaming: true);
        IReadOnlyList<ChatResponseUpdate> updates = turn.GetUpdates();
        _log.Add($"inner#{n} stream START ({updates.Count} updates scripted)");
        try
        {
            for (int i = 0; i < updates.Count; i++)
            {
                await Task.Delay(StreamDelay, cancellationToken);
                _log.Add($"inner#{n} YIELD update {i}: {D.Update(updates[i])}");
                yield return updates[i];
            }

            _log.Add($"inner#{n} stream END (all {updates.Count} updates yielded, iterator about to complete)");
        }
        finally
        {
            _log.Add($"inner#{n} stream iterator finished/disposed");
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
        => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    private (int Number, ScriptedTurn Turn) Next(IEnumerable<ChatMessage> messages, ChatOptions? options, bool streaming)
    {
        lock (_gate)
        {
            int n = ++_callCount;
            List<string> snapshot = messages.Select(D.Message).ToList();
            Calls.Add(new InnerCall(n, streaming, snapshot, D.Options(options)));
            _log.Add($"inner#{n} CALLED ({(streaming ? "streaming" : "non-streaming")}) with {snapshot.Count} message(s)");
            ScriptedTurn turn = n <= _turns.Count
                ? _turns[n - 1]
                : new ScriptedTurn
                {
                    Response = new ChatResponse(new ChatMessage(ChatRole.Assistant, $"<<SCRIPT EXHAUSTED at inner call {n}>>") { MessageId = $"msg-exhausted-{n}" })
                    {
                        ResponseId = $"resp-exhausted-{n}",
                        FinishReason = ChatFinishReason.Stop,
                    },
                };
            return (n, turn);
        }
    }
}

public sealed class Marker(string name)
{
    public string Name { get; } = name;
}

/// <summary>Minimal service provider so that no DI package is needed.</summary>
public sealed class MarkerServices : IServiceProvider
{
    private readonly Marker _marker = new("marker-from-functionInvocationServices");

    public object? GetService(Type serviceType) => serviceType == typeof(Marker) ? _marker : null;
}

public sealed record CustomResult(string Payload, int Number);

/// <summary>Tools created with AIFunctionFactory; each counts its executions.</summary>
public sealed class ToolBox
{
    private readonly EventLog _log;

    public int A;
    public int B;
    public int C;
    public int P;

    public ToolBox(EventLog log, TimeSpan delay)
    {
        _log = log;

        ToolA = AIFunctionFactory.Create(
            async (int x) =>
            {
                Interlocked.Increment(ref A);
                _log.Add($"tool toolA START x={x}");
                await Task.Delay(delay);
                _log.Add("tool toolA END");
                return $"A({x})";
            },
            "toolA",
            "Tool A");

        ToolB = AIFunctionFactory.Create(
            async (string s) =>
            {
                Interlocked.Increment(ref B);
                _log.Add($"tool toolB START s={s}");
                await Task.Delay(delay);
                _log.Add("tool toolB END");
                return $"B({s})";
            },
            "toolB",
            "Tool B");

        ToolC = AIFunctionFactory.Create(
            async () =>
            {
                Interlocked.Increment(ref C);
                _log.Add("tool toolC START");
                await Task.Delay(delay);
                _log.Add("tool toolC END");
                return "C()";
            },
            "toolC",
            "Tool C");

        ToolP = AIFunctionFactory.Create(
            (AIFunctionArguments args) =>
            {
                Interlocked.Increment(ref P);
                string context = args.Context is null ? "null" : "{" + string.Join(", ", args.Context.Select(kv => $"{kv.Key}={kv.Value}")) + "}";
                string services = args.Services is null ? "null" : args.Services.GetType().Name;
                string marker = args.Services?.GetService(typeof(Marker)) is Marker m ? m.Name : "n/a";
                string seen = $"toolP saw Arguments.Context={context}; Arguments.Services={services}; Marker={marker}";
                _log.Add("tool " + seen);
                return seen;
            },
            "toolP",
            "Probe tool that reports what it can reach");
    }

    public AIFunction ToolA { get; }

    public AIFunction ToolB { get; }

    public AIFunction ToolC { get; }

    public AIFunction ToolP { get; }
}

/// <summary>A custom ChatHistoryProvider that keeps one list and logs what the agent asks of it.</summary>
public sealed class RecordingHistoryProvider : ChatHistoryProvider
{
    private readonly EventLog _log;

    public RecordingHistoryProvider(EventLog log, IEnumerable<ChatMessage>? seed = null)
    {
        _log = log;
        if (seed is not null)
        {
            History.AddRange(seed);
        }
    }

    public List<ChatMessage> History { get; } = [];

    public int ProvideCalls { get; private set; }

    public int StoreCalls { get; private set; }

    public override IReadOnlyList<string> StateKeys => ["recording-history"];

    protected override ValueTask<IEnumerable<ChatMessage>> ProvideChatHistoryAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        ProvideCalls++;
        List<ChatMessage> request = context.RequestMessages.ToList();
        _log.Add($"history PROVIDE #{ProvideCalls}: returning {History.Count} stored message(s); context.RequestMessages has {request.Count}: [{string.Join(" | ", request.Select(D.Message))}]");
        return new(History.ToList());
    }

    protected override ValueTask StoreChatHistoryAsync(InvokedContext context, CancellationToken cancellationToken = default)
    {
        StoreCalls++;
        List<ChatMessage> request = context.RequestMessages.ToList();
        List<ChatMessage> response = context.ResponseMessages?.ToList() ?? [];
        _log.Add($"history STORE #{StoreCalls}: RequestMessages={request.Count} [{string.Join(" | ", request.Select(m => $"({m.GetAgentRequestMessageSourceType().Value}) {D.Message(m)}"))}]");
        _log.Add($"history STORE #{StoreCalls}: ResponseMessages={response.Count} [{string.Join(" | ", response.Select(D.Message))}] InvokeException={(context.InvokeException is null ? "null" : context.InvokeException.GetType().Name)}");
        History.AddRange(request);
        History.AddRange(response);
        return default;
    }
}

/// <summary>Text descriptions of the library's objects.</summary>
public static class D
{
    public static string Q(string? s) => s is null ? "null" : "\"" + s.Replace("\"", "\\\"") + "\"";

    public static string Value(object? o) => o switch
    {
        null => "null",
        string s => $"(String){Q(s)}",
        JsonElement je => $"(JsonElement:{je.ValueKind}){je.GetRawText()}",
        AIContent c => $"({o.GetType().Name}){Content(c)}",
        _ => $"({o.GetType().Name}){o}",
    };

    public static string Args(IEnumerable<KeyValuePair<string, object?>>? args)
        => args is null ? "null" : "{" + string.Join(", ", args.Select(kv => $"{kv.Key}={kv.Value}")) + "}";

    public static string Content(AIContent c) => c switch
    {
        TextContent t => $"Text({Q(t.Text)})",
        FunctionCallContent f => $"FunctionCall(callId={f.CallId}, name={f.Name}, args={Args(f.Arguments)}, InformationalOnly={f.InformationalOnly})",
        FunctionResultContent r => $"FunctionResult(callId={r.CallId}, result={Value(r.Result)}, exception={(r.Exception is null ? "null" : r.Exception.GetType().Name + ":" + Q(r.Exception.Message))})",
        UsageContent u => $"Usage(in={u.Details.InputTokenCount}, out={u.Details.OutputTokenCount}, total={u.Details.TotalTokenCount})",
        ErrorContent e => $"Error({Q(e.Message)})",
        _ => $"{c.GetType().Name}({c})",
    };

    public static string Contents(IEnumerable<AIContent> contents) => "[" + string.Join(", ", contents.Select(Content)) + "]";

    public static string Message(ChatMessage m)
        => $"{m.Role.Value}{(m.MessageId is null ? "" : $"<{m.MessageId}>")}{(m.AuthorName is null ? "" : $"(author={m.AuthorName})")}{Contents(m.Contents)}";

    public static string Update(ChatResponseUpdate u)
        => $"update(role={u.Role?.Value ?? "null"}, messageId={u.MessageId ?? "null"}, responseId={u.ResponseId ?? "null"}, finish={u.FinishReason?.Value ?? "null"}){Contents(u.Contents)}";

    public static string AgentUpdate(AgentResponseUpdate u)
        => $"agentUpdate(role={u.Role?.Value ?? "null"}, messageId={u.MessageId ?? "null"}, responseId={u.ResponseId ?? "null"}, finish={u.FinishReason?.Value ?? "null"}){Contents(u.Contents)}";

    public static string Usage(UsageDetails? u) => u is null ? "null" : $"in={u.InputTokenCount}/out={u.OutputTokenCount}/total={u.TotalTokenCount}";

    public static string ResponseHeader(ChatResponse r)
        => $"responseId={r.ResponseId ?? "null"} finish={r.FinishReason?.Value ?? "null"} usage=({Usage(r.Usage)}) conversationId={r.ConversationId ?? "null"} messages={r.Messages.Count}";

    public static string AgentResponseHeader(AgentResponse r)
        => $"responseId={r.ResponseId ?? "null"} finish={r.FinishReason?.Value ?? "null"} usage=({Usage(r.Usage)}) messages={r.Messages.Count} Text={Q(r.Text)}";

    public static string Options(ChatOptions? o)
    {
        if (o is null)
        {
            return "options=null";
        }

        string tools = o.Tools is null ? "null" : "[" + string.Join(",", o.Tools.Select(t => t.Name)) + "]";
        return $"tools={tools} toolMode={(o.ToolMode is null ? "null" : o.ToolMode.GetType().Name)} instructions={Q(o.Instructions)} conversationId={o.ConversationId ?? "null"} allowMultipleToolCalls={(o.AllowMultipleToolCalls is null ? "null" : o.AllowMultipleToolCalls.ToString())}";
    }

    /// <summary>The chain of chat clients, outermost first, following DelegatingChatClient.InnerClient.</summary>
    public static string Pipeline(IChatClient client)
    {
        PropertyInfo inner = typeof(DelegatingChatClient).GetProperty("InnerClient", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        var parts = new List<string>();
        object? current = client;
        while (current is not null)
        {
            parts.Add(current.GetType().Name);
            current = current is DelegatingChatClient d ? inner.GetValue(d) : null;
        }

        return string.Join(" -> ", parts);
    }

    public static string Context(FunctionInvocationContext c)
    {
        string context = c.Arguments.Context is null ? "null" : $"dictionary(count={c.Arguments.Context.Count})";
        string services = c.Arguments.Services is null
            ? "null"
            : $"{c.Arguments.Services.GetType().Name}(Marker={(c.Arguments.Services.GetService(typeof(Marker)) is Marker m ? m.Name : "n/a")})";
        string options = c.Options is null ? "null" : $"set(tools={(c.Options.Tools is null ? "null" : "[" + string.Join(",", c.Options.Tools.Select(t => t.Name)) + "]")})";
        return $"CallContent.CallId={c.CallContent.CallId} CallContent.Name={c.CallContent.Name} Function.Name={c.Function.Name} FunctionCallIndex={c.FunctionCallIndex} FunctionCount={c.FunctionCount} Iteration={c.Iteration} IsStreaming={c.IsStreaming} Terminate(on entry)={c.Terminate} Arguments={Args(c.Arguments)} Arguments.Context={context} Arguments.Services={services} Messages.Count={c.Messages.Count} Options={options} CurrentContext==context:{ReferenceEquals(FunctionInvokingChatClient.CurrentContext, c)} AIAgent.CurrentRunContext={(AIAgent.CurrentRunContext is null ? "null" : "set")}";
    }
}

/// <summary>Observed truth values, collected for the closing table.</summary>
public static class Checks
{
    private static readonly List<(string Id, string Text, bool Value)> s_all = [];

    public static void Record(string id, string text, bool value)
    {
        s_all.Add((id, text, value));
        Console.WriteLine($"    OBSERVED [{(value ? "TRUE " : "FALSE")}] {id}: {text}");
    }

    public static void PrintSummary()
    {
        Console.WriteLine();
        Console.WriteLine("==================== SUMMARY OF OBSERVATIONS ====================");
        foreach ((string id, string text, bool value) in s_all)
        {
            Console.WriteLine($"[{(value ? "TRUE " : "FALSE")}] {id}: {text}");
        }
    }
}
