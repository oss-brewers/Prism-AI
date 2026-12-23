using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenAI;
using static Prism.Agents.Probe.ProbeTurn;

namespace Prism.Agents.Probe;

/// <summary>Runs every scenario of the framework probe in process and returns its statements as data (WP-0.5): the behaviours B1 to B11 of
/// design 04, section 12, in serial and concurrent invocation, streaming and not, with the client set up as the design sets it up: a custom
/// invoker, <c>MaximumIterationsPerRequest = 1</c>, no detailed errors, <c>TerminateOnUnknownCalls = false</c>. The scenarios are those of
/// tests/Prism.Agents.FrameworkProbe, where they were first run at 1.28.0. No model is called and nothing leaves the process.</summary>
public static class ProbeRunner
{
    private static readonly Mode[] Modes = [new(false, false), new(true, false), new(false, true), new(true, true)];

    public static async Task<IReadOnlyList<ProbeStatement>> RunAsync(CancellationToken ct)
    {
        var s = new List<ProbeStatement>();
        await B1Async(s);
        await B2Async(s);
        await B3Async(s, ct);
        await B4Async(s, ct);
        await B5AndB9Async(s);
        await B6Async(s);
        await B7Async(s);
        await B8Async(s);
        await B10Async(s, ct);
        await B11Async(s);
        return s;
    }

    private static bool Last(FunctionInvocationContext c) => c.FunctionCallIndex == c.FunctionCount - 1;

    private static void Add(List<ProbeStatement> s, string behaviour, string id, string text, bool observed, bool? relied) => s.Add(new(behaviour, id, text, observed, relied));

    private static async Task B1Async(List<ProbeStatement> s)
    {
        foreach (var variant in new[] { "two-calls", "single-call" })
        {
            string[] ids = variant == "two-calls" ? ["c1", "c2"] : ["c1"];
            foreach (var mode in Modes)
            {
                var run = await RunDesignAsync(mode,
                    variant == "two-calls"
                        ? [Calls("resp-1", new TextContent("I will call tools."), Call("c1", "toolA", ("x", 1)), Call("c2", "toolB", ("s", "two"))), Text("resp-2", "SECOND")]
                        : [Calls("resp-1", Call("c1", "toolA", ("x", 1))), Text("resp-2", "SECOND")],
                    Last);
                var id = $"B1-{variant}/{mode}";
                var r = run.Response!;
                Add(s, "B1", id, $"the model was called exactly once (count={run.Inner.CallCount})", run.Inner.CallCount == 1, true);
                Add(s, "B1", id, $"every call of the response was executed (toolA={run.Tools.A}, toolB={run.Tools.B})", run.Tools.A + run.Tools.B == ids.Length, true);
                Add(s, "B1", id, "what is returned is the assistant's calls, then the tool's results",
                    r.Messages.Count == 2 && r.Messages[0].Role == ChatRole.Assistant && r.Messages[1].Role == ChatRole.Tool
                    && ids.All(c => r.Messages[0].Contents.OfType<FunctionCallContent>().Any(f => f.CallId == c))
                    && ids.All(c => r.Messages[1].Contents.OfType<FunctionResultContent>().Any(f => f.CallId == c)), true);
                if (variant == "single-call")
                {
                    var call = r.Messages[0].Contents.OfType<FunctionCallContent>().Single();
                    Add(s, "B10", id, "the call that was invoked is marked InformationalOnly in the message returned", call.InformationalOnly, true);
                }
            }
        }
    }

    private static async Task B2Async(List<ProbeStatement> s)
    {
        foreach (var mode in Modes)
        {
            var run = await RunDesignAsync(mode, [Calls("resp-1", Call("c1", "toolA", ("x", 1)), Call("c2", "toolB", ("s", "two")), Call("c3", "toolC")), Text("resp-2", "SECOND")],
                c => c.FunctionCallIndex == 0);
            var id = $"B2/{mode}";
            Add(s, "B2", id, $"the model was called exactly once (count={run.Inner.CallCount})", run.Inner.CallCount == 1, true);
            if (!mode.Concurrent)
            {
                Add(s, "B2", id, $"in serial mode the call that set Terminate was the last one invoked (A={run.Tools.A}, B={run.Tools.B}, C={run.Tools.C})",
                    run.Tools.A == 1 && run.Tools.B == 0 && run.Tools.C == 0, true);
            }
            else
            {
                Add(s, "B2", id, $"in concurrent mode all three calls had been entered when Terminate was set (A={run.Tools.A}, B={run.Tools.B}, C={run.Tools.C})",
                    run.Tools.A == 1 && run.Tools.B == 1 && run.Tools.C == 1, null);
            }
        }
    }

