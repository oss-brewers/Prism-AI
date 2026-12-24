using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Events;
using Prism.Agents.Runs;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Testing.Tests;

/// <summary>WP-0.7: the test doubles of the testing package (EVL-5).</summary>
[Trait("Category", "Unit")]
public sealed class TestDoublesTests
{
    [Fact]
    public async Task A_fake_tool_records_arguments_and_returns_its_script()
    {
        var tool = new FakeTool("refund_order", "Refunds an order.").Returns("first", 2);
        (await tool.InvokeAsync(new AIFunctionArguments { ["order"] = "ORD-1" }, TestContext.Current.CancellationToken)).Should().Be("first");
        (await tool.InvokeAsync(new AIFunctionArguments { ["order"] = "ORD-2" }, TestContext.Current.CancellationToken)).Should().Be(2);
        (await tool.InvokeAsync(new AIFunctionArguments(), TestContext.Current.CancellationToken)).Should().Be(2, "the last result repeats");
        tool.Calls.Select(c => c.Arguments.GetValueOrDefault("order")).Should().Equal("ORD-1", "ORD-2", null);
        (tool.Name, tool.Description).Should().Be(("refund_order", "Refunds an order."));
        tool.JsonSchema.GetProperty("type").GetString().Should().Be("object");
        (await new FakeTool("plain").InvokeAsync(new AIFunctionArguments(), TestContext.Current.CancellationToken)).Should().Be("ok");
    }

    [Fact]
    public async Task A_scripted_failure_throws_the_given_exception()
    {
        var failure = new TimeoutException("upstream");
        var tool = new FakeTool("flaky").Returns("recovered").Fails(failure, times: 1);
        var call = () => tool.InvokeAsync(new AIFunctionArguments(), TestContext.Current.CancellationToken).AsTask();
        (await call.Should().ThrowAsync<TimeoutException>()).Which.Should().BeSameAs(failure);
        (await tool.InvokeAsync(new AIFunctionArguments(), TestContext.Current.CancellationToken)).Should().Be("recovered");
        var always = new FakeTool("broken").Fails(new InvalidOperationException());
        for (var i = 0; i < 3; i++)
        {
            var again = () => always.InvokeAsync(new AIFunctionArguments(), TestContext.Current.CancellationToken).AsTask();
            await again.Should().ThrowAsync<InvalidOperationException>();
        }
    }

    [Fact]
    public async Task A_blocked_tool_waits_until_released_or_cancelled()
    {
        var tool = new FakeTool("slow").Blocks();
        var pending = tool.InvokeAsync(new AIFunctionArguments(), TestContext.Current.CancellationToken).AsTask();
        await Task.Delay(20, TestContext.Current.CancellationToken);
        pending.IsCompleted.Should().BeFalse();
        tool.Release();
        (await pending).Should().Be("ok");

        tool.Blocks();
        using var cancel = new CancellationTokenSource();
        var cancelled = tool.InvokeAsync(new AIFunctionArguments(), cancel.Token).AsTask();
        await cancel.CancelAsync();
        await ((Func<Task>)(() => cancelled)).Should().ThrowAsync<OperationCanceledException>();
        tool.Release();
        tool.Release();
    }

