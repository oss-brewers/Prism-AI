using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Prism.Agents.FrameworkProbe;

/// <summary>What one function-invoking-client scenario consists of.</summary>
public sealed class FiccSpec
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public required Func<List<ScriptedTurn>> Script { get; init; }

    public Func<ToolBox, IList<AITool>> Tools { get; init; } = t => [t.ToolA, t.ToolB, t.ToolC];

    /// <summary>When the custom invoker sets FunctionInvocationContext.Terminate = true (after the call ran).</summary>
    public Func<FunctionInvocationContext, bool> TerminateWhen { get; init; } = _ => false;

    /// <summary>Replaces the default "call context.Function.InvokeAsync(context.Arguments)" body of the invoker.</summary>
    public Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>>? Invoke { get; init; }

    public Action<FunctionInvocationContext>? BeforeInvoke { get; init; }

    public Action<FunctionInvokingChatClient>? Configure { get; init; }

    public Action<ChatOptions>? ConfigureOptions { get; init; }

    public IServiceProvider? Services { get; init; }

    public TimeSpan ToolDelay { get; init; } = TimeSpan.FromMilliseconds(20);

    public bool PrintEvents { get; init; }

    public bool PrintInvokerMessages { get; init; }

    public bool Quiet { get; init; }
}

public sealed class FiccRun
{
    public required string Mode { get; init; }

    public required bool Concurrent { get; init; }

    public required bool Streaming { get; init; }

    public required EventLog Log { get; init; }

    public required ScriptedChatClient Inner { get; init; }

    public required ToolBox Tools { get; init; }

    public List<string> InvokerContexts { get; } = [];

    public List<string> InvokerMessages { get; } = [];

    public ChatResponse? Response { get; set; }

    public List<ChatResponseUpdate>? Updates { get; set; }

    public Exception? Error { get; set; }

    public int InputCountAfter { get; set; }

    public string OptionsAfter { get; set; } = "";

    public List<FunctionCallContent> CallContents
        => Response is null ? [] : Response.Messages.SelectMany(m => m.Contents.OfType<FunctionCallContent>()).ToList();

    public List<FunctionResultContent> ResultContents
        => Response is null ? [] : Response.Messages.SelectMany(m => m.Contents.OfType<FunctionResultContent>()).ToList();
}

public static class Program
{
    private static readonly (bool Concurrent, bool Streaming, string Name)[] s_modes =
    [
        (false, false, "serial/GetResponseAsync"),
        (true, false, "concurrent/GetResponseAsync"),
        (false, true, "serial/GetStreamingResponseAsync"),
        (true, true, "concurrent/GetStreamingResponseAsync"),
    ];

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        HashSet<string>? only = args.Length > 0 ? new HashSet<string>(args, StringComparer.OrdinalIgnoreCase) : null;
        bool Want(string id) => only is null || only.Contains(id);