    private static async Task B3Async(List<ProbeStatement> s, CancellationToken ct)
    {
        foreach (var asIs in new[] { true, false })
        {
            foreach (var streaming in new[] { false, true })
            {
                var log = new EventLog();
                var tools = new ProbeTools(log, TimeSpan.Zero);
                var inner = new ProbeChatClient([Calls("resp-1", Call("c1", "toolA", ("x", 1))), Text("resp-2", "final")], log);
                var agent = new ChatClientAgent(inner, new ChatClientAgentOptions { Name = "probe", UseProvidedChatClientAsIs = asIs, ChatOptions = new ChatOptions { Tools = [tools.ToolA] } });
                var session = await agent.CreateSessionAsync(ct);
                var messages = await RunAgentAsync(agent, "hello", session, streaming, ct);
                var id = $"B3/as-is={asIs}/{(streaming ? "stream" : "whole")}";
                var hasFicc = agent.ChatClient.GetService<FunctionInvokingChatClient>() is not null;
                if (asIs)
                {
                    Add(s, "B3", id, "the agent added no function-invoking client of its own", !hasFicc, true);
                    Add(s, "B3", id, $"the tool was not executed and the model was called once (toolA={tools.A}, count={inner.CallCount})",
                        tools.A == 0 && inner.CallCount == 1 && messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Any(), true);
                }
                else
                {
                    Add(s, "B3", id, $"by default the agent adds a function-invoking client and runs the tool (toolA={tools.A}, count={inner.CallCount})", hasFicc && tools.A == 1 && inner.CallCount == 2, null);
                }
            }
        }
    }

    private static List<ChatMessage> SeedHistory() =>
    [
        new(ChatRole.User, "What does tool A say for 7?"),
        new(ChatRole.Assistant, [new FunctionCallContent("h-c1", "toolA", new Dictionary<string, object?> { ["x"] = 7 })]),
        new(ChatRole.Tool, [new FunctionResultContent("h-c1", "A(7)")]),
    ];

    private static async Task B4Async(List<ProbeStatement> s, CancellationToken ct)
    {
        foreach (var (history, streaming) in new[] { ("custom-provider", false), ("custom-provider", true), ("in-memory", false) })
        {
            var log = new EventLog();
            var tools = new ProbeTools(log, TimeSpan.Zero);
            var inner = new ProbeChatClient([Text("resp-1", "Tool A says A(7)."), Text("resp-2", "SECOND")], log);
            var provider = history == "custom-provider" ? new SeededHistoryProvider(SeedHistory()) : null;
            var agent = new ChatClientAgent(DesignClient(inner, false, Last, null, log, []), new ChatClientAgentOptions
            {
                Name = "probe",
                UseProvidedChatClientAsIs = true,
                ChatOptions = new ChatOptions { Instructions = "SYSTEM", Tools = [tools.ToolA] },
                ChatHistoryProvider = provider,
            });
            var session = await agent.CreateSessionAsync(ct);
            if (provider is null)
            {
                session.SetInMemoryChatHistory(SeedHistory());
            }

            Exception? error = null;
            try
            {
                await RunAgentAsync(agent, null, session, streaming, ct);
            }
            catch (Exception e)
            {
                error = e;
            }

            var id = $"B4/{history}/{(streaming ? "stream" : "whole")}";
            var received = inner.Calls.FirstOrDefault()?.Messages ?? [];
            Add(s, "B4", id, $"a run with no new message was accepted and the model was called once (count={inner.CallCount})", error is null && inner.CallCount == 1, true);
            Add(s, "B4", id, $"the model received the history that ends with a tool result, in order ({received.Count} messages)",
                received.Count == 3 && received[0].Role == ChatRole.User && received[1].Role == ChatRole.Assistant && received[2].Role == ChatRole.Tool, true);
        }
    }

