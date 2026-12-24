using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Framework;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Framework;

/// <summary>WP-1.12: governing an agent that already exists (design 04, section 3.2; PLT-9). An existing <see cref="ChatClientAgent"/> gains the
/// run record, the journal, the limits and the tool controls with one call, and keeps its own middleware and definition; what cannot be
/// governed for another kind of agent is refused when it is built, with the reason, and the rest applies to it.</summary>
[Trait("Category", "Component")]
public sealed class GovernedAgentTests
{
    [Fact]
    public async Task An_existing_ChatClientAgent_gains_the_run_record_the_journal_and_the_tool_controls_with_one_call()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var find = AIFunctionFactory.Create((string number) => $"order {number}: shipped on Monday", "find_order");
        var existing = new ChatClientAgent(new Script(Call("find_order", "c1", new { number = "42" }), Answer("It shipped on Monday.")),
            new ChatClientAgentOptions { Name = "legacy", ChatOptions = new ChatOptions { Tools = [find] } });

        var governed = existing.AsBuilder().UsePrismAgents(rig.Host.Services, o => { o.Name = "legacy-helper"; o.ToolRisks["find_order"] = ToolRisk.ReadOnly; })
            .Build(rig.Host.Services);
        var response = await governed.RunAsync("Where is order 42?", cancellationToken: Ct);