        PrintVersions();
        if (Want("DEFAULTS")) { Defaults(); }
        if (Want("B1")) { await B1Async(); }
        if (Want("B2")) { await B2Async(); }
        if (Want("B5")) { await B5Async(); }
        if (Want("B6")) { await B6Async(); }
        if (Want("B7")) { await B7Async(); }
        if (Want("B8")) { await B8Async(); }
        if (Want("E")) { await ExceptionsAsync(); }
        if (Want("B3")) { await B3Async(); }
        if (Want("B4")) { await B4Async(); }
        if (Want("X1")) { await X1Async(); }
        if (Want("X2")) { await X2Async(); }
        if (Want("WF")) { await WorkflowProbe.RunAsync(); }
        Checks.PrintSummary();
        return 0;
    }

    // ------------------------------------------------------------------ plumbing

    private static void W(string s = "") => Console.WriteLine(s);

    private static void Section(string id, string title)
    {
        W();
        W($"==================== {id}: {title} ====================");
    }

    private static bool Last(FunctionInvocationContext c) => c.FunctionCallIndex == c.FunctionCount - 1;

    private static FunctionCallContent Call(string id, string name, params (string Key, object? Value)[] args)
        => new(id, name, args.ToDictionary(a => a.Key, a => a.Value));

    private static ScriptedTurn Turn(string responseId, ChatFinishReason finish, (long In, long Out) usage, params AIContent[] contents)
        => new()
        {
            Response = new ChatResponse(new ChatMessage(ChatRole.Assistant, contents.ToList()) { MessageId = "msg-" + responseId })
            {
                ResponseId = responseId,
                FinishReason = finish,
                ModelId = "scripted-model",
                Usage = new UsageDetails { InputTokenCount = usage.In, OutputTokenCount = usage.Out, TotalTokenCount = usage.In + usage.Out },
            },
        };

    private static ScriptedTurn TextTurn(string responseId, string text)
        => Turn(responseId, ChatFinishReason.Stop, (20, 7), new TextContent(text));

    /// <summary>The set-up the design uses: custom FunctionInvoker, MaximumIterationsPerRequest = 1, no detailed errors, TerminateOnUnknownCalls = false.</summary>
    private static FunctionInvokingChatClient CreateDesignClient(
        IChatClient inner,
        bool concurrent,
        EventLog log,
        List<string> contexts,
        List<string>? invokerMessages,
        Func<FunctionInvocationContext, bool> terminateWhen,
        Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>>? invoke = null,
        Action<FunctionInvocationContext>? beforeInvoke = null,
        IServiceProvider? services = null)
    {
        var client = new FunctionInvokingChatClient(inner, loggerFactory: null, functionInvocationServices: services)
        {
            MaximumIterationsPerRequest = 1,
            IncludeDetailedErrors = false,
            TerminateOnUnknownCalls = false,
            AllowConcurrentInvocation = concurrent,
        };

        client.FunctionInvoker = async (ctx, ct) =>
        {
            log.Add($"invoker ENTER {ctx.CallContent.CallId} ({ctx.CallContent.Name}) FunctionCallIndex={ctx.FunctionCallIndex} FunctionCount={ctx.FunctionCount}");
            lock (contexts)
            {
                contexts.Add(D.Context(ctx));
                if (invokerMessages is not null && invokerMessages.Count == 0)
                {
                    invokerMessages.AddRange(ctx.Messages.Select(D.Message));
                }
            }

            beforeInvoke?.Invoke(ctx);
            object? result = invoke is not null
                ? await invoke(ctx, ct).ConfigureAwait(false)
                : await ctx.Function.InvokeAsync(ctx.Arguments, ct).ConfigureAwait(false);
            if (terminateWhen(ctx))
            {
                ctx.Terminate = true;
                log.Add($"invoker SET Terminate=true on {ctx.CallContent.CallId}");
            }

            log.Add($"invoker EXIT {ctx.CallContent.CallId}");
            return result;
        };

        return client;
    }

    private static async Task<FiccRun> RunFiccAsync((bool Concurrent, bool Streaming, string Name) mode, FiccSpec spec)
    {
        var log = new EventLog();
        var tools = new ToolBox(log, spec.ToolDelay);
        var inner = new ScriptedChatClient(spec.Script(), log);
        var run = new FiccRun { Mode = mode.Name, Concurrent = mode.Concurrent, Streaming = mode.Streaming, Log = log, Inner = inner, Tools = tools };

        FunctionInvokingChatClient client = CreateDesignClient(
            inner, mode.Concurrent, log, run.InvokerContexts, spec.PrintInvokerMessages ? run.InvokerMessages : null,
            spec.TerminateWhen, spec.Invoke, spec.BeforeInvoke, spec.Services);
        spec.Configure?.Invoke(client);

        var input = new List<ChatMessage> { new(ChatRole.User, "user question") };
        var options = new ChatOptions { Tools = spec.Tools(tools) };
        spec.ConfigureOptions?.Invoke(options);
        try
        {
            if (!mode.Streaming)
            {
                run.Response = await client.GetResponseAsync(input, options);
            }
            else
            {
                var updates = new List<ChatResponseUpdate>();
                run.Updates = updates;
                await foreach (ChatResponseUpdate u in client.GetStreamingResponseAsync(input, options))
                {
                    log.Add($"caller RECEIVED update #{updates.Count}: {D.Update(u)}");
                    updates.Add(u);
                }

                run.Response = updates.ToChatResponse();
            }
        }
        catch (Exception ex)
        {
            run.Error = ex;
        }

        run.InputCountAfter = input.Count;
        run.OptionsAfter = D.Options(options);
        if (!spec.Quiet)
        {
            Print(run, spec);
        }

        return run;
    }

    private static void Print(FiccRun run, FiccSpec spec)
    {
        W($"--- [{spec.Id}] {spec.Title} | mode={run.Mode}");
        if (run.Error is not null)
        {
            W($"    EXCEPTION thrown to the caller: {run.Error.GetType().FullName}: {run.Error.Message}");
        }

        W($"    inner-client call count: {run.Inner.CallCount} (script has {run.Inner.ScriptedTurns} turn(s))");
        foreach (InnerCall c in run.Inner.Calls)
        {
            W($"      inner#{c.Number} ({(c.Streaming ? "streaming" : "non-streaming")}) {c.Options}");
            for (int i = 0; i < c.Messages.Count; i++)
            {
                W($"        received[{i}] {c.Messages[i]}");
            }
        }

        W($"    tool executions: toolA={run.Tools.A} toolB={run.Tools.B} toolC={run.Tools.C} toolP={run.Tools.P}");
        W($"    custom invoker entered {run.InvokerContexts.Count} time(s)");
        foreach (string s in run.InvokerContexts)
        {
            W($"      {s}");
        }

        if (spec.PrintInvokerMessages)
        {
            W($"    context.Messages as seen by the first invoker call ({run.InvokerMessages.Count}):");
            for (int i = 0; i < run.InvokerMessages.Count; i++)
            {
                W($"      [{i}] {run.InvokerMessages[i]}");
            }
        }

        if (run.Updates is not null)
        {
            W($"    streamed updates yielded to the caller: {run.Updates.Count}");
            for (int i = 0; i < run.Updates.Count; i++)
            {
                W($"      #{i} {D.Update(run.Updates[i])}");
            }
        }

        if (run.Response is not null)
        {
            W($"    {(run.Updates is null ? "returned ChatResponse" : "updates composed with ToChatResponse()")}: {D.ResponseHeader(run.Response)}");
            for (int i = 0; i < run.Response.Messages.Count; i++)
            {
                W($"      [{i}] {D.Message(run.Response.Messages[i])}");
            }
        }

        W($"    caller's input list after the call: {run.InputCountAfter} message(s) (was 1); caller's ChatOptions after the call: {run.OptionsAfter}");
        if (spec.PrintEvents)
        {
            W("    event order:");
            int n = 1;
            foreach (string e in run.Log.Snapshot())
            {
                W($"      {n++,3}. {e}");
            }
        }
    }

    private static bool AssistantHasCalls(ChatResponse r, params string[] ids)
        => r.Messages.Any(m => m.Role == ChatRole.Assistant && ids.All(id => m.Contents.OfType<FunctionCallContent>().Any(c => c.CallId == id)));

    private static bool ToolHasResults(ChatResponse r, params string[] ids)
        => ids.All(id => r.Messages.Any(m => m.Role == ChatRole.Tool && m.Contents.OfType<FunctionResultContent>().Any(c => c.CallId == id)));

    private static bool UpdatesHaveCalls(List<ChatResponseUpdate> updates, params string[] ids)
        => ids.All(id => updates.Any(u => u.Contents.OfType<FunctionCallContent>().Any(c => c.CallId == id)));

    private static bool UpdatesHaveResults(List<ChatResponseUpdate> updates, params string[] ids)
        => ids.All(id => updates.Any(u => u.Role == ChatRole.Tool && u.Contents.OfType<FunctionResultContent>().Any(c => c.CallId == id)));

    private static string Ids(IEnumerable<string> ids) => "[" + string.Join(",", ids) + "]";

    // ------------------------------------------------------------------ versions and defaults

    private static void PrintVersions()
    {
        Section("VERSIONS", "assemblies actually loaded");
        W($"Runtime: {RuntimeInformation.FrameworkDescription}; app target framework: {AppContext.TargetFrameworkName}; OS: {RuntimeInformation.OSDescription}");
        foreach (Type t in new[] { typeof(FunctionInvokingChatClient), typeof(IChatClient), typeof(ChatClientAgent), typeof(AIAgent) })
        {
            Assembly asm = t.Assembly;
            string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            string? file = asm.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
            W($"{asm.GetName().Name}: assemblyVersion={asm.GetName().Version} fileVersion={file} informationalVersion={info}");
            W($"    loaded from {asm.Location}");
        }
    }

    private static void Defaults()
    {
        Section("DEFAULTS", "property defaults of a new FunctionInvokingChatClient and accepted values");
        var client = new FunctionInvokingChatClient(new ScriptedChatClient([], new EventLog()));
        W($"MaximumIterationsPerRequest={client.MaximumIterationsPerRequest} MaximumConsecutiveErrorsPerRequest={client.MaximumConsecutiveErrorsPerRequest} AllowConcurrentInvocation={client.AllowConcurrentInvocation} IncludeDetailedErrors={client.IncludeDetailedErrors} TerminateOnUnknownCalls={client.TerminateOnUnknownCalls} FunctionInvoker is null: {client.FunctionInvoker is null} AdditionalTools is null: {client.AdditionalTools is null}");
        foreach (int value in new[] { 1, 0, -1 })
        {
            try
            {
                client.MaximumIterationsPerRequest = value;
                W($"MaximumIterationsPerRequest = {value}: accepted (now {client.MaximumIterationsPerRequest})");
            }
            catch (Exception ex)
            {
                W($"MaximumIterationsPerRequest = {value}: REJECTED with {ex.GetType().Name}: {ex.Message.ReplaceLineEndings(" ")}");
            }
        }

        foreach (int value in new[] { 0, -1 })
        {
            try
            {
                client.MaximumConsecutiveErrorsPerRequest = value;
                W($"MaximumConsecutiveErrorsPerRequest = {value}: accepted (now {client.MaximumConsecutiveErrorsPerRequest})");
            }
            catch (Exception ex)
            {
                W($"MaximumConsecutiveErrorsPerRequest = {value}: REJECTED with {ex.GetType().Name}: {ex.Message.ReplaceLineEndings(" ")}");
            }
        }
    }

    // ------------------------------------------------------------------ B1

    private static async Task B1Async()
    {
        Section("B1", "Terminate = true on the LAST call of a response (FunctionCallIndex == FunctionCount - 1)");
        foreach (string variant in new[] { "two-calls", "single-call" })
        {
            string[] ids = variant == "two-calls" ? ["c1", "c2"] : ["c1"];
            var spec = new FiccSpec
            {
                Id = "B1-" + variant,
                Title = variant == "two-calls"
                    ? "response 1 = Text + FunctionCall c1(toolA) + FunctionCall c2(toolB); response 2 scripted but should not be requested"
                    : "response 1 = FunctionCall c1(toolA) only; response 2 scripted but should not be requested",
                Script = () => variant == "two-calls"
                    ?
                    [
                        Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), new TextContent("I will call tools."), Call("c1", "toolA", ("x", 1)), Call("c2", "toolB", ("s", "two"))),
                        TextTurn("resp-2", "SECOND MODEL RESPONSE"),
                    ]
                    :
                    [
                        Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("c1", "toolA", ("x", 1))),
                        TextTurn("resp-2", "SECOND MODEL RESPONSE"),
                    ],
                TerminateWhen = Last,
                PrintEvents = true,
            };

            foreach (var mode in s_modes)
            {
                FiccRun run = await RunFiccAsync(mode, spec);
                string id = $"{spec.Id}/{mode.Name}";
                ChatResponse r = run.Response!;
                int expectedExecutions = ids.Length;
                Checks.Record(id, $"inner client called exactly once (count={run.Inner.CallCount})", run.Inner.CallCount == 1);
                Checks.Record(id, $"every call of the response was executed (toolA={run.Tools.A}, toolB={run.Tools.B})", run.Tools.A + run.Tools.B == expectedExecutions);
                Checks.Record(id, $"what is returned has an assistant message holding FunctionCallContent {Ids(ids)}", AssistantHasCalls(r, ids));
                Checks.Record(id, $"what is returned has tool message(s) holding FunctionResultContent {Ids(ids)}", ToolHasResults(r, ids));
                Checks.Record(id, $"message roles in order = {Ids(r.Messages.Select(m => m.Role.Value))}", r.Messages.Count == 2 && r.Messages[0].Role == ChatRole.Assistant && r.Messages[1].Role == ChatRole.Tool);
                if (run.Updates is not null)
                {
                    Checks.Record(id, "the raw streamed updates carry the FunctionCallContent items", UpdatesHaveCalls(run.Updates, ids));
                    Checks.Record(id, "the raw streamed updates carry tool-role update(s) with the FunctionResultContent items", UpdatesHaveResults(run.Updates, ids));
                }
            }
        }
    }

    // ------------------------------------------------------------------ B2

    private static async Task B2Async()
    {
        Section("B2", "three calls requested, invoker sets Terminate on the FIRST (FunctionCallIndex == 0)");
        var spec = new FiccSpec
        {
            Id = "B2",
            Title = "response 1 = FunctionCall c1(toolA) + c2(toolB) + c3(toolC); Terminate on FunctionCallIndex 0",
            Script = () =>
            [
                Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("c1", "toolA", ("x", 1)), Call("c2", "toolB", ("s", "two")), Call("c3", "toolC")),
                TextTurn("resp-2", "SECOND MODEL RESPONSE"),
            ],
            TerminateWhen = c => c.FunctionCallIndex == 0,
            PrintEvents = true,
        };

        foreach (var mode in s_modes)
        {
            FiccRun run = await RunFiccAsync(mode, spec);
            string id = $"B2/{mode.Name}";
            List<string> callIds = run.CallContents.Select(c => c.CallId).ToList();
            List<string> resultIds = run.ResultContents.Select(c => c.CallId).ToList();
            Checks.Record(id, $"inner client called exactly once (count={run.Inner.CallCount})", run.Inner.CallCount == 1);
            Checks.Record(id, $"only the first call was executed (toolA={run.Tools.A}, toolB={run.Tools.B}, toolC={run.Tools.C})", run.Tools.A == 1 && run.Tools.B == 0 && run.Tools.C == 0);
            Checks.Record(id, $"all three were executed (toolA={run.Tools.A}, toolB={run.Tools.B}, toolC={run.Tools.C})", run.Tools.A == 1 && run.Tools.B == 1 && run.Tools.C == 1);
            Checks.Record(id, $"FunctionCallContent ids returned = {Ids(callIds)}; FunctionResultContent ids returned = {Ids(resultIds)}; calls WITHOUT a result = {Ids(callIds.Except(resultIds))}", callIds.Except(resultIds).Any());
        }
    }

    // ------------------------------------------------------------------ B5

    private static async Task B5Async()
    {
        Section("B5", "streaming: is any function invoked before the inner stream has ended?");

        static ScriptedTurn StreamedTurn()
        {
            const string ResponseId = "resp-1";
            const string MessageId = "msg-resp-1";
            ChatResponseUpdate U(params AIContent[] contents)
                => new(ChatRole.Assistant, contents.ToList()) { ResponseId = ResponseId, MessageId = MessageId, ModelId = "scripted-model" };

            var updates = new List<ChatResponseUpdate>
            {
                U(new TextContent("Let me ")),
                U(Call("c1", "toolA", ("x", 1))),
                U(new TextContent("check. ")),
                U(Call("c2", "toolB", ("s", "two"))),
                U(new TextContent("(last text of the stream)")),
                new()
                {
                    Role = ChatRole.Assistant,
                    ResponseId = ResponseId,
                    MessageId = MessageId,
                    FinishReason = ChatFinishReason.ToolCalls,
                    Contents = [new UsageContent(new UsageDetails { InputTokenCount = 10, OutputTokenCount = 5, TotalTokenCount = 15 })],
                },
            };
            return new ScriptedTurn { Response = new ChatResponse(new ChatMessage(ChatRole.Assistant, "unused")), Updates = updates };
        }

        var spec = new FiccSpec
        {
            Id = "B5",
            Title = "inner stream = Text, FunctionCall c1, Text, FunctionCall c2, Text, closing update (40 ms apart); Terminate on the last call",
            Script = () => [StreamedTurn(), TextTurn("resp-2", "SECOND MODEL RESPONSE")],
            TerminateWhen = Last,
            PrintEvents = true,
            Configure = _ => { },
        };

        foreach (var mode in s_modes.Where(m => m.Streaming))
        {
            // A longer gap between updates so that an eager invocation would be visible.
            var log = new EventLog();
            var tools = new ToolBox(log, spec.ToolDelay);
            var inner = new ScriptedChatClient(spec.Script(), log) { StreamDelay = TimeSpan.FromMilliseconds(40) };
            var run = new FiccRun { Mode = mode.Name, Concurrent = mode.Concurrent, Streaming = true, Log = log, Inner = inner, Tools = tools };
            FunctionInvokingChatClient client = CreateDesignClient(inner, mode.Concurrent, log, run.InvokerContexts, null, spec.TerminateWhen);
            var updates = new List<ChatResponseUpdate>();
            run.Updates = updates;
            var input = new List<ChatMessage> { new(ChatRole.User, "user question") };
            await foreach (ChatResponseUpdate u in client.GetStreamingResponseAsync(input, new ChatOptions { Tools = [tools.ToolA, tools.ToolB, tools.ToolC] }))
            {
                log.Add($"caller RECEIVED update #{updates.Count}: {D.Update(u)}");
                updates.Add(u);
            }

            run.Response = updates.ToChatResponse();
            run.InputCountAfter = input.Count;
            Print(run, spec);

            List<string> events = log.Snapshot();
            int firstInvoker = events.FindIndex(e => e.StartsWith("invoker ENTER", StringComparison.Ordinal));
            int streamEnd = events.FindIndex(e => e.StartsWith("inner#1 stream END", StringComparison.Ordinal));
            int iteratorDone = events.FindIndex(e => e.StartsWith("inner#1 stream iterator finished", StringComparison.Ordinal));
            int yieldsBeforeInvoker = events.Take(firstInvoker < 0 ? events.Count : firstInvoker).Count(e => e.StartsWith("inner#1 YIELD", StringComparison.Ordinal));
            int receivedBeforeInvoker = events.Take(firstInvoker < 0 ? events.Count : firstInvoker).Count(e => e.StartsWith("caller RECEIVED", StringComparison.Ordinal));
            string id = $"B5/{mode.Name}";
            W($"    positions (1-based): 'inner#1 stream END'={streamEnd + 1}, 'inner#1 stream iterator finished'={iteratorDone + 1}, first 'invoker ENTER'={firstInvoker + 1}; inner YIELDs before first invoker ENTER={yieldsBeforeInvoker} of 6; caller RECEIVED before first invoker ENTER={receivedBeforeInvoker}");
            Checks.Record(id, $"first 'invoker ENTER' (event {firstInvoker + 1}) comes after 'inner#1 stream END' (event {streamEnd + 1})", firstInvoker > streamEnd && streamEnd >= 0);
            Checks.Record(id, $"all 6 inner updates were yielded before any invoker call ({yieldsBeforeInvoker} of 6)", yieldsBeforeInvoker == 6);
            Checks.Record(id, $"inner client called exactly once (count={inner.CallCount})", inner.CallCount == 1);
        }
    }

    // ------------------------------------------------------------------ B6

    private static async Task B6Async()
    {
        Section("B6", "unknown function with TerminateOnUnknownCalls = false; and MaximumIterationsPerRequest = 1 without Terminate");

        var specs = new List<FiccSpec>
        {
            new()
            {
                Id = "B6a",
                Title = "tools=[toolA]; response 1 = FunctionCall u1(no_such_tool); response 2 = FunctionCall k2(toolA); response 3 = text; invoker rule = Terminate on last call",
                Tools = t => [t.ToolA],
                Script = () =>
                [
                    Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("u1", "no_such_tool", ("q", 1))),
                    Turn("resp-2", ChatFinishReason.ToolCalls, (20, 7), Call("k2", "toolA", ("x", 2))),
                    TextTurn("resp-3", "THIRD MODEL RESPONSE"),
                ],
                TerminateWhen = Last,
            },
            new()
            {
                Id = "B6b",
                Title = "tools=[toolA,toolB]; response 1 = FunctionCall k1(toolA); response 2 = FunctionCall k2(toolB); response 3 = text; invoker NEVER sets Terminate",
                Tools = t => [t.ToolA, t.ToolB],
                Script = () =>
                [
                    Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("k1", "toolA", ("x", 1))),
                    Turn("resp-2", ChatFinishReason.ToolCalls, (20, 7), Call("k2", "toolB", ("s", "two"))),
                    TextTurn("resp-3", "THIRD MODEL RESPONSE"),
                ],
                TerminateWhen = _ => false,
            },
            new()
            {
                Id = "B6c",
                Title = "tools=[toolA]; response 1 = FunctionCall k1(toolA) + u2(no_such_tool) [unknown is LAST]; response 2 = text; invoker rule = Terminate on last call",
                Tools = t => [t.ToolA],
                Script = () =>
                [
                    Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("k1", "toolA", ("x", 1)), Call("u2", "no_such_tool", ("q", 1))),
                    TextTurn("resp-2", "SECOND MODEL RESPONSE"),
                    TextTurn("resp-3", "THIRD MODEL RESPONSE"),
                ],
                TerminateWhen = Last,
            },
            new()
            {
                Id = "B6d",
                Title = "tools=[toolA]; response 1 = FunctionCall u1(no_such_tool) + k2(toolA) [unknown is FIRST]; response 2 = text; invoker rule = Terminate on last call",
                Tools = t => [t.ToolA],
                Script = () =>
                [
                    Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("u1", "no_such_tool", ("q", 1)), Call("k2", "toolA", ("x", 2))),
                    TextTurn("resp-2", "SECOND MODEL RESPONSE"),
                    TextTurn("resp-3", "THIRD MODEL RESPONSE"),
                ],
                TerminateWhen = Last,
            },
            new()
            {
                Id = "B6e",
                Title = "(contrast) TerminateOnUnknownCalls = TRUE; tools=[toolA]; response 1 = FunctionCall k1(toolA) + u2(no_such_tool); response 2 = text; invoker rule = Terminate on last call",
                Tools = t => [t.ToolA],
                Script = () =>
                [
                    Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("k1", "toolA", ("x", 1)), Call("u2", "no_such_tool", ("q", 1))),
                    TextTurn("resp-2", "SECOND MODEL RESPONSE"),
                ],
                TerminateWhen = Last,
                Configure = c => c.TerminateOnUnknownCalls = true,
            },
            new()
            {
                Id = "B6f",
                Title = "as B6b (no Terminate) but the caller's ChatOptions has ToolMode = RequireAny and AllowMultipleToolCalls = true: what does the second inner call get?",
                Tools = t => [t.ToolA, t.ToolB],
                Script = () =>
                [
                    Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("k1", "toolA", ("x", 1))),
                    TextTurn("resp-2", "SECOND MODEL RESPONSE"),
                    TextTurn("resp-3", "THIRD MODEL RESPONSE"),
                ],
                TerminateWhen = _ => false,
                ConfigureOptions = o =>
                {
                    o.ToolMode = ChatToolMode.RequireAny;
                    o.AllowMultipleToolCalls = true;
                },
            },
        };

        foreach (FiccSpec spec in specs)
        {
            foreach (var mode in s_modes)
            {
                FiccRun run = await RunFiccAsync(mode, spec);
                string id = $"{spec.Id}/{mode.Name}";
                List<string> callIds = run.CallContents.Select(c => c.CallId).ToList();
                List<string> resultIds = run.ResultContents.Select(c => c.CallId).ToList();
                bool invokerSawUnknown = run.InvokerContexts.Any(s => s.Contains("no_such_tool", StringComparison.Ordinal));
                FunctionResultContent? unknownResult = run.ResultContents.FirstOrDefault(c => c.CallId is "u1" or "u2");
                switch (spec.Id)
                {
                    case "B6a":
                        Checks.Record(id, "custom invoker was called for the unknown function", invokerSawUnknown);
                        Checks.Record(id, $"a FunctionResultContent was produced for the unknown call: {(unknownResult is null ? "none" : D.Content(unknownResult))}", unknownResult is not null);
                        Checks.Record(id, $"inner client was called a second time (count={run.Inner.CallCount})", run.Inner.CallCount == 2);
                        Checks.Record(id, $"the second response's call k2 was executed (toolA={run.Tools.A})", run.Tools.A > 0);
                        Checks.Record(id, $"the second response's call k2 is returned WITHOUT a result (calls={Ids(callIds)}, results={Ids(resultIds)})", callIds.Contains("k2") && !resultIds.Contains("k2"));
                        break;
                    case "B6b":
                        Checks.Record(id, $"inner client was called a second time (count={run.Inner.CallCount})", run.Inner.CallCount == 2);
                        Checks.Record(id, $"first response's call executed, second response's call NOT executed (toolA={run.Tools.A}, toolB={run.Tools.B})", run.Tools.A == 1 && run.Tools.B == 0);
                        Checks.Record(id, $"the second response's call k2 is returned WITHOUT a result (calls={Ids(callIds)}, results={Ids(resultIds)})", callIds.Contains("k2") && !resultIds.Contains("k2"));
                        break;
                    case "B6c":
                        Checks.Record(id, "custom invoker was called for the unknown function", invokerSawUnknown);
                        Checks.Record(id, $"with the unknown call LAST, the 'Terminate on last call' rule never fired and the inner client was called again (count={run.Inner.CallCount})", run.Inner.CallCount == 2);
                        break;
                    case "B6d":
                        Checks.Record(id, "custom invoker was called for the unknown function", invokerSawUnknown);
                        Checks.Record(id, $"with the unknown call FIRST, the rule fired on k2 and the inner client was called once (count={run.Inner.CallCount})", run.Inner.CallCount == 1);
                        Checks.Record(id, $"a FunctionResultContent was produced for the unknown call: {(unknownResult is null ? "none" : D.Content(unknownResult))}", unknownResult is not null);
                        break;
                    case "B6e":
                        Checks.Record(id, $"(TerminateOnUnknownCalls=true) inner called once (count={run.Inner.CallCount}); toolA executions={run.Tools.A}; results={Ids(resultIds)}", run.Inner.CallCount == 1);
                        break;
                    case "B6f":
                        Checks.Record(id, $"second inner call options: {(run.Inner.Calls.Count > 1 ? run.Inner.Calls[1].Options : "n/a")} | caller's options afterwards: {run.OptionsAfter}", run.Inner.CallCount == 2);
                        break;
                }
            }
        }
    }

    // ------------------------------------------------------------------ B7

    private static async Task B7Async()
    {
        Section("B7", "FunctionInvocationContext values seen by the custom invoker");
        var spec = new FiccSpec
        {
            Id = "B7",
            Title = "response 1 = FunctionCall c1(toolA) + c2(toolB) + c3(toolP); functionInvocationServices passed to the constructor; invoker sets Arguments.Context for toolP; Terminate on the last call",
            Tools = t => [t.ToolA, t.ToolB, t.ToolP],
            Script = () =>
            [
                Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), new TextContent("calling"), Call("c1", "toolA", ("x", 1)), Call("c2", "toolB", ("s", "two")), Call("c3", "toolP")),
                TextTurn("resp-2", "SECOND MODEL RESPONSE"),
            ],
            TerminateWhen = Last,
            Services = new MarkerServices(),
            BeforeInvoke = ctx =>
            {
                if (ctx.CallContent.Name == "toolP")
                {
                    ctx.Arguments.Context ??= new Dictionary<object, object?>();
                    ctx.Arguments.Context["set-by-invoker"] = ctx.CallContent.CallId;
                }
            },
            PrintInvokerMessages = true,
            PrintEvents = true,
        };

        foreach (var mode in s_modes)
        {
            FiccRun run = await RunFiccAsync(mode, spec);
            FunctionResultContent? p = run.ResultContents.FirstOrDefault(c => c.CallId == "c3");
            W($"    toolP result: {(p is null ? "none" : D.Value(p.Result))}");
        }

        Section("B7-noservices", "same, but no functionInvocationServices given to the constructor");
        var noServices = new FiccSpec
        {
            Id = "B7-noservices",
            Title = "response 1 = FunctionCall c1(toolA) + c3(toolP); no services; Terminate on the last call",
            Tools = t => [t.ToolA, t.ToolP],
            Script = () =>
            [
                Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("c1", "toolA", ("x", 1)), Call("c3", "toolP")),
                TextTurn("resp-2", "SECOND MODEL RESPONSE"),
            ],
            TerminateWhen = Last,
        };
        foreach (var mode in s_modes.Where(m => !m.Streaming))
        {
            FiccRun run = await RunFiccAsync(mode, noServices);
            FunctionResultContent? p = run.ResultContents.FirstOrDefault(c => c.CallId == "c3");
            W($"    toolP result: {(p is null ? "none" : D.Value(p.Result))}");
        }

        Section("B7-iterations", "(extra) MaximumIterationsPerRequest = 3 to show how Iteration counts");
        var iterations = new FiccSpec
        {
            Id = "B7-iterations",
            Title = "MaximumIterationsPerRequest=3; response 1 = c1(toolA)+c2(toolB); response 2 = c3(toolC); response 3 = text; no Terminate",
            Script = () =>
            [
                Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("c1", "toolA", ("x", 1)), Call("c2", "toolB", ("s", "two"))),
                Turn("resp-2", ChatFinishReason.ToolCalls, (20, 7), Call("c3", "toolC")),
                TextTurn("resp-3", "THIRD MODEL RESPONSE"),
            ],
            Configure = c => c.MaximumIterationsPerRequest = 3,
        };
        foreach (var mode in s_modes.Where(m => !m.Concurrent))
        {
            await RunFiccAsync(mode, iterations);
        }
    }

    // ------------------------------------------------------------------ B8

    private static async Task B8Async()
    {
        Section("B8", "invoker returns a value and sets Terminate: is that value the FunctionResultContent.Result?");
        var custom = new CustomResult("payload", 42);
        var cases = new (string Label, Func<FunctionInvocationContext, object?>? Make)[]
        {
            ("string", _ => "INVOKER-STRING"),
            ("custom record instance", _ => custom),
            ("boxed int", _ => 12345),
            ("null", _ => null),
            ("JsonElement", _ => JsonDocument.Parse("{\"k\":1}").RootElement),
            ("TextContent instance", _ => new TextContent("text-content-result")),
            ("FunctionResultContent with the same callId", c => new FunctionResultContent(c.CallContent.CallId, "inner-frc-result")),
            ("FunctionResultContent with another callId", _ => new FunctionResultContent("some-other-id", "inner-frc-result")),
            ("(contrast) invoker passes through to context.Function.InvokeAsync", null),
        };

        foreach (var mode in s_modes.Where(m => !m.Concurrent))
        {
            W($"--- [B8] single call c1(toolA); mode={mode.Name}");
            foreach ((string label, Func<FunctionInvocationContext, object?>? make) in cases)
            {
                object? returned = null;
                var spec = new FiccSpec
                {
                    Id = "B8",
                    Title = label,
                    Quiet = true,
                    Script = () =>
                    [
                        Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("c1", "toolA", ("x", 1))),
                        TextTurn("resp-2", "SECOND MODEL RESPONSE"),
                    ],
                    TerminateWhen = Last,
                    Invoke = make is null
                        ? null
                        : (ctx, _) =>
                        {
                            returned = make(ctx);
                            return new ValueTask<object?>(returned);
                        },
                };
                FiccRun run = await RunFiccAsync(mode, spec);
                List<FunctionResultContent> results = run.ResultContents;
                string described = string.Join(" ; ", results.Select(D.Content));
                bool same = results.Count == 1 && (make is not null) && (returned is null ? results[0].Result is null : ReferenceEquals(results[0].Result, returned));
                bool resultContentItselfIsReturned = results.Count == 1 && ReferenceEquals(results[0], returned);
                W($"    invoker returned {label}: innerCalls={run.Inner.CallCount} toolA executions={run.Tools.A} resultContents={results.Count} -> {described}");
                W($"        ReferenceEquals(FunctionResultContent.Result, returned value)={same}; the returned object itself IS the FunctionResultContent in the tool message: {resultContentItselfIsReturned}{(run.Error is null ? "" : " EXCEPTION " + run.Error.GetType().Name + ": " + run.Error.Message)}");
                if (make is not null)
                {
                    Checks.Record($"B8/{mode.Name}", $"invoker returned {label}: FunctionResultContent.Result is that very value (same reference / null){(resultContentItselfIsReturned ? " [NOTE: the returned FunctionResultContent object itself was used as the result content]" : "")}", same);
                }
            }
        }

        var returnedByCall = new Dictionary<string, object>();
        var twoCalls = new FiccSpec
        {
            Id = "B8-two-calls",
            Title = "response 1 = c1(toolA) + c2(toolB); invoker returns a new CustomResult per call and sets Terminate on the last",
            Quiet = true,
            Script = () =>
            [
                Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("c1", "toolA", ("x", 1)), Call("c2", "toolB", ("s", "two"))),
                TextTurn("resp-2", "SECOND MODEL RESPONSE"),
            ],
            TerminateWhen = Last,
            Invoke = (ctx, _) =>
            {
                object value = new CustomResult(ctx.CallContent.CallId, ctx.FunctionCallIndex);
                lock (returnedByCall)
                {
                    returnedByCall[ctx.CallContent.CallId] = value;
                }

                return new ValueTask<object?>(value);
            },
        };
        foreach (var mode in s_modes)
        {
            returnedByCall.Clear();
            FiccRun run = await RunFiccAsync(mode, twoCalls);
            List<FunctionResultContent> results = run.ResultContents;
            bool allSame = results.Count == 2 && results.All(r => returnedByCall.TryGetValue(r.CallId, out object? v) && ReferenceEquals(v, r.Result));
            W($"--- [B8-two-calls] mode={mode.Name}: innerCalls={run.Inner.CallCount} toolA={run.Tools.A} toolB={run.Tools.B} results: {string.Join(" ; ", results.Select(D.Content))}");
            Checks.Record($"B8-two-calls/{mode.Name}", "each FunctionResultContent.Result is the very object the invoker returned for that call id", allSame);
        }
    }

    // ------------------------------------------------------------------ E (extra)

    private static async Task ExceptionsAsync()
    {
        Section("E", "(extra) an exception leaving the custom invoker after it set Terminate = true");
        var specs = new List<FiccSpec>
        {
            new()
            {
                Id = "E1",
                Title = "invoker sets Terminate=true then throws InvalidOperationException; default MaximumConsecutiveErrorsPerRequest; response 2 = FunctionCall c2(toolA); response 3 = text",
                Script = () =>
                [
                    Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("c1", "toolA", ("x", 1))),
                    Turn("resp-2", ChatFinishReason.ToolCalls, (20, 7), Call("c2", "toolA", ("x", 2))),
                    TextTurn("resp-3", "THIRD MODEL RESPONSE"),
                ],
                Invoke = (ctx, _) =>
                {
                    ctx.Terminate = true;
                    throw new InvalidOperationException("boom from invoker (secret detail)");
                },
            },
            new()
            {
                Id = "E2",
                Title = "same as E1 but MaximumConsecutiveErrorsPerRequest = 0",
                Script = () =>
                [
                    Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("c1", "toolA", ("x", 1))),
                    Turn("resp-2", ChatFinishReason.ToolCalls, (20, 7), Call("c2", "toolA", ("x", 2))),
                    TextTurn("resp-3", "THIRD MODEL RESPONSE"),
                ],
                Invoke = (ctx, _) =>
                {
                    ctx.Terminate = true;
                    throw new InvalidOperationException("boom from invoker (secret detail)");
                },
                Configure = c => c.MaximumConsecutiveErrorsPerRequest = 0,
            },
            new()
            {
                Id = "E3",
                Title = "two calls c1(toolA)+c2(toolB); the invoker throws on c1 only and sets Terminate on the last call (c2)",
                Script = () =>
                [
                    Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("c1", "toolA", ("x", 1)), Call("c2", "toolB", ("s", "two"))),
                    TextTurn("resp-2", "SECOND MODEL RESPONSE"),
                ],
                Invoke = async (ctx, ct) =>
                {
                    if (ctx.CallContent.CallId == "c1")
                    {
                        throw new InvalidOperationException("boom from invoker (secret detail)");
                    }

                    return await ctx.Function.InvokeAsync(ctx.Arguments, ct);
                },
                TerminateWhen = Last,
            },
            new()
            {
                Id = "E4",
                Title = "single call c1(toolA); the invoker throws BEFORE it reaches its 'set Terminate' line (Terminate never set); response 2 = FunctionCall c2(toolA); response 3 = text",
                Script = () =>
                [
                    Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("c1", "toolA", ("x", 1))),
                    Turn("resp-2", ChatFinishReason.ToolCalls, (20, 7), Call("c2", "toolA", ("x", 2))),
                    TextTurn("resp-3", "THIRD MODEL RESPONSE"),
                ],
                Invoke = (_, _) => throw new InvalidOperationException("boom from invoker (secret detail)"),
                TerminateWhen = Last,
            },
            new()
            {
                Id = "E5",
                Title = "two calls c1(toolA)+c2(toolB); c1 runs normally; on the LAST call c2 the invoker throws before setting Terminate; response 2 = text",
                Script = () =>
                [
                    Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("c1", "toolA", ("x", 1)), Call("c2", "toolB", ("s", "two"))),
                    TextTurn("resp-2", "SECOND MODEL RESPONSE"),
                    TextTurn("resp-3", "THIRD MODEL RESPONSE"),
                ],
                Invoke = async (ctx, ct) =>
                {
                    if (ctx.CallContent.CallId == "c2")
                    {
                        throw new InvalidOperationException("boom from invoker (secret detail)");
                    }

                    return await ctx.Function.InvokeAsync(ctx.Arguments, ct);
                },
                TerminateWhen = Last,
            },
        };

        foreach (FiccSpec spec in specs)
        {
            foreach (var mode in s_modes)
            {
                FiccRun run = await RunFiccAsync(mode, spec);
                string id = $"{spec.Id}/{mode.Name}";
                switch (spec.Id)
                {
                    case "E4":
                    case "E5":
                        Checks.Record(id, $"the invoker threw without setting Terminate: the inner client was called a second time (count={run.Inner.CallCount}); exception reached the caller: {run.Error is not null}", run.Inner.CallCount == 2);
                        break;
                    case "E1":
                        Checks.Record(id, $"Terminate set before the throw was still honoured: inner client called once (count={run.Inner.CallCount}); exception reached the caller: {run.Error is not null}", run.Inner.CallCount == 1);
                        break;
                    case "E2":
                        Checks.Record(id, $"with MaximumConsecutiveErrorsPerRequest=0 the exception reached the caller ({run.Error?.GetType().Name ?? "no exception"}); inner calls={run.Inner.CallCount}", run.Error is not null);
                        break;
                    case "E3":
                        Checks.Record(id, $"an exception on c1 did not stop c2 from terminating the request: inner calls={run.Inner.CallCount}, toolB executions={run.Tools.B}", run.Inner.CallCount == 1);
                        break;
                }
            }
        }
    }

    // ------------------------------------------------------------------ agent helpers

    private sealed record AgentResult(AgentResponse? Response, List<AgentResponseUpdate>? Updates, Exception? Error);

    /// <summary>
    /// message == null  -> AIAgent.RunAsync(AgentSession? session, AgentRunOptions? options, CancellationToken) / RunStreamingAsync(same)
    /// message != null  -> AIAgent.RunAsync(string message, AgentSession? session, AgentRunOptions? options, CancellationToken) / RunStreamingAsync(same)
    /// </summary>
    private static async Task<AgentResult> RunAgentAsync(AIAgent agent, string? message, AgentSession session, bool streaming, EventLog log)
    {
        try
        {
            if (!streaming)
            {
                AgentResponse response = message is null
                    ? await agent.RunAsync(session: session, options: null, cancellationToken: CancellationToken.None)
                    : await agent.RunAsync(message: message, session: session, options: null, cancellationToken: CancellationToken.None);
                return new AgentResult(response, null, null);
            }

            var updates = new List<AgentResponseUpdate>();
            IAsyncEnumerable<AgentResponseUpdate> stream = message is null
                ? agent.RunStreamingAsync(session: session, options: null, cancellationToken: CancellationToken.None)
                : agent.RunStreamingAsync(message: message, session: session, options: null, cancellationToken: CancellationToken.None);
            await foreach (AgentResponseUpdate u in stream)
            {
                log.Add($"agent caller RECEIVED update #{updates.Count}: {D.AgentUpdate(u)}");
                updates.Add(u);
            }

            return new AgentResult(updates.ToAgentResponse(), updates, null);
        }
        catch (Exception ex)
        {
            return new AgentResult(null, null, ex);
        }
    }

    private static void PrintAgentResult(string label, AgentResult result)
    {
        if (result.Error is not null)
        {
            W($"    {label}: EXCEPTION {result.Error.GetType().FullName}: {result.Error.Message.ReplaceLineEndings(" ")}");
            return;
        }

        if (result.Updates is not null)
        {
            W($"    {label}: {result.Updates.Count} streamed AgentResponseUpdate(s)");
            for (int i = 0; i < result.Updates.Count; i++)
            {
                W($"      #{i} {D.AgentUpdate(result.Updates[i])}");
            }
        }

        AgentResponse r = result.Response!;
        W($"    {label}: {(result.Updates is null ? "AgentResponse" : "updates composed with ToAgentResponse()")}: {D.AgentResponseHeader(r)}");
        for (int i = 0; i < r.Messages.Count; i++)
        {
            W($"      [{i}] {D.Message(r.Messages[i])}");
        }
    }

    private static void PrintInnerCalls(ScriptedChatClient inner, int fromNumber = 1)
    {
        foreach (InnerCall c in inner.Calls.Where(c => c.Number >= fromNumber))
        {
            W($"      inner#{c.Number} ({(c.Streaming ? "streaming" : "non-streaming")}) {c.Options}");
            for (int i = 0; i < c.Messages.Count; i++)
            {
                W($"        received[{i}] {c.Messages[i]}");
            }
        }
    }

    private static void PrintEvents(EventLog log, int from = 0)
    {
        List<string> events = log.Snapshot();
        for (int i = from; i < events.Count; i++)
        {
            W($"      {i + 1,3}. {events[i]}");
        }
    }

    // ------------------------------------------------------------------ B3

    private static async Task B3Async()
    {
        Section("B3", "ChatClientAgent over a client that is NOT a FunctionInvokingChatClient: UseProvidedChatClientAsIs = true vs default");
        foreach (bool asIs in new[] { true, false })
        {
            foreach (bool streaming in new[] { false, true })
            {
                var log = new EventLog();
                var tools = new ToolBox(log, TimeSpan.Zero);
                var inner = new ScriptedChatClient(
                [
                    Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("c1", "toolA", ("x", 1))),
                    TextTurn("resp-2", "final answer after the tool"),
                ], log);
                var agent = new ChatClientAgent(inner, new ChatClientAgentOptions
                {
                    Name = "probe-agent",
                    UseProvidedChatClientAsIs = asIs,
                    ChatOptions = new ChatOptions { Tools = [tools.ToolA] },
                });

                string call = streaming ? "RunStreamingAsync(string, session, options, ct)" : "RunAsync(string, session, options, ct)";
                W($"--- [B3] UseProvidedChatClientAsIs={asIs} | {call}");
                W($"    agent.ChatClient pipeline (outermost first): {D.Pipeline(agent.ChatClient)}");
                W($"    ReferenceEquals(agent.ChatClient, scripted client)={ReferenceEquals(agent.ChatClient, inner)}; agent.ChatClient.GetService<FunctionInvokingChatClient>() is null: {agent.ChatClient.GetService<FunctionInvokingChatClient>() is null}; agent.ChatHistoryProvider type: {agent.ChatHistoryProvider?.GetType().Name ?? "null"}");
                AgentSession session = await agent.CreateSessionAsync();
                AgentResult result = await RunAgentAsync(agent, "hello", session, streaming, log);
                PrintAgentResult("result", result);
                W($"    inner-client call count: {inner.CallCount}; toolA executions: {tools.A}");
                PrintInnerCalls(inner);

                string id = $"B3/asIs={asIs}/{(streaming ? "RunStreamingAsync" : "RunAsync")}";
                List<ChatMessage> messages = result.Response?.Messages.ToList() ?? [];
                bool hasCall = messages.Any(m => m.Contents.OfType<FunctionCallContent>().Any(c => c.CallId == "c1"));
                bool hasResult = messages.Any(m => m.Contents.OfType<FunctionResultContent>().Any(c => c.CallId == "c1"));
                if (asIs)
                {
                    Checks.Record(id, $"tool never executed (toolA={tools.A}), inner called once (count={inner.CallCount}), response holds FunctionCallContent c1 ({hasCall}) and no FunctionResultContent ({!hasResult})", tools.A == 0 && inner.CallCount == 1 && hasCall && !hasResult);
                    Checks.Record(id, "no FunctionInvokingChatClient in the agent's pipeline", agent.ChatClient.GetService<FunctionInvokingChatClient>() is null);
                }
                else
                {
                    Checks.Record(id, $"default: tool executed (toolA={tools.A}), inner called twice (count={inner.CallCount}), response holds call ({hasCall}) and result ({hasResult})", tools.A == 1 && inner.CallCount == 2 && hasCall && hasResult);
                    Checks.Record(id, "default: a FunctionInvokingChatClient is in the agent's pipeline", agent.ChatClient.GetService<FunctionInvokingChatClient>() is not null);
                }
            }
        }

        // What the default pipeline does when the provided client already IS the design's function-invoking client.
        {
            var log = new EventLog();
            var tools = new ToolBox(log, TimeSpan.Zero);
            var inner = new ScriptedChatClient([TextTurn("resp-1", "text")], log);
            FunctionInvokingChatClient design = CreateDesignClient(inner, false, log, [], null, Last);
            var asIsAgent = new ChatClientAgent(design, new ChatClientAgentOptions { Name = "probe-agent", UseProvidedChatClientAsIs = true, ChatOptions = new ChatOptions { Tools = [tools.ToolA] } });
            var defaultAgent = new ChatClientAgent(design, new ChatClientAgentOptions { Name = "probe-agent", UseProvidedChatClientAsIs = false, ChatOptions = new ChatOptions { Tools = [tools.ToolA] } });
            W("--- [B3-pipelines] provided client = the design's FunctionInvokingChatClient over the scripted client");
            W($"    UseProvidedChatClientAsIs=true : {D.Pipeline(asIsAgent.ChatClient)} ; ReferenceEquals(agent.ChatClient, provided)={ReferenceEquals(asIsAgent.ChatClient, design)} ; GetService<FunctionInvokingChatClient>() is the provided one: {ReferenceEquals(asIsAgent.ChatClient.GetService<FunctionInvokingChatClient>(), design)}");
            W($"    UseProvidedChatClientAsIs=false: {D.Pipeline(defaultAgent.ChatClient)} ; ReferenceEquals(agent.ChatClient, provided)={ReferenceEquals(defaultAgent.ChatClient, design)} ; GetService<FunctionInvokingChatClient>() is the provided one: {ReferenceEquals(defaultAgent.ChatClient.GetService<FunctionInvokingChatClient>(), design)}");
        }
    }

    // ------------------------------------------------------------------ B4

    private static List<ChatMessage> SeedHistory() =>
    [
        new ChatMessage(ChatRole.User, "What does tool A say for 7?"),
        new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("h-c1", "toolA", new Dictionary<string, object?> { ["x"] = 7 })]) { MessageId = "msg-h-assistant" },
        new ChatMessage(ChatRole.Tool, [new FunctionResultContent("h-c1", "A(7)")]),
    ];

    private static async Task B4Async()
    {
        Section("B4", "RunAsync with NO new message on a session whose history ends with assistant function call + tool result");

        var variants = new (string Pipeline, string History, string CallKind)[]
        {
            ("design-FICC-as-is", "custom-provider", "AIAgent.RunAsync"),
            ("design-FICC-as-is", "custom-provider", "ChatClientAgent.RunAsync"),
            ("design-FICC-as-is", "custom-provider", "AIAgent.RunStreamingAsync"),
            ("design-FICC-as-is", "in-memory-default", "AIAgent.RunAsync"),
            ("design-FICC-as-is", "in-memory-default", "AIAgent.RunStreamingAsync"),
            ("raw-scripted-as-is", "custom-provider", "AIAgent.RunAsync"),
            ("raw-scripted-default-pipeline", "custom-provider", "AIAgent.RunAsync"),
        };

        foreach ((string pipeline, string history, string callKind) in variants)
        {
            var log = new EventLog();
            var tools = new ToolBox(log, TimeSpan.Zero);
            var inner = new ScriptedChatClient(
            [
                TextTurn("resp-1", "Tool A says A(7)."),
                TextTurn("resp-2", "SECOND MODEL RESPONSE"),
            ], log);
            var contexts = new List<string>();
            IChatClient provided = pipeline == "design-FICC-as-is" ? CreateDesignClient(inner, false, log, contexts, null, Last) : inner;
            RecordingHistoryProvider? provider = history == "custom-provider" ? new RecordingHistoryProvider(log, SeedHistory()) : null;
            var agent = new ChatClientAgent(provided, new ChatClientAgentOptions
            {
                Name = "probe-agent",
                UseProvidedChatClientAsIs = pipeline != "raw-scripted-default-pipeline",
                ChatOptions = new ChatOptions { Instructions = "SYSTEM-INSTRUCTIONS", Tools = [tools.ToolA] },
                ChatHistoryProvider = provider,
            });
            AgentSession session = await agent.CreateSessionAsync();
            if (provider is null)
            {
                session.SetInMemoryChatHistory(SeedHistory());
            }

            W($"--- [B4] pipeline={pipeline} ({D.Pipeline(agent.ChatClient)}) | history={history} (agent.ChatHistoryProvider={agent.ChatHistoryProvider?.GetType().Name ?? "null"}) | call={callKind}");
            AgentResult result;
            string overload;
            try
            {
                switch (callKind)
                {
                    case "ChatClientAgent.RunAsync":
                        overload = "ChatClientAgent.RunAsync(AgentSession? session, ChatClientAgentRunOptions? options, CancellationToken cancellationToken)";
                        result = new AgentResult(await agent.RunAsync(session, (ChatClientAgentRunOptions?)null, CancellationToken.None), null, null);
                        break;
                    case "AIAgent.RunStreamingAsync":
                        overload = "AIAgent.RunStreamingAsync(AgentSession? session, AgentRunOptions? options, CancellationToken cancellationToken)";
                        result = await RunAgentAsync(agent, null, session, streaming: true, log);
                        break;
                    default:
                        overload = "AIAgent.RunAsync(AgentSession? session, AgentRunOptions? options, CancellationToken cancellationToken)";
                        result = await RunAgentAsync(agent, null, session, streaming: false, log);
                        break;
                }
            }
            catch (Exception ex)
            {
                overload = callKind;
                result = new AgentResult(null, null, ex);
            }

            W($"    overload: {overload}");
            PrintAgentResult("result", result);
            W($"    inner-client call count: {inner.CallCount}; toolA executions: {tools.A}; custom invoker entered {contexts.Count} time(s)");
            PrintInnerCalls(inner);
            List<ChatMessage> stored = provider is not null
                ? provider.History
                : (session.TryGetInMemoryChatHistory(out List<ChatMessage>? inMemory) ? inMemory : []);
            W($"    history after the run ({stored.Count} message(s)):");
            for (int i = 0; i < stored.Count; i++)
            {
                W($"      [{i}] {D.Message(stored[i])}");
            }

            W("    event order:");
            PrintEvents(log);

            List<string> expected = SeedHistory().Select(D.Message).ToList();
            IReadOnlyList<string> received = inner.Calls.Count > 0 ? inner.Calls[0].Messages : [];
            string id = $"B4/{pipeline}/{history}/{callKind}";
            Checks.Record(id, $"the call was accepted (no exception) and the inner client was called once (count={inner.CallCount})", result.Error is null && inner.CallCount == 1);
            Checks.Record(id, $"inner client received exactly the 3 history messages (user, assistant function call, tool result), in order (received {received.Count})", received.SequenceEqual(expected));
        }
    }

    // ------------------------------------------------------------------ X1

    private static async Task X1Async()
    {
        Section("X1", "(extra) the whole design flow through ChatClientAgent: run 1 = user message -> one model call + its tool calls, ended by Terminate; run 2 = no new message");
        foreach (bool customProvider in new[] { true, false })
        {
            foreach (var mode in s_modes)
            {
                var log = new EventLog();
                var tools = new ToolBox(log, TimeSpan.FromMilliseconds(10));
                var inner = new ScriptedChatClient(
                [
                    Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), new TextContent("Calling tools."), Call("c1", "toolA", ("x", 1)), Call("c2", "toolB", ("s", "two"))),
                    TextTurn("resp-2", "All done."),
                    TextTurn("resp-3", "THIRD MODEL RESPONSE"),
                ], log);
                var contexts = new List<string>();
                FunctionInvokingChatClient design = CreateDesignClient(inner, mode.Concurrent, log, contexts, null, Last, services: new MarkerServices());
                RecordingHistoryProvider? provider = customProvider ? new RecordingHistoryProvider(log) : null;
                var agent = new ChatClientAgent(design, new ChatClientAgentOptions
                {
                    Name = "probe-agent",
                    UseProvidedChatClientAsIs = true,
                    ChatOptions = new ChatOptions { Instructions = "SYSTEM-INSTRUCTIONS", Tools = [tools.ToolA, tools.ToolB] },
                    ChatHistoryProvider = provider,
                });
                AgentSession session = await agent.CreateSessionAsync();
                string runKind = mode.Streaming ? "RunStreamingAsync" : "RunAsync";
                W($"--- [X1] {(mode.Concurrent ? "concurrent" : "serial")} / agent.{runKind} | history={(customProvider ? "custom ChatHistoryProvider" : "default (" + (agent.ChatHistoryProvider?.GetType().Name ?? "null") + ")")} | pipeline={D.Pipeline(agent.ChatClient)}");

                List<ChatMessage> Stored() => provider is not null
                    ? provider.History
                    : (session.TryGetInMemoryChatHistory(out List<ChatMessage>? inMemory) ? inMemory : []);

                AgentResult run1 = await RunAgentAsync(agent, "please do the work", session, mode.Streaming, log);
                PrintAgentResult("run 1 (with user message)", run1);
                int callsAfterRun1 = inner.CallCount;
                W($"    after run 1: inner-client call count={callsAfterRun1}; toolA={tools.A} toolB={tools.B}; custom invoker entered {contexts.Count} time(s)");
                foreach (string c in contexts)
                {
                    W($"      {c}");
                }

                PrintInnerCalls(inner);
                List<string> storedAfterRun1 = Stored().Select(D.Message).ToList();
                W($"    history after run 1 ({storedAfterRun1.Count} message(s)):");
                for (int i = 0; i < storedAfterRun1.Count; i++)
                {
                    W($"      [{i}] {storedAfterRun1[i]}");
                }

                AgentResult run2 = await RunAgentAsync(agent, null, session, mode.Streaming, log);
                PrintAgentResult("run 2 (no new message)", run2);
                W($"    after run 2: inner-client call count={inner.CallCount}; toolA={tools.A} toolB={tools.B}; custom invoker entered {contexts.Count} time(s)");
                PrintInnerCalls(inner, fromNumber: callsAfterRun1 + 1);
                List<string> storedAfterRun2 = Stored().Select(D.Message).ToList();
                W($"    history after run 2 ({storedAfterRun2.Count} message(s)):");
                for (int i = 0; i < storedAfterRun2.Count; i++)
                {
                    W($"      [{i}] {storedAfterRun2[i]}");
                }

                W("    event order:");
                PrintEvents(log);

                string id = $"X1/{(mode.Concurrent ? "concurrent" : "serial")}/{runKind}/{(customProvider ? "custom-provider" : "default-provider")}";
                List<ChatMessage> m1 = run1.Response?.Messages.ToList() ?? [];
                bool run1HasCalls = m1.Any(m => m.Role == ChatRole.Assistant && m.Contents.OfType<FunctionCallContent>().Count() == 2);
                bool run1HasResults = m1.Any(m => m.Role == ChatRole.Tool && m.Contents.OfType<FunctionResultContent>().Count() == 2);
                Checks.Record(id, $"run 1: one inner call (count={callsAfterRun1}), both tools executed, AgentResponse has the assistant call message ({run1HasCalls}) and the tool result message ({run1HasResults})", run1.Error is null && callsAfterRun1 == 1 && tools.A == 1 && tools.B == 1 && run1HasCalls && run1HasResults);
                Checks.Record(id, $"history after run 1 = user, assistant(calls), tool(results) ({storedAfterRun1.Count} messages)", storedAfterRun1.Count == 3 && storedAfterRun1[0].StartsWith("user", StringComparison.Ordinal) && storedAfterRun1[1].StartsWith("assistant", StringComparison.Ordinal) && storedAfterRun1[2].StartsWith("tool", StringComparison.Ordinal));
                IReadOnlyList<string> received2 = inner.Calls.Count > 1 ? inner.Calls[1].Messages : [];
                Checks.Record(id, $"run 2: accepted, exactly one more inner call (total={inner.CallCount}), and it received exactly the 3 stored messages", run2.Error is null && inner.CallCount == 2 && received2.SequenceEqual(storedAfterRun1));
            }
        }
    }

    // ------------------------------------------------------------------ X2

    private static async Task X2Async()
    {
        Section("X2", "(extra) session serialization after a Terminate-ended run: InformationalOnly and the result value through SerializeSessionAsync / DeserializeSessionAsync");
        foreach (string kind in new[] { "pass-through (AIFunctionFactory result)", "invoker returns a CustomResult record" })
        {
            var log = new EventLog();
            var tools = new ToolBox(log, TimeSpan.Zero);
            var inner = new ScriptedChatClient(
            [
                Turn("resp-1", ChatFinishReason.ToolCalls, (10, 5), Call("c1", "toolA", ("x", 1))),
                TextTurn("resp-2", "All done."),
            ], log);
            var contexts = new List<string>();
            FunctionInvokingChatClient design = CreateDesignClient(
                inner, false, log, contexts, null, Last,
                invoke: kind.StartsWith("pass", StringComparison.Ordinal) ? null : (_, _) => new ValueTask<object?>(new CustomResult("payload", 42)));
            var agent = new ChatClientAgent(design, new ChatClientAgentOptions
            {
                Name = "probe-agent",
                UseProvidedChatClientAsIs = true,
                ChatOptions = new ChatOptions { Tools = [tools.ToolA] },
            });
            AgentSession session = await agent.CreateSessionAsync();
            W($"--- [X2] {kind} | default history provider ({agent.ChatHistoryProvider?.GetType().Name ?? "null"})");
            AgentResult run1 = await RunAgentAsync(agent, "go", session, streaming: false, log);
            PrintAgentResult("run 1", run1);
            try
            {
                JsonElement saved = await agent.SerializeSessionAsync(session);
                string json = saved.GetRawText();
                W($"    SerializeSessionAsync: OK ({json.Length} chars): {json}");
                AgentSession restored = await agent.DeserializeSessionAsync(saved);
                List<ChatMessage> messages = restored.TryGetInMemoryChatHistory(out List<ChatMessage>? list) ? list : [];
                W($"    history in the deserialized session ({messages.Count} message(s)):");
                for (int i = 0; i < messages.Count; i++)
                {
                    W($"      [{i}] {D.Message(messages[i])}");
                }

                AgentResult run2 = await RunAgentAsync(agent, null, restored, streaming: false, log);
                PrintAgentResult("run 2 on the deserialized session (no new message)", run2);
                W($"    inner-client call count: {inner.CallCount}");
                PrintInnerCalls(inner, fromNumber: 2);
                Checks.Record($"X2/{kind}", "session serialized, deserialized and continued with no new message without an exception", run2.Error is null && inner.CallCount == 2);
            }
            catch (Exception ex)
            {
                W($"    EXCEPTION {ex.GetType().FullName}: {ex.Message.ReplaceLineEndings(" ")}");
                Checks.Record($"X2/{kind}", $"session serialized, deserialized and continued with no new message without an exception ({ex.GetType().Name})", false);
            }
        }
    }
}