    [Fact]
    public async Task The_fake_clock_drives_a_timeout_without_a_real_delay()
    {
        var tool = new FakeTool("lookup").Delays(TimeSpan.FromMinutes(5));
        await using var host = await AgentTestHost.Create().WithTool(tool).BuildAsync(TestContext.Current.CancellationToken);
        tool.Time.Should().BeSameAs(host.Time, "a fake tool takes the host's clock");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30), host.Time);
        var call = tool.InvokeAsync(new AIFunctionArguments(), timeout.Token).AsTask();
        call.IsCompleted.Should().BeFalse();
        host.Time.Advance(TimeSpan.FromSeconds(30));
        await ((Func<Task>)(() => call)).Should().ThrowAsync<OperationCanceledException>("the timeout of 30 s elapsed on the fake clock before the 5 minutes of the tool");
        tool.Calls.Should().ContainSingle().Which.At.Should().Be(host.Time.GetUtcNow() - TimeSpan.FromSeconds(30));

        var quick = tool.InvokeAsync(new AIFunctionArguments(), TestContext.Current.CancellationToken).AsTask();
        host.Time.Advance(TimeSpan.FromMinutes(5));
        (await quick).Should().Be("ok");
    }

    [Fact]
    public async Task The_scripted_approver_decides_in_order()
    {
        var approver = new ScriptedApprover()
            .Approve("refund_order")
            .Reject("Too large.")
            .Modify(new Dictionary<string, object?> { ["amount"] = 10 }, "refund_order");
        var first = await approver.DecideAsync("refund_order", TestContext.Current.CancellationToken);
        var second = await approver.DecideAsync("delete_account", TestContext.Current.CancellationToken);
        var third = await approver.DecideAsync("refund_order", TestContext.Current.CancellationToken);
        first.Kind.Should().Be(ScriptedApprovalKind.Approve);
        (second.Kind, second.Reason).Should().Be((ScriptedApprovalKind.Reject, "Too large."));
        (third.Kind, third.Arguments!["amount"]).Should().Be((ScriptedApprovalKind.Modify, (object?)10));
        approver.Requests.Should().Equal("refund_order", "delete_account", "refund_order");
        approver.Remaining.Should().Be(0);
        var unscripted = () => approver.DecideAsync("send_email", TestContext.Current.CancellationToken).AsTask();
        await unscripted.Should().ThrowAsync<InvalidOperationException>().WithMessage("*no decision scripted for a call of 'send_email'*");
    }

    [Fact]
    public async Task A_decision_scripted_for_a_tool_waits_for_that_tool()
    {
        var approver = new ScriptedApprover().Approve("b").Reject("no", "a");
        (await approver.DecideAsync("a", TestContext.Current.CancellationToken)).Kind.Should().Be(ScriptedApprovalKind.Reject);
        (await approver.DecideAsync("b", TestContext.Current.CancellationToken)).Kind.Should().Be(ScriptedApprovalKind.Approve);
    }

    [Fact]
    public async Task A_request_that_is_never_answered_waits_until_cancelled()
    {
        var approver = new ScriptedApprover().Never();
        using var cancel = new CancellationTokenSource();
        var decision = approver.DecideAsync("anything", cancel.Token).AsTask();
        await Task.Delay(20, TestContext.Current.CancellationToken);
        decision.IsCompleted.Should().BeFalse();
        await cancel.CancelAsync();
        await ((Func<Task>)(() => decision)).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void The_two_tenant_fixture_yields_two_tenants_whose_identifiers_differ()
    {
        var fixture = new TwoTenantFixture();
        fixture.First.Should().NotBe(fixture.Second);
        fixture.Tenants.Should().Equal(fixture.First, fixture.Second);
        fixture.Other(fixture.First).Should().Be(fixture.Second);
        fixture.Other(fixture.Second).Should().Be(fixture.First);
        new TwoTenantFixture("iso").First.Value.Should().StartWith("iso-a-");
        new TwoTenantFixture().First.Should().NotBe(fixture.First, "two fixtures over one store do not meet");
        var stranger = () => fixture.Other(new TenantId("someone-else"));
        stranger.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task The_host_is_single_tenant_with_the_given_tenant_and_one_clock()
    {
        var start = new DateTimeOffset(2027, 6, 1, 8, 0, 0, TimeSpan.Zero);
        await using var host = await AgentTestHost.Create().WithTenant("acme").StartingAt(start)
            .WithOptions(o => o.Limits.MaxSteps = 7)
            .WithServices(s => s.AddSingleton("marker"))
            .BuildAsync(TestContext.Current.CancellationToken);
        host.Tenant.Should().Be(new TenantId("acme"));
        host.Services.GetRequiredService<TimeProvider>().Should().BeSameAs(host.Time);
        host.Time.GetUtcNow().Should().Be(start);
        var options = host.Services.GetRequiredService<IOptions<PrismAgentsOptions>>().Value;
        (options.Tenancy.Mode, options.Tenancy.DefaultTenant, options.Limits.MaxSteps).Should().Be((TenancyMode.SingleTenant, "acme", 7));
        host.Services.GetRequiredService<string>().Should().Be("marker");
        host.Services.GetRequiredService<Prism.Gateway.IModelGateway>().Should().BeSameAs(host.Gateway);
        host.Request("m").Tenant.Should().Be("acme");
        host.Approver.Should().BeSameAs(host.Services.GetRequiredService<ScriptedApprover>());
    }

    [Fact]
    public async Task An_invalid_setting_fails_the_build_of_the_host()
    {
        var build = () => AgentTestHost.Create().WithOptions(o => o.Limits.MaxSteps = 0).BuildAsync(TestContext.Current.CancellationToken);
        await build.Should().ThrowAsync<AgentConfigurationException>().WithMessage("*Prism:Agents:Limits:MaxSteps*");
    }

    [Fact]
    public void The_doubles_refuse_nulls()
    {
        var builder = AgentTestHost.Create();
        ((Action)(() => builder.WithModel(" "))).Should().Throw<ArgumentException>();
        ((Action)(() => builder.WithTool(null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => builder.WithOptions(null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => builder.WithServices(null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => builder.WithTenant("a b"))).Should().Throw<FormatException>();
        ((Action)(() => _ = new FakeTool(""))).Should().Throw<ArgumentException>();
        ((Action)(() => new FakeTool("t").Returns(null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => new FakeTool("t").Fails(null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => new ScriptedApprover().Reject(null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => new ScriptedApprover().Modify(null!))).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task The_host_runs_an_agent_to_its_end_and_asserts_on_its_events_tool_calls_and_end_reason()
    {
        var refund = new FakeTool("refund_order", "Refunds an order.").Returns("Refunded.");
        await using var host = await AgentTestHost.Create()
            .WithModel("helper", ScriptedSteps.ToolCall("refund_order", new { order = "ORD-1", amount = 10 }), ScriptedSteps.Answer("Your order ORD-1 is refunded."))
            .WithTool(refund)
            .WithAgent("support", a => a.WithInstructions("Refund orders.").UseModel("scripted/helper").AddTool(refund, ToolRisk.ReadOnly))
            .BuildAsync(TestContext.Current.CancellationToken);

        var run = await host.RunAsync("support", "Refund order ORD-1.", TestContext.Current.CancellationToken);

        run.ShouldHaveEndedWith(RunEndReason.Completed).ShouldHaveCalled("refund_order").ShouldHaveCalled("refund_order", new { order = "ORD-1" }, times: 1).ShouldNotHaveCalled("delete_account");
        run.ShouldHaveEmitted<ToolCompletedEvent>(e => e.Tool == "refund_order").Outcome.Should().Be(ToolCallOutcome.Succeeded);
        run.ShouldHaveEmitted<RunEndedEvent>();
        (run.Status, run.Output, run.Events[0].Type).Should().Be((RunStatus.Completed, "Your order ORD-1 is refunded.", "run.started"));
        run.ToolCalls.Should().ContainSingle().Which.Result!.ToString().Should().Contain("Refunded.");
        run.ToString().Should().Contain("refund_order").And.Contain("Completed");

        ((Action)(() => run.ShouldHaveEndedWith(RunEndReason.StepLimit))).Should().Throw<AgentTestAssertionException>().WithMessage("Expected the run to end with StepLimit, but it ended with Completed*");
        ((Action)(() => run.ShouldHaveCalled("refund_order", new { order = "ORD-2" }))).Should().Throw<AgentTestAssertionException>().WithMessage("*'refund_order' with {\"order\":\"ORD-2\"}*found 0*");
        ((Action)(() => run.ShouldHaveCalled("refund_order", new { missing = 1 }))).Should().Throw<AgentTestAssertionException>();
        ((Action)(() => run.ShouldHaveCalled("refund_order", "not an object"))).Should().Throw<AgentTestAssertionException>();
        ((Action)(() => run.ShouldNotHaveCalled("refund_order"))).Should().Throw<AgentTestAssertionException>().WithMessage("Expected 0 call(s)*");
        ((Action)(() => run.ShouldHaveEmitted<ApprovalRequestedEvent>())).Should().Throw<AgentTestAssertionException>().WithMessage("*ApprovalRequestedEvent*");
        ((Action)(() => run.ShouldHaveEmitted<ToolCompletedEvent>(e => e.Tool == "x"))).Should().Throw<AgentTestAssertionException>().WithMessage("*matches the condition*");
        _ = new AgentTestAssertionException();
        new AgentTestAssertionException("m", new InvalidOperationException()).InnerException.Should().NotBeNull();
        host.VerifyReplay();
        host.Cassette.Should().BeNull();
        host.PostgreSqlConnectionString.Should().BeNull();
        var save = () => host.SaveCassetteAsync(cancellationToken: TestContext.Current.CancellationToken);
        await save.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task The_host_takes_an_approver_of_the_tests_and_advances_its_clock()
    {
        var approver = new ScriptedApprover().Reject("Too large.", "refund_order");
        var refund = new FakeTool("refund_order", "Refunds an order.").Returns("Refunded.");
        var start = new DateTimeOffset(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
        await using var host = await AgentTestHost.Create()
            .StartingAt(start)
            .WithApprover(approver)
            .WithModel("helper", ScriptedSteps.ToolCall("refund_order", new { order = "ORD-1" }), ScriptedSteps.Answer("I could not refund it."))
            .WithTool(refund)
            .WithAgent("support", a => a.WithInstructions("Refund orders.").UseModel("scripted/helper").AddTool(refund, ToolRisk.StateChanging)
                .RequireApproval(r => r.ForTool("refund_order").AssignTo("group:leads")))
            .BuildAsync(TestContext.Current.CancellationToken);

        var run = await host.RunAsync("support", "Refund order ORD-1.", TestContext.Current.CancellationToken);

        host.Approver.Should().BeSameAs(approver);
        approver.Requests.Should().Equal("refund_order");
        refund.Calls.Should().BeEmpty("the approver of the test rejected the call");
        run.ShouldHaveEndedWith(RunEndReason.Completed);
        host.Advance(TimeSpan.FromHours(2));
        host.Time.GetUtcNow().Should().Be(start + TimeSpan.FromHours(2));
    }

    [Fact]
    public void The_additions_refuse_nulls()
    {
        var builder = AgentTestHost.Create();
        ((Action)(() => builder.WithCassette((AgentCassette)null!, CassetteMode.Replay))).Should().Throw<ArgumentNullException>();
        ((Action)(() => builder.WithCassette(" ", CassetteMode.Replay))).Should().Throw<ArgumentException>();
        ((Action)(() => builder.WithTools((RecordingToolSet)null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => builder.WithTools((ReplayToolSet)null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => builder.WithApprover(null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => builder.WithPostgreSql(image: " "))).Should().Throw<ArgumentException>();
        ((Action)(() => builder.WithComposition(null!))).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task A_host_s_composition_registers_its_agents_and_the_test_host_s_models_answer_them()
    {
        // WP-8.7: the evaluation of a host's agents composes them on the test host; a gateway the composition registers is replaced.
        var foreign = Substitute.For<Prism.Gateway.IModelGateway>();
        await using var host = await AgentTestHost.Create()
            .WithModel("helper", ScriptedSteps.Answer("From the test host."))
            .WithComposition(b =>
            {
                b.Services.AddSingleton(foreign);
                b.AddAgent("composed", a => a.WithInstructions("Answer.").UseModel("scripted/helper"));
            })
            .BuildAsync(TestContext.Current.CancellationToken);

        var run = await host.RunAsync("composed", "Hello.", TestContext.Current.CancellationToken);

        run.Output.Should().Be("From the test host.");
        host.Gateway.Should().NotBeSameAs(foreign);
        foreign.ReceivedCalls().Should().BeEmpty();
    }
}