        response.Text.Should().Be("It shipped on Monday.");
        var run = (await rig.Runs.ListAsync(rig.Host.Tenant, new RunQuery { Agent = "legacy-helper" }, Ct)).Items.Should().ContainSingle().Which;
        (run.Status, run.EndReason, run.StepCount, run.Output, run.InputTokens).Should().Be((RunStatus.Completed, RunEndReason.Completed, 1, "It shipped on Monday.", 20L));
        var step = (await rig.Journal.ReadAsync(rig.Host.Tenant, run.Id, 0, Ct)).Step!;
        step.Calls.Should().ContainSingle().Which.Should().Match<ToolCallView>(c =>
            c.Tool == "find_order" && c.State == ToolCallState.Completed && c.Risk == ToolRisk.ReadOnly && c.Arguments.GetProperty("number").GetString() == "42");
        var history = await rig.HistoryAsync(Prism.Agents.Hosting.RunCursor.Start(rig.Host.Tenant, run.Id));
        history.Select(m => m.Role).Should().Equal(ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant);
        (await rig.Host.Services.GetRequiredService<IAuditStore>().ReadAsync(rig.Host.Tenant, AuditRange.All, Ct).ToListAsync(Ct))
            .Should().Contain(a => a.Action == "tool.call" && a.TargetId == "find_order" && a.Run == run.Id);
        existing.GetService<ChatOptions>()!.Tools.Should().ContainSingle().Which.Should().BeSameAs(find, "its definition is unchanged: governing wraps it");
    }

    [Fact]
    public async Task Its_own_middleware_is_kept()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var seen = new List<string>();
        var existing = new ChatClientAgent(new Script(Answer("Hi.")), new ChatClientAgentOptions { Name = "legacy" })
            .AsBuilder()
            .Use(async (messages, session, options, next, ct) =>
            {
                seen.Add("own middleware");
                await next(messages, session, options, ct);
            })
            .Build();

        var governed = existing.AsBuilder().UsePrismAgents(rig.Host.Services).Build(rig.Host.Services);
        var response = await governed.RunAsync("Hello.", cancellationToken: Ct);

        (response.Text, governed.Name).Should().Be(("Hi.", "legacy"));
        seen.Should().Equal("own middleware");
        (await rig.Runs.ListAsync(rig.Host.Tenant, new RunQuery { Agent = "legacy" }, Ct)).Items.Should().ContainSingle(r => r.Status == RunStatus.Completed);
    }

    [Fact]
    public async Task A_tool_without_a_risk_class_or_outside_the_tenants_policy_is_denied_and_the_model_told()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.WithOptions(o => o.Tools.MaxRisk = ToolRisk.StateChanging));
        var calls = new List<string>();
        var refund = AIFunctionFactory.Create(() => { calls.Add("refund"); return "refunded"; }, "refund_order");
        var close = AIFunctionFactory.Create(() => { calls.Add("close"); return "closed"; }, "close_account");
        var script = new Script(Calls(("refund_order", "c1"), ("close_account", "c2")), Answer("I could not do either."));
        var existing = new ChatClientAgent(script, new ChatClientAgentOptions { Name = "legacy", ChatOptions = new ChatOptions { Tools = [refund, close] } });

        var governed = existing.AsBuilder().UsePrismAgents(rig.Host.Services, o => o.ToolRisks["close_account"] = ToolRisk.Destructive).Build(rig.Host.Services);
        await governed.RunAsync("Refund and close.", cancellationToken: Ct);

        calls.Should().BeEmpty();
        var results = script.Seen[^1].SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(r => r.Result?.ToString()).ToList();
        results.Should().HaveCount(2);
        results[0].Should().Contain("no risk class");
        results[1].Should().Contain("does not permit");
        var run = (await rig.Runs.ListAsync(rig.Host.Tenant, new RunQuery(), Ct)).Items.Single();
        (await rig.Journal.ReadAsync(rig.Host.Tenant, run.Id, 0, Ct)).Step!.Calls.Should().OnlyContain(c => c.State == ToolCallState.Denied && c.Verdict == ToolVerdict.Deny);
    }

    [Fact]
    public async Task The_step_limit_ends_the_loop_and_fails_the_run()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var find = AIFunctionFactory.Create((string number) => "not yet", "find_order");
        var existing = new ChatClientAgent(new Script(Call("find_order", "c1", new { number = "1" }), Call("find_order", "c2", new { number = "2" }), Answer("unused")),
            new ChatClientAgentOptions { Name = "legacy", ChatOptions = new ChatOptions { Tools = [find] } });

        var governed = existing.AsBuilder().UsePrismAgents(rig.Host.Services, o => { o.MaxSteps = 2; o.ToolRisks["find_order"] = ToolRisk.ReadOnly; }).Build(rig.Host.Services);
        var run = async () => await governed.RunAsync("Find it.", cancellationToken: Ct);

        var failure = (await run.Should().ThrowAsync<AgentRunFailedException>()).Which;
        failure.Error.Code.Should().Be(AgentErrorCodes.RunStepLimit);
        (await rig.Runs.GetAsync(rig.Host.Tenant, failure.Run, Ct))!.Should().Match<RunRecord>(r => r.EndReason == RunEndReason.StepLimit && r.Status == RunStatus.Failed);
    }

    [Fact]
    public async Task The_time_limit_and_the_callers_cancellation_end_the_run()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var slow = new ChatClientAgent(new Script(_ => new TaskCompletionSource<ChatResponse>().Task),
            new ChatClientAgentOptions { Name = "slow" });
        var governed = slow.AsBuilder().UsePrismAgents(rig.Host.Services, o => o.TimeLimit = TimeSpan.FromMilliseconds(200)).Build(rig.Host.Services);

        var timed = async () => await governed.RunAsync("Hello.", cancellationToken: Ct);
        var failure = (await timed.Should().ThrowAsync<AgentRunFailedException>()).Which;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancel.CancelAfter(TimeSpan.FromMilliseconds(100));
        var cancelled = async () => await slow.AsBuilder().UsePrismAgents(rig.Host.Services).Build(rig.Host.Services).RunAsync("Hello.", cancellationToken: cancel.Token);

        failure.Error.Code.Should().Be(AgentErrorCodes.RunTimeLimit);
        await cancelled.Should().ThrowAsync<OperationCanceledException>();
        var runs = (await rig.Runs.ListAsync(rig.Host.Tenant, new RunQuery(), Ct)).Items;
        runs.Select(r => r.EndReason).Should().BeEquivalentTo([RunEndReason.TimeLimit, RunEndReason.Cancelled]);
    }

    [Fact]
    public async Task What_cannot_be_governed_is_refused_at_registration_with_the_reason()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var other = new EchoAgent();

        var build = () => other.AsBuilder().UsePrismAgents(rig.Host.Services, o => { o.MaxSteps = 3; o.ToolRisks["find_order"] = ToolRisk.ReadOnly; }).Build(rig.Host.Services);

        var refusal = build.Should().Throw<AgentConfigurationException>().Which;
        refusal.Errors.Select(e => e.Setting).Should().Equal(nameof(GovernedAgentOptions.MaxSteps), nameof(GovernedAgentOptions.ToolRisks));
        refusal.Errors.Should().OnlyContain(e => e.Message.Contains("not a ChatClientAgent", StringComparison.Ordinal));
        var unnamed = () => new EchoAgent(name: null).AsBuilder().UsePrismAgents(rig.Host.Services, o => o.ToolTimeout = TimeSpan.Zero).Build(rig.Host.Services);
        unnamed.Should().Throw<AgentConfigurationException>().Which.Errors.Select(e => e.Setting).Should().Equal(nameof(GovernedAgentOptions.Name), nameof(GovernedAgentOptions.ToolTimeout));
    }

    [Fact]
    public async Task Another_kind_of_agent_keeps_the_controls_that_apply_to_it_and_its_tokens_are_counted_after_the_run()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var governed = new EchoAgent().AsBuilder().UsePrismAgents(rig.Host.Services).Build(rig.Host.Services);

        var updates = await governed.RunStreamingAsync("Hello.", cancellationToken: Ct).ToListAsync(Ct);

        updates.ToAgentResponse().Text.Should().Be("echo: Hello.");
        var run = (await rig.Runs.ListAsync(rig.Host.Tenant, new RunQuery { Agent = "echo" }, Ct)).Items.Should().ContainSingle().Which;
        (run.Status, run.StepCount, run.InputTokens, run.OutputTokens).Should().Be((RunStatus.Completed, 1, 7L, 3L));
    }

    [Fact]
    public async Task A_governed_run_is_admitted_under_the_tenants_quota()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.WithOptions(o => o.Quotas.DefaultConcurrentRuns = 0));
        var governed = new EchoAgent().AsBuilder().UsePrismAgents(rig.Host.Services).Build(rig.Host.Services);

        var run = async () => await governed.RunAsync("Hello.", cancellationToken: Ct);

        (await run.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.QuotaExceeded);
        (await rig.Runs.ListAsync(rig.Host.Tenant, new RunQuery(), Ct)).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task A_governed_agents_session_keeps_one_session_of_the_store_and_a_failure_is_recorded()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var existing = new ChatClientAgent(new Script(Answer("One."), _ => throw new InvalidOperationException("the provider broke")), new ChatClientAgentOptions { Name = "legacy" });
        var governed = existing.AsBuilder().UsePrismAgents(rig.Host.Services).Build(rig.Host.Services);
        var session = await governed.CreateSessionAsync(Ct);

        await governed.RunAsync("First.", session, cancellationToken: Ct);
        var second = async () => await governed.RunAsync("Second.", session, cancellationToken: Ct);

        (await second.Should().ThrowAsync<AgentRunFailedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.Unexpected);
        var runs = (await rig.Runs.ListAsync(rig.Host.Tenant, new RunQuery(), Ct)).Items;
        runs.Select(r => r.Session).Distinct().Should().ContainSingle();
        runs.Select(r => r.Status).Should().BeEquivalentTo([RunStatus.Completed, RunStatus.Failed]);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task A_failure_that_echoes_a_revealed_secret_is_recorded_masked()
    {
        // WP-9.4, finding R-11: the run's error is stored and returned to callers, so a secret the exception echoes is masked first.
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var secret = new Prism.Gateway.Hosting.SecretValue($"fixture-secret-{Guid.NewGuid():N}").Reveal();
        var existing = new ChatClientAgent(new Script(_ => throw new InvalidOperationException($"the provider refused the key {secret}")), new ChatClientAgentOptions { Name = "legacy" });
        var governed = existing.AsBuilder().UsePrismAgents(rig.Host.Services).Build(rig.Host.Services);

        var run = async () => await governed.RunAsync("Hello.", cancellationToken: Ct);

        (await run.Should().ThrowAsync<AgentRunFailedException>()).Which.Error.Message.Should().NotContain(secret).And.StartWith("The governed agent failed");
        var stored = (await rig.Runs.ListAsync(rig.Host.Tenant, new RunQuery(), Ct)).Items.Single();
        (stored.Error?.Message ?? string.Empty).Should().NotContain(secret);
    }

    private static Func<IList<ChatMessage>, Task<ChatResponse>> Answer(string text) =>
        _ => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)) { Usage = new UsageDetails { InputTokenCount = 10, OutputTokenCount = 2 } });

    private static Func<IList<ChatMessage>, Task<ChatResponse>> Call(string tool, string id, object arguments) =>
        _ => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
            [new FunctionCallContent(id, tool, JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(arguments)))]))
        {
            Usage = new UsageDetails { InputTokenCount = 10, OutputTokenCount = 2 },
        });

    private static Func<IList<ChatMessage>, Task<ChatResponse>> Calls(params (string Tool, string Id)[] calls) =>
        _ => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [.. calls.Select(c => (AIContent)new FunctionCallContent(c.Id, c.Tool))])));

    // A chat client that answers each request with the next step of its script, and keeps what it was sent.
    private sealed class Script(params Func<IList<ChatMessage>, Task<ChatResponse>>[] steps) : IChatClient
    {
        private int _next;

        public List<List<ChatMessage>> Seen { get; } = [];

        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            Seen.Add(list);
            var step = steps[Math.Min(Interlocked.Increment(ref _next) - 1, steps.Length - 1)];
            return await step(list).WaitAsync(cancellationToken);
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    // An agent that is not a ChatClientAgent: it echoes the last message, and reports its usage.
    private sealed class EchoAgent(string? name = "echo") : AIAgent
    {
        public override string? Name => name;

        protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken) => ValueTask.FromResult<AgentSession>(new EchoSession());

        protected override ValueTask<JsonElement> SerializeSessionCoreAsync(AgentSession session, JsonSerializerOptions? jsonSerializerOptions = null,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(JsonElement.Parse("{}"));

        protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(JsonElement serializedState, JsonSerializerOptions? jsonSerializerOptions = null,
            CancellationToken cancellationToken = default) => ValueTask.FromResult<AgentSession>(new EchoSession());

        protected override Task<AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null, AgentRunOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentResponse(new ChatMessage(ChatRole.Assistant, "echo: " + messages.Last().Text))
            {
                Usage = new UsageDetails { InputTokenCount = 7, OutputTokenCount = 3 },
            });

        protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null,
            AgentRunOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in (await RunCoreAsync(messages, session, options, cancellationToken)).ToAgentResponseUpdates())
            {
                yield return update;
            }
        }

        private sealed class EchoSession : AgentSession;
    }
}