    private static async Task B5AndB9Async(List<ProbeStatement> s)
    {
        foreach (var mode in Modes.Where(m => m.Streaming))
        {
            ChatResponseUpdate U(params AIContent[] contents) => new(ChatRole.Assistant, [.. contents]) { ResponseId = "resp-1", MessageId = "msg-resp-1" };
            var streamed = new ProbeTurn
            {
                Response = new ChatResponse(new ChatMessage(ChatRole.Assistant, "unused")),
                Updates =
                [
                    U(new TextContent("Let me ")), U(Call("c1", "toolA", ("x", 1))), U(new TextContent("check. ")), U(Call("c2", "toolB", ("s", "two"))),
                    U(new TextContent("(last text)")),
                    new() { Role = ChatRole.Assistant, ResponseId = "resp-1", MessageId = "msg-resp-1", FinishReason = ChatFinishReason.ToolCalls },
                ],
            };
            var run = await RunDesignAsync(mode, [streamed, Text("resp-2", "SECOND")], Last, streamDelay: TimeSpan.FromMilliseconds(40));
            var events = run.Log.Snapshot();
            var end = events.FindIndex(e => e == "inner#1 stream END");
            var firstInvoke = events.FindIndex(e => e.StartsWith("invoker ENTER", StringComparison.Ordinal));
            var before = events.FindIndex(e => e.StartsWith("caller RECEIVED", StringComparison.Ordinal) && e.Contains("text(Let me )", StringComparison.Ordinal));
            var after = events.FindIndex(e => e.StartsWith("caller RECEIVED", StringComparison.Ordinal) && e.Contains("text(check. )", StringComparison.Ordinal));
            var id = $"B5/{mode}";
            Add(s, "B5", id, "nothing was invoked before the inner stream had ended", end >= 0 && firstInvoke > end, true);
            Add(s, "B5", id, $"the model was called exactly once (count={run.Inner.CallCount})", run.Inner.CallCount == 1, true);
            Add(s, "B9", id, "the text before the first function call reached the caller before the inner stream ended", before >= 0 && before < end, true);
            Add(s, "B9", id, "the text after the first function call reached the caller only after the inner stream ended", after > end, true);
        }
    }

    private static async Task B6Async(List<ProbeStatement> s)
    {
        foreach (var mode in Modes)
        {
            var a = await RunDesignAsync(mode, [Calls("resp-1", Call("u1", "no_such_tool", ("q", 1))), Calls("resp-2", Call("k2", "toolA", ("x", 2))), Text("resp-3", "THIRD")], Last,
                tools: t => [t.ToolA]);
            var unknown = a.Results.FirstOrDefault(r => r.CallId == "u1");
            Add(s, "B6", $"B6-unknown/{mode}", "the invoker was not called for a function that is not among the tools", a.Invoked.All(i => i.Name != "no_such_tool"), true);
            Add(s, "B6", $"B6-unknown/{mode}", "the client answered the unknown call itself, with a result", unknown is not null && unknown.Result is not null, true);

            var d = await RunDesignAsync(mode, [Calls("resp-1", Call("u1", "no_such_tool", ("q", 1)), Call("k2", "toolA", ("x", 2))), Text("resp-2", "SECOND"), Text("resp-3", "THIRD")], Last,
                tools: t => [t.ToolA]);
            var k2 = d.Invoked.FirstOrDefault(i => i.CallId == "k2");
            Add(s, "B6", $"B6-unknown-first/{mode}", $"FunctionCount counts the unknown call (k2 is index {k2.Index} of {k2.Count})", k2.Count == 2 && k2.Index == 1, true);
            Add(s, "B6", $"B6-unknown-first/{mode}", $"the Terminate-on-last rule fired on k2 and the model was called once (count={d.Inner.CallCount})", d.Inner.CallCount == 1, true);
        }
    }

    private static async Task B7Async(List<ProbeStatement> s)
    {
        foreach (var mode in Modes)
        {
            var b = await RunDesignAsync(mode, [Calls("resp-1", Call("k1", "toolA", ("x", 1))), Calls("resp-2", Call("k2", "toolB", ("s", "two"))), Text("resp-3", "THIRD")], _ => false);
            var calls = b.Response!.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Select(c => c.CallId).ToList();
            Add(s, "B7", $"B7-no-terminate/{mode}", $"with nothing setting Terminate the model was called again although MaximumIterationsPerRequest is 1 (count={b.Inner.CallCount})", b.Inner.CallCount == 2, true);
            Add(s, "B7", $"B7-no-terminate/{mode}", $"the second response's call was not executed and is returned without a result (toolB={b.Tools.B})",
                b.Tools.B == 0 && calls.Contains("k2") && b.Results.All(r => r.CallId != "k2"), true);

            var f = await RunDesignAsync(mode, [Calls("resp-1", Call("k1", "toolA", ("x", 1))), Text("resp-2", "SECOND"), Text("resp-3", "THIRD")], _ => false,
                configureOptions: o => { o.ToolMode = ChatToolMode.RequireAny; o.AllowMultipleToolCalls = true; });
            var second = f.Inner.Calls.ElementAtOrDefault(1)?.Options;
            Add(s, "B7", $"B7-second-request/{mode}", "the second request carried no tools and no tool mode", second is not null && (second.Tools is null || second.Tools.Count == 0) && second.ToolMode is null, true);
            Add(s, "B7", $"B7-second-request/{mode}", $"a second response with no function call ended the loop (count={f.Inner.CallCount})", f.Inner.CallCount == 2, true);
        }
    }

