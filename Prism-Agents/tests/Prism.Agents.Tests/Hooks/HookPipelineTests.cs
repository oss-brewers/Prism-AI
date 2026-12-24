using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Events;
using Prism.Agents.Hooks;
using Prism.Agents.Runs;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using Prism.Gateway;

namespace Prism.Agents.Tests.Hooks;

/// <summary>WP-1.10: the hook pipeline alone (design 04, section 8; SEC-9). Hooks before an operation run in registration order and each sees
/// the change of the one before; after an operation they run in reverse; a veto stops at once; a hook that throws, synchronously or not, or
/// does not answer within its time limit vetoes with a reason that names it and nothing of why; a cancellation is not a veto.</summary>
[Trait("Category", "Unit")]
public sealed class HookPipelineTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider _time = new();
    private readonly CapturingLogger _logger = new();

    [Fact]
    public async Task Before_a_call_each_change_feeds_the_next_hook_and_the_changers_are_named()
    {
        var log = new ConcurrentQueue<string>();
        var first = new ScriptedHook("a", log) { BeforeTool = _ => HookDecision<ToolCallEdit>.Change(new ToolCallEdit { Arguments = Json("""{"n":"1"}""") }) };
        var second = new ScriptedHook("b", log);
        var third = new ScriptedHook("c", log) { BeforeTool = c => HookDecision<ToolCallEdit>.Change(new ToolCallEdit { Arguments = Json($$"""{"n":"{{c.Arguments.GetProperty("n").GetString()}}2"}""") }) };
        var pipeline = Pipeline(new HookSet { ToolCalls = [first, second, third] });

        var outcome = await pipeline.BeforeToolCallAsync(ToolCall(Json("""{"n":"0"}""")), Ct);

        (outcome.Vetoed, outcome.Changed).Should().Be((false, true));
        outcome.Value.GetProperty("n").GetString().Should().Be("12");
        outcome.ChangedBy.Should().Equal(nameof(ScriptedHook), nameof(ScriptedHook));
        second.LastToolCall!.Arguments.GetProperty("n").GetString().Should().Be("1", "the second hook sees the first's change");
        log.Should().Equal("a:before-tool", "b:before-tool", "c:before-tool");
    }

    [Fact]
    public async Task A_veto_stops_at_once_with_its_reason()
    {
        var log = new ConcurrentQueue<string>();
        var pipeline = Pipeline(new HookSet { ToolCalls = [new ScriptedHook("a", log) { BeforeTool = _ => HookDecision<ToolCallEdit>.Veto("No.") }, new ScriptedHook("b", log)] });

        var outcome = await pipeline.BeforeToolCallAsync(ToolCall(Json("{}")), Ct);

        (outcome.Vetoed, outcome.Veto, outcome.Changed).Should().Be((true, "No.", false));
        log.Should().Equal("a:before-tool");
    }

    [Fact]
    public async Task After_an_operation_the_hooks_run_in_reverse_and_each_change_feeds_the_next()
    {
        var log = new ConcurrentQueue<string>();
        var outer = new ScriptedHook("outer", log) { AfterTool = (_, r) => HookDecision<ToolResultEdit>.Change(new ToolResultEdit { Result = Json($"\"{r.Content.GetString()}+outer\"") }) };
        var inner = new ScriptedHook("inner", log) { AfterTool = (_, r) => HookDecision<ToolResultEdit>.Change(new ToolResultEdit { Result = Json($"\"{r.Content.GetString()}+inner\"") }) };
        var pipeline = Pipeline(new HookSet { ToolCalls = [outer, inner], ModelCalls = [outer, inner] });

        var result = await pipeline.AfterToolCallAsync(ToolCall(Json("{}")), new ToolResult { Outcome = ToolCallOutcome.Succeeded, Content = Json("\"r\"") }, Ct);
        var response = await pipeline.AfterModelCallAsync(ModelCall(), HookRigs.Saying("m"), Ct);

        result.Value.Content.GetString().Should().Be("r+inner+outer");
        response.Changed.Should().BeFalse();
        log.Should().Equal("inner:after-tool", "outer:after-tool", "inner:after-model", "outer:after-model");
    }

    [Fact]
    public async Task Before_a_model_call_a_change_of_the_options_keeps_the_messages_and_one_of_the_messages_keeps_the_options()
    {
        var options = new ChatOptions { Temperature = 0.1f };
        var messages = new[] { new ChatMessage(ChatRole.User, "hi") };
        var optionsOnly = Pipeline(new HookSet { ModelCalls = [new ScriptedHook("a") { BeforeModel = _ => HookDecision<ModelRequestEdit>.Change(new ModelRequestEdit { Options = new ChatOptions { Temperature = 0.9f } }) }] });
        var messagesOnly = Pipeline(new HookSet { ModelCalls = [new ScriptedHook("a") { BeforeModel = _ => HookDecision<ModelRequestEdit>.Change(new ModelRequestEdit { Messages = [new ChatMessage(ChatRole.User, "bye")] }) }] });

        var first = await optionsOnly.BeforeModelCallAsync(ModelCall() with { Messages = messages, Options = options }, Ct);
        var second = await messagesOnly.BeforeModelCallAsync(ModelCall() with { Messages = messages, Options = options }, Ct);

        (first.Value.Messages.Single().Text, first.Value.Options!.Temperature).Should().Be(("hi", 0.9f));
        (second.Value.Messages.Single().Text, second.Value.Options).Should().Be(("bye", options));
    }

    [Fact]
    public async Task After_a_run_a_change_without_structured_output_keeps_the_answers_and_one_with_it_replaces_it()
    {
        var kept = Pipeline(new HookSet { Run = [new ScriptedHook("a") { AfterRun = (_, _) => HookDecision<RunOutputEdit>.Change(new RunOutputEdit { Output = "new" }) }] });
        var replaced = Pipeline(new HookSet { Run = [new ScriptedHook("a") { AfterRun = (_, _) => HookDecision<RunOutputEdit>.Change(new RunOutputEdit { Output = "new", StructuredOutput = Json("""{"b":2}""") }) }] });
        var result = Result() with { Output = "old", StructuredOutput = Json("""{"a":1}""") };

        var first = await kept.AfterRunAsync(RunContext(), result, Ct);
        var second = await replaced.AfterRunAsync(RunContext(), result, Ct);

        (first.Value.Output, first.Value.StructuredOutput!.Value.GetRawText()).Should().Be(("new", """{"a":1}"""));
        second.Value.StructuredOutput!.Value.GetRawText().Should().Be("""{"b":2}""");
    }

    [Fact]
    public async Task Before_a_run_a_change_replaces_the_input()
    {
        var pipeline = Pipeline(new HookSet { Run = [new ScriptedHook("a") { BeforeRun = _ => HookDecision<RunEdit>.Change(new RunEdit { Input = [new ChatMessage(ChatRole.User, "other")] }) }] });

        var outcome = await pipeline.BeforeRunAsync(RunContext() with { Input = [new ChatMessage(ChatRole.User, "first")] }, Ct);

        outcome.Value.Single().Text.Should().Be("other");
        pipeline.HasRunHooks.Should().BeTrue();
        (pipeline.HasModelCallHooks, pipeline.HasToolCallHooks).Should().Be((false, false));
    }

    [Fact]
    public async Task Observing_a_run_tells_every_hook_in_reverse_and_ignores_their_decisions_and_failures()
    {
        var log = new ConcurrentQueue<string>();
        var pipeline = Pipeline(new HookSet
        {
            Run = [new ScriptedHook("a", log) { AfterRun = (_, _) => HookDecision<RunOutputEdit>.Veto("No.") }, new ScriptedHook("b", log) { ThrowsAt = "after-run" }],
        });

        await pipeline.ObserveRunAsync(RunContext(), Result(), Ct);

        log.Should().Equal("b:after-run", "a:after-run");
    }

    [Fact]
    public async Task A_hook_that_throws_vetoes_with_a_reason_that_names_it_and_nothing_of_why()
    {
        var pipeline = Pipeline(new HookSet { ToolCalls = [new ScriptedHook("a") { ThrowsAt = "before-tool" }] });

        var outcome = await pipeline.BeforeToolCallAsync(ToolCall(Json("{}")), Ct);

        outcome.Veto.Should().Be("The hook 'ScriptedHook' failed, so the call of 'find_order' did not proceed.");
        _logger.Messages.Should().ContainSingle().Which.Should().Be("The hook ScriptedHook on the call of 'find_order' failed closed: it failed.");
        _logger.Exceptions.Single()!.Message.Should().Contain("secret-hook-store", "the detail is logged, not reported");
    }

    [Fact]
    public async Task A_hook_that_throws_before_it_returns_a_task_vetoes_too()
    {
        var pipeline = Pipeline(new HookSet { ToolCalls = [new SynchronouslyThrowingHook()] });

        var outcome = await pipeline.AfterToolCallAsync(ToolCall(Json("{}")), new ToolResult { Outcome = ToolCallOutcome.Succeeded, Content = Json("1") }, Ct);

        outcome.Veto.Should().Be("The hook 'SynchronouslyThrowingHook' failed, so the result of 'find_order' did not proceed.");
    }

    [Fact]
    public async Task A_hook_that_does_not_answer_within_its_time_limit_vetoes()
    {
        var hook = new ScriptedHook("a") { HangsAt = "before-model" };
        var pipeline = Pipeline(new HookSet { ModelCalls = [hook], Timeout = TimeSpan.FromSeconds(5) });

        var asking = pipeline.BeforeModelCallAsync(ModelCall(), Ct).AsTask();
        await hook.Asked.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        _time.Advance(TimeSpan.FromSeconds(4));
        asking.IsCompleted.Should().BeFalse("its time is not up");
        _time.Advance(TimeSpan.FromSeconds(2));
        var outcome = await asking.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        outcome.Veto.Should().Be("The hook 'ScriptedHook' did not answer within 5 seconds, so the model call did not proceed.");
        _logger.Messages.Should().ContainSingle().Which.Should().EndWith("it did not answer in time.");
    }

    [Fact]
    public async Task A_time_limit_that_is_not_above_zero_is_the_default()
    {
        var hook = new ScriptedHook("a") { HangsAt = "before-run" };
        var pipeline = Pipeline(new HookSet { Run = [hook], Timeout = TimeSpan.Zero });

        var asking = pipeline.BeforeRunAsync(RunContext(), Ct).AsTask();
        await hook.Asked.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        _time.Advance(TimeSpan.FromSeconds(9));
        asking.IsCompleted.Should().BeFalse();
        _time.Advance(TimeSpan.FromSeconds(2));

        (await asking.WaitAsync(TimeSpan.FromSeconds(30), Ct)).Veto.Should().Contain("within 10 seconds");
    }

    [Fact]
    public async Task A_cancellation_is_not_a_veto()
    {
        var hook = new ScriptedHook("a") { HangsAt = "before-tool" };
        var pipeline = Pipeline(new HookSet { ToolCalls = [hook] });
        using var cancel = new CancellationTokenSource();

        var asking = pipeline.BeforeToolCallAsync(ToolCall(Json("{}")), cancel.Token).AsTask();
        await hook.Asked.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await cancel.CancelAsync();

        await asking.Invoking(a => a).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task The_deployments_hooks_run_before_the_agents_and_a_host_without_a_logger_factory_still_logs_nowhere()
    {
        var log = new ConcurrentQueue<string>();
        var services = new ServiceCollection().AddSingleton<TimeProvider>(_time).AddSingleton<IToolCallHook>(new ScriptedHook("deployment", log)).BuildServiceProvider();
        var pipeline = HookPipeline.For(Agent(new HookSet { ToolCalls = [new ScriptedHook("agent", log) { ThrowsAt = "before-tool" }] }), services);

        var outcome = await pipeline.BeforeToolCallAsync(ToolCall(Json("{}")), Ct);

        log.Should().Equal("deployment:before-tool", "agent:before-tool");
        outcome.Vetoed.Should().BeTrue();
    }

    private HookPipeline Pipeline(HookSet hooks)
    {
        var services = new ServiceCollection().AddSingleton<TimeProvider>(_time).AddSingleton<ILoggerFactory>(new CapturingLoggerFactory(_logger)).BuildServiceProvider();
        return HookPipeline.For(Agent(hooks), services);
    }

    private static AgentDefinition Agent(HookSet hooks) => new() { Name = "support", Instructions = "Help.", Model = new ModelTarget.Default(ModelKind.Chat), Hooks = hooks };

    private static ToolCallHookContext ToolCall(JsonElement arguments) => new()
    {
        Tenant = new TenantId("acme"),
        Run = RunId.Parse("run-1"),
        Agent = Agent(HookSet.None),
        Step = 0,
        CallId = "c1",
        Tool = "find_order",
        Arguments = arguments,
        Services = EmptyServices.Instance,
    };

    private static ModelCallHookContext ModelCall() => new() { Tenant = new TenantId("acme"), Run = RunId.Parse("run-1"), Agent = Agent(HookSet.None), Step = 0, Services = EmptyServices.Instance };

    private static RunHookContext RunContext() => new() { Tenant = new TenantId("acme"), Run = RunId.Parse("run-1"), Session = SessionId.Parse("session-1"), Agent = Agent(HookSet.None), Services = EmptyServices.Instance };

    private static RunResult Result() => new()
    {
        Run = RunId.Parse("run-1"),
        Status = RunStatus.Completed,
        EndReason = RunEndReason.Completed,
        ModelCalls = [],
        Usage = new UsageTotals(),
        Events = AsyncEnumerable.Empty<RunEvent>(),
    };

    private static JsonElement Json(string json) => JsonElement.Parse(json);

    private sealed class SynchronouslyThrowingHook : IToolCallHook
    {
        public ValueTask<HookDecision<ToolCallEdit>> BeforeToolCallAsync(ToolCallHookContext context, CancellationToken ct) => throw new InvalidOperationException("early");

        public ValueTask<HookDecision<ToolResultEdit>> AfterToolCallAsync(ToolCallHookContext context, ToolResult result, CancellationToken ct) => throw new InvalidOperationException("early");
    }

    private sealed class EmptyServices : IServiceProvider
    {
        public static EmptyServices Instance { get; } = new();

        public object? GetService(Type serviceType) => null;
    }
}

/// <summary>A logger that keeps the messages and exceptions of its warnings.</summary>
internal sealed class CapturingLogger : ILogger
{
    public ConcurrentQueue<string> Messages { get; } = new();

    public ConcurrentQueue<Exception?> Exceptions { get; } = new();

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (logLevel >= LogLevel.Warning)
        {
            Messages.Enqueue(formatter(state, exception));
            Exceptions.Enqueue(exception);
        }
    }
}

internal sealed class CapturingLoggerFactory(CapturingLogger logger) : ILoggerFactory
{
    public void AddProvider(ILoggerProvider provider)
    {
    }

    public ILogger CreateLogger(string categoryName) => logger;

    public void Dispose()
    {
    }
}
