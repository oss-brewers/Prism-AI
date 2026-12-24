using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Definition;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Storage.InMemory;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tools;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.5: the step's invoker on its own (design 04, sections 5.3 to 5.5), over the in-memory journal: when it ends the loop, what it
/// returns without executing a tool, what a failure of the journal does to the rest of the step, and what T3 and T4 write.</summary>
[Trait("Category", "Unit")]
public sealed class ToolInvocationRecorderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_last_call_of_a_response_ends_the_loop_and_an_earlier_one_does_not_even_when_its_tool_asks()
    {
        var rig = await RigAsync(Call("c1", "refund_order"), Call("c2", "refund_order"));
        var first = Context(rig, "c1", index: 0, count: 2);
        rig.Refund.Returns("first");

        await rig.Recorder.InvokeAsync(first, Ct);
        var last = Context(rig, "c2", index: 1, count: 2);
        await rig.Recorder.InvokeAsync(last, Ct);

        (first.Terminate, last.Terminate).Should().Be((false, true));
        rig.Refund.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_step_that_waits_ends_the_loop_at_its_first_call_and_executes_nothing()
    {
        var rig = await RigAsync(Call("c1", "find_order"), Call("c2", "refund_order", ToolVerdict.Approval));
        var context = Context(rig, "c1", index: 0, count: 2);

        var result = await rig.Recorder.InvokeAsync(context, Ct);

        result.Should().Be(ToolInvocationRecorder.WaitMarker);
        (context.Terminate, rig.Execution.Waits, rig.Find.Calls.Count).Should().Be((true, true, 0));
    }

    [Fact]
    public async Task Recorded_results_denials_and_rejections_are_returned_without_executing_the_tool()
    {
        var rig = await RigAsync(Call("c1", "find_order"), Call("c2", "refund_order") with { Verdict = ToolVerdict.Deny },
            Call("c3", "refund_order", ToolVerdict.Approval), Call("c4", "close_account", ToolVerdict.Approval));
        await rig.Stores.Journal.RecordDecisionsAsync(rig.Tenant, rig.Run, 0, [
            new ToolCallDecision { CallId = "c3", Decision = ToolDecisionKind.Rejected, DecidedBy = "lead-1", At = rig.Time.GetUtcNow() },
            new ToolCallDecision { CallId = "c4", Decision = ToolDecisionKind.Expired, At = rig.Time.GetUtcNow() },
        ], Ct);
        await rig.RefreshAsync();
        await rig.Recorder.InvokeAsync(Context(rig, "c1", 0, 4), Ct);
        await rig.RefreshAsync();

        var recorded = await rig.Recorder.InvokeAsync(Context(rig, "c1", 0, 4), Ct);
        var denied = await rig.Recorder.InvokeAsync(Context(rig, "c2", 1, 4), Ct);
        var rejected = await rig.Recorder.InvokeAsync(Context(rig, "c3", 2, 4), Ct);
        var expired = await rig.Recorder.InvokeAsync(Context(rig, "c4", 3, 4), Ct);

        Text(recorded).Should().Be("order 42: shipped on Monday");
        Text(denied).Should().Be("The call of 'refund_order' was refused.");
        Text(rejected).Should().Be("The call of 'refund_order' was rejected by lead-1, and it did not run.");
        Text(expired).Should().Be("Nobody approved the call of 'close_account' in time: the approval expired, and the call did not run.");
        (rig.Find.Calls.Count, rig.Refund.Calls.Count, rig.Close.Calls.Count).Should().Be((1, 0, 0));
    }

    [Fact]
    public async Task A_state_changing_call_is_marked_started_and_its_result_is_written_with_its_audit_record()
    {
        var rig = await RigAsync(Call("c1", "refund_order"));
        rig.Refund.Returns(new { refunded = 42 });

        var result = await rig.Recorder.InvokeAsync(Context(rig, "c1", 0, 1), Ct);

        ((JsonElement)result!).GetProperty("refunded").GetInt32().Should().Be(42);
        var call = (await rig.Stores.Journal.ReadAsync(rig.Tenant, rig.Run, 0, Ct)).Step!.Calls.Single();
        (call.State, call.Attempts, call.Result!.Value.GetProperty("refunded").GetInt32()).Should().Be((ToolCallState.Completed, 1, 42));
        var audit = await AuditAsync(rig);
        audit.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            ActorKind = "agent",
            ActorId = "support",
            Action = "tool.call",
            TargetKind = "tool",
            TargetId = "refund_order",
            Outcome = "succeeded",
            Run = (RunId?)rig.Run,
            Details = new Dictionary<string, string>
            {
                ["step"] = "0",
                ["call_id"] = "c1",
                ["attempt"] = "1",
                ["risk"] = "StateChanging",
                ["arguments_sha256"] = call.ArgumentsSha256,

                // WP-3.8: the result by the hash the journal keeps beside it.
                ["result_sha256"] = call.ResultSha256!,
            },
        });
    }

    [Fact]
    public async Task A_failed_tool_is_logged_under_an_identifier_that_the_model_is_given_and_audited_as_failed()
    {
        var rig = await RigAsync(Call("c1", "refund_order"));
        rig.Refund.Fails(new InvalidOperationException("Password=secret"));

        var result = await rig.Recorder.InvokeAsync(Context(rig, "c1", 0, 1), Ct);

        var id = $"{rig.Run}/0/c1#1";
        Text(result).Should().Be($"The tool failed. Error {id}.");
        rig.Logs.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains(id, StringComparison.Ordinal) && e.Exception is InvalidOperationException);
        var audit = (await AuditAsync(rig)).Single();
        (audit.Outcome, audit.Details["error_code"]).Should().Be(("failed", AgentErrorCodes.ToolFailed));
        (await rig.Stores.Journal.ReadAsync(rig.Tenant, rig.Run, 0, Ct)).Step!.Calls.Single().State.Should().Be(ToolCallState.Failed);
    }

    [Fact]
    public async Task A_failed_write_stops_the_step_and_every_later_call_is_given_the_same_failure_without_executing()
    {
        var rig = await RigAsync(j => new RecordingJournal(j) { CrashBefore = "T3" }, Call("c1", "refund_order"), Call("c2", "close_account"));
        var first = Context(rig, "c1", 0, 2);

        var write = () => rig.Recorder.InvokeAsync(first, Ct).AsTask();
        var failure = (await write.Should().ThrowAsync<SimulatedCrashException>()).Which;
        var next = () => rig.Recorder.InvokeAsync(Context(rig, "c2", 1, 2), Ct).AsTask();

        (await next.Should().ThrowAsync<SimulatedCrashException>()).Which.Should().BeSameAs(failure);
        (first.Terminate, rig.Execution.Faulted, rig.Refund.Calls.Count, rig.Close.Calls.Count).Should().Be((true, true, 0, 0));
        var thrown = () => rig.Execution.ThrowIfFaulted();
        thrown.Should().Throw<SimulatedCrashException>().Which.Should().BeSameAs(failure);
    }

    [Fact]
    public async Task A_call_before_its_response_is_recorded_or_not_in_it_is_refused()
    {
        var rig = await RigAsync(Call("c1", "find_order"));
        var unknown = () => rig.Recorder.InvokeAsync(Context(rig, "c9", 0, 1), Ct).AsTask();
        var execution = new StepExecution(rig.Record, rig.Agent, 0, null, rig.Stores.Journal);
        var early = () => new ToolInvocationRecorder(execution, rig.Time, rig.Logs).InvokeAsync(Context(rig, "c1", 0, 1), Ct).AsTask();

        await unknown.Should().ThrowAsync<InvalidOperationException>().WithMessage("Step 0 has no recorded call 'c9'.");
        await early.Should().ThrowAsync<InvalidOperationException>().WithMessage("*before the step's response is recorded (T1)*");
    }

    [Fact]
    public async Task Edited_arguments_replace_the_models_and_keep_the_invocations_context_and_services()
    {
        var rig = await RigAsync(Call("c1", "refund_order", ToolVerdict.Approval), Call("c2", "close_account", ToolVerdict.Approval));
        await rig.Stores.Journal.RecordDecisionsAsync(rig.Tenant, rig.Run, 0, [
            new ToolCallDecision { CallId = "c1", Decision = ToolDecisionKind.Approved, EffectiveArguments = JsonElement.Parse("""{"number":"43"}"""), At = rig.Time.GetUtcNow() },
            new ToolCallDecision { CallId = "c2", Decision = ToolDecisionKind.Approved, EffectiveArguments = JsonElement.Parse("[1]"), At = rig.Time.GetUtcNow() },
        ], Ct);
        await rig.RefreshAsync();
        var services = Substitute.For<IServiceProvider>();
        var context = Context(rig, "c1", 0, 2);
        context.Arguments = new AIFunctionArguments(new Dictionary<string, object?> { ["number"] = "42" }) { Services = services, Context = new Dictionary<object, object?> { ["k"] = "v" } };

        await rig.Recorder.InvokeAsync(context, Ct);
        await rig.Recorder.InvokeAsync(Context(rig, "c2", 1, 2), Ct);

        rig.Refund.Calls.Single().Arguments["number"]!.ToString().Should().Be("43");
        rig.Close.Calls.Should().BeEmpty("edited arguments that do not match the tool's schema are refused before the tool sees them (WP-2.2)");
        await rig.RefreshAsync();
        var refused = rig.Execution.Step!.Calls.Single(c => c.CallId == "c2");
        (refused.State, refused.ErrorCode).Should().Be((ToolCallState.Failed, AgentErrorCodes.ToolArgumentsInvalid));
        rig.Refund.Seen.Single().Should().Match<AIFunctionArguments>(a => a.Services == services && (string?)a.Context!["k"] == "v");
    }

    private static string Text(object? result) => ((JsonElement)result!).GetString()!;

    private static ToolCallRecord Call(string id, string tool, ToolVerdict verdict = ToolVerdict.Allow) => new()
    {
        CallId = id,
        Tool = tool,
        Arguments = JsonElement.Parse("""{"number":"42"}"""),
        Risk = tool switch { "find_order" => ToolRisk.ReadOnly, "refund_order" => ToolRisk.StateChanging, _ => ToolRisk.Destructive },
        Verdict = verdict,
    };

    private static FunctionInvocationContext Context(Harness rig, string callId, int index, int count)
    {
        var tool = rig.Execution.Step!.Calls.FirstOrDefault(c => c.CallId == callId)?.Tool ?? "find_order";
        return new FunctionInvocationContext
        {
            Function = rig.Agent.Tools.Single(t => t.Name == tool).Function,
            CallContent = new FunctionCallContent(callId, tool),
            Arguments = new AIFunctionArguments(new Dictionary<string, object?> { ["number"] = "42" }),
            FunctionCallIndex = index,
            FunctionCount = count,
        };
    }

    private static async Task<List<AuditRecord>> AuditAsync(Harness rig)
    {
        var audit = new List<AuditRecord>();
        await foreach (var record in rig.Stores.Audit.ReadAsync(rig.Tenant, new AuditRange(), Ct))
        {
            audit.Add(record);
        }

        return audit;
    }

    private static Task<Harness> RigAsync(params ToolCallRecord[] calls) => RigAsync(null, calls);

    private static async Task<Harness> RigAsync(Func<IStepJournal, IStepJournal>? wrap, params ToolCallRecord[] calls)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));
        var stores = new InMemoryStores(time);
        var tenant = new TenantId("acme");
        var run = RunId.New(time);
        var find = new RecordingTool("find_order").Returns("order 42: shipped on Monday");
        var refund = new RecordingTool("refund_order");
        var close = new RecordingTool("close_account");
        var agent = new AgentBuilder("support").WithInstructions("You resolve order problems.").UseModel("scripted/helper")
            .AddTool(find, ToolRisk.ReadOnly).AddTool(refund, ToolRisk.StateChanging).AddTool(close, ToolRisk.Destructive).Build();
        await stores.Runs.CreateAsync(tenant, new NewRun
        {
            Id = run,
            Session = SessionId.New(time),
            SessionDefaults = new NewSession { EntryAgent = "support", CreatedAt = time.GetUtcNow() },
            AgentName = "support",
            AgentVersion = "1",
            ConfigHash = "hash",
            Limits = RunLimits.Default,
            CreatedAt = time.GetUtcNow(),
        }, Ct);
        var response = new ModelResponseRecord { AgentName = "support", Response = JsonElement.Parse("{}"), StartedAt = time.GetUtcNow(), RespondedAt = time.GetUtcNow() };
        await stores.Journal.RecordResponseAsync(tenant, run, 0, response, [.. calls.Select((c, i) => c with { Ordinal = i })], Ct);
        var view = await stores.Journal.ReadAsync(tenant, run, 0, Ct);
        var harness = new Harness(time, stores, wrap?.Invoke(stores.Journal) ?? stores.Journal, tenant, run, agent, view.Run!, new ListLogger(), find, refund, close);
        await harness.RefreshAsync();
        return harness;
    }

    private sealed class Harness(FakeTimeProvider time, InMemoryStores stores, IStepJournal journal, TenantId tenant, RunId run, AgentDefinition agent, RunRecord record,
        ListLogger logs, RecordingTool find, RecordingTool refund, RecordingTool close)
    {
        public FakeTimeProvider Time { get; } = time;

        public InMemoryStores Stores { get; } = stores;

        public TenantId Tenant { get; } = tenant;

        public RunId Run { get; } = run;

        public AgentDefinition Agent { get; } = agent;

        public RunRecord Record { get; } = record;

        public ListLogger Logs { get; } = logs;

        public RecordingTool Find { get; } = find;

        public RecordingTool Refund { get; } = refund;

        public RecordingTool Close { get; } = close;

        public StepExecution Execution { get; private set; } = null!;

        public ToolInvocationRecorder Recorder { get; private set; } = null!;

        public async Task RefreshAsync()
        {
            var view = await Stores.Journal.ReadAsync(Tenant, Run, 0, Ct);
            Execution = new StepExecution(view.Run!, Agent, 0, view.Step, journal);
            Recorder = new ToolInvocationRecorder(Execution, Time, Logs);
        }
    }

    /// <summary>A fake tool that also keeps the arguments object it was given.</summary>
    private sealed class RecordingTool(string name) : AIFunction
    {
        private readonly FakeTool _inner = new(name);

        public List<AIFunctionArguments> Seen { get; } = [];

        public IReadOnlyList<FakeToolCall> Calls => _inner.Calls;

        public override string Name => name;

        public override string Description => _inner.Description;

        public override JsonElement JsonSchema => _inner.JsonSchema;

        public RecordingTool Returns(params object?[] results)
        {
            _inner.Returns(results);
            return this;
        }

        public RecordingTool Fails(Exception failure)
        {
            _inner.Fails(failure);
            return this;
        }

        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            Seen.Add(arguments);
            return _inner.InvokeAsync(arguments, cancellationToken);
        }
    }

    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception), exception));
    }
}