    private static async Task B8Async(List<ProbeStatement> s)
    {
        foreach (var mode in Modes)
        {
            // A fresh script for each run: the function-invoking client marks the calls of a response it handled.
            IReadOnlyList<ProbeTurn> Script() => [Calls("resp-1", Call("c1", "toolA", ("x", 1))), Calls("resp-2", Call("c2", "toolA", ("x", 2))), Text("resp-3", "THIRD")];
            var before = await RunDesignAsync(mode, Script(), Last, invoke: (_, _) => throw new InvalidOperationException("boom"));
            Add(s, "B8", $"B8-throw-before-terminate/{mode}", $"an invoker that threw before setting Terminate did not end the loop (count={before.Inner.CallCount})", before.Inner.CallCount == 2 && before.Error is null, true);
            var after = await RunDesignAsync(mode, Script(), Last, invoke: (c, _) => { c.Terminate = true; throw new InvalidOperationException("boom"); });
            Add(s, "B8", $"B8-throw-after-terminate/{mode}", $"an invoker that set Terminate and then threw ended the loop (count={after.Inner.CallCount})", after.Inner.CallCount == 1 && after.Error is null, true);
        }
    }

    private static async Task B10Async(List<ProbeStatement> s, CancellationToken ct)
    {
        foreach (var api in new[] { "chat-completions", "responses" })
        {
            var handler = new CaptureHandler();
            var openai = new OpenAIClient(new ApiKeyCredential("not-a-real-key"),
                new OpenAIClientOptions { Transport = new HttpClientPipelineTransport(new HttpClient(handler)), Endpoint = new Uri("http://in-memory.invalid/v1") });
            IChatClient chat = api == "chat-completions" ? openai.GetChatClient("model-x").AsIChatClient() : openai.GetResponsesClient().AsIChatClient("model-x");
            List<ChatMessage> history =
            [
                new(ChatRole.User, "What does tool A say for 7?"),
                new(ChatRole.Assistant, [new FunctionCallContent("call_h1", "toolA", new Dictionary<string, object?> { ["x"] = 7 }) { InformationalOnly = true }]),
                new(ChatRole.Tool, [new FunctionResultContent("call_h1", "A(7)")]),
            ];
            await chat.GetResponseAsync(history, cancellationToken: ct);
            var body = handler.Bodies.Single();
            Add(s, "B10", $"B10-adapter/{api}", "the OpenAI client still sends a call marked InformationalOnly when history is replayed",
                body.Contains("call_h1", StringComparison.Ordinal) && (body.Contains("\"tool_calls\"", StringComparison.Ordinal) || body.Contains("\"function_call\"", StringComparison.Ordinal)), true);
        }
    }

    private static async Task B11Async(List<ProbeStatement> s)
    {
        foreach (var mode in Modes.Where(m => !m.Concurrent))
        {
            IReadOnlyList<ProbeTurn> Script() => [Calls("resp-1", Call("c1", "toolA", ("x", 1))), Text("resp-2", "SECOND")];
            var nul = await RunDesignAsync(mode, Script(), Last, invoke: (_, _) => new ValueTask<object?>((object?)null));
            Add(s, "B11", $"B11-null/{mode}", "a null from the invoker is replaced by a result of the client's own", nul.Results.Count == 1 && nul.Results[0].Result is not null, true);
            FunctionResultContent? returned = null;
            var same = await RunDesignAsync(mode, Script(), Last, invoke: (c, _) => new ValueTask<object?>(returned = new FunctionResultContent(c.CallContent.CallId, "own")));
            Add(s, "B11", $"B11-result-content/{mode}", $"a FunctionResultContent with the call's id that the invoker returns is used as it is", same.Results.Count == 1 && ReferenceEquals(same.Results[0], returned), true);
        }
    }

    private static FunctionInvokingChatClient DesignClient(IChatClient inner, bool concurrent, Func<FunctionInvocationContext, bool> terminateWhen,
        Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>>? invoke, EventLog log, List<(string CallId, string Name, int Index, int Count)> invoked)
    {
        var client = new FunctionInvokingChatClient(inner)
        {
            MaximumIterationsPerRequest = 1,
            IncludeDetailedErrors = false,
            TerminateOnUnknownCalls = false,
            AllowConcurrentInvocation = concurrent,
        };
        client.FunctionInvoker = async (ctx, ct) =>
        {
            log.Add($"invoker ENTER {ctx.CallContent.CallId}");
            lock (invoked)
            {
                invoked.Add((ctx.CallContent.CallId, ctx.CallContent.Name, ctx.FunctionCallIndex, ctx.FunctionCount));
            }

            var result = invoke is not null ? await invoke(ctx, ct) : await ctx.Function.InvokeAsync(ctx.Arguments, ct);
            if (terminateWhen(ctx))
            {
                ctx.Terminate = true;
            }

            return result;
        };
        return client;
    }

    private static async Task<DesignRun> RunDesignAsync(Mode mode, IReadOnlyList<ProbeTurn> script, Func<FunctionInvocationContext, bool> terminateWhen,
        Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>>? invoke = null, Func<ProbeTools, IList<AITool>>? tools = null,
        Action<ChatOptions>? configureOptions = null, TimeSpan? streamDelay = null)
    {
        var log = new EventLog();
        var box = new ProbeTools(log, TimeSpan.FromMilliseconds(20));
        var inner = new ProbeChatClient(script, log) { StreamDelay = streamDelay ?? TimeSpan.FromMilliseconds(15) };
        var invoked = new List<(string CallId, string Name, int Index, int Count)>();
        var client = DesignClient(inner, mode.Concurrent, terminateWhen, invoke, log, invoked);
        var options = new ChatOptions { Tools = tools?.Invoke(box) ?? box.All };
        configureOptions?.Invoke(options);
        ChatResponse? response = null;
        Exception? error = null;
        try
        {
            if (mode.Streaming)
            {
                var updates = new List<ChatResponseUpdate>();
                await foreach (var u in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")], options))
                {
                    log.Add($"caller RECEIVED {ProbeChatClient.Describe(u)}");
                    updates.Add(u);
                }

                response = updates.ToChatResponse();
            }
            else
            {
                response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")], options);
            }
        }
        catch (Exception e)
        {
            error = e;
        }

        return new DesignRun(response, error, inner, box, log, invoked);
    }

    private static async Task<List<ChatMessage>> RunAgentAsync(AIAgent agent, string? message, AgentSession session, bool streaming, CancellationToken ct)
    {
        if (!streaming)
        {
            var response = message is null ? await agent.RunAsync(session, null, ct) : await agent.RunAsync(message, session, null, ct);
            return [.. response.Messages];
        }

        var updates = new List<AgentResponseUpdate>();
        await foreach (var u in message is null ? agent.RunStreamingAsync(session, null, ct) : agent.RunStreamingAsync(message, session, null, ct))
        {
            updates.Add(u);
        }

        return [.. updates.ToAgentResponse().Messages];
    }

    private sealed record Mode(bool Concurrent, bool Streaming)
    {
        public override string ToString() => $"{(Concurrent ? "concurrent" : "serial")}/{(Streaming ? "stream" : "whole")}";
    }

    private sealed record DesignRun(ChatResponse? Response, Exception? Error, ProbeChatClient Inner, ProbeTools Tools, EventLog Log, List<(string CallId, string Name, int Index, int Count)> Invoked)
    {
        public List<FunctionResultContent> Results => Response?.Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToList() ?? [];
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            var reply = request.RequestUri!.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal)
                ? """{"id":"chatcmpl-1","object":"chat.completion","created":1700000000,"model":"model-x","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}"""
                : """{"id":"resp_1","object":"response","created_at":1700000000,"status":"completed","model":"model-x","output":[{"type":"message","id":"msg_1","status":"completed","role":"assistant","content":[{"type":"output_text","text":"ok","annotations":[]}]}],"usage":{"input_tokens":1,"output_tokens":1,"total_tokens":2}}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class SeededHistoryProvider(IEnumerable<ChatMessage> seed) : ChatHistoryProvider
    {
        private readonly List<ChatMessage> _history = [.. seed];

        public override IReadOnlyList<string> StateKeys => ["probe-history"];

        protected override ValueTask<IEnumerable<ChatMessage>> ProvideChatHistoryAsync(InvokingContext context, CancellationToken cancellationToken = default) => new(_history.ToList());

        protected override ValueTask StoreChatHistoryAsync(InvokedContext context, CancellationToken cancellationToken = default)
        {
            _history.AddRange(context.RequestMessages);
            _history.AddRange(context.ResponseMessages ?? []);
            return default;
        }
    }
}
