using Microsoft.Extensions.AI;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Hosting;
using Prism.Gateway;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Events;

/// <summary>WP-1.9: the result of a run (design 04, section 7.3; AGT-10): what each end carries, totals that are the sum of the steps, and a
/// result read later that equals the one returned; a caller who streamed a run reads the same content in its result.</summary>
[Trait("Category", "Component")]
public sealed class RunResultTests
{
    [Fact]
    public async Task A_completed_run_carries_its_output_usage_messages_and_events()
    {
        await using var rig = await RigAsync([Find("42").WithUsage(100, 10), ScriptedSteps.Answer("It shipped on Monday.").WithUsage(150, 20)], runHost: true);

        var result = await rig.Host.Runner.RunAsync(Request(), Ct);

        (result.Status, result.EndReason, result.Output, result.Error, result.Steps).Should().Be((RunStatus.Completed, RunEndReason.Completed, "It shipped on Monday.", (AgentError?)null, 2));
        result.ModelCalls.Select(c => (c.Step, c.Usage.InputTokens, c.Usage.OutputTokens)).Should().Equal((0, 100L, 10L), (1, 150L, 20L));
        result.ModelCalls.Should().OnlyContain(c => c.Agent == "support" && c.Attempts == 1);
        result.Messages.Select(m => m.Role).Should().Equal(ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant);
        (await result.Events.CollectAsync()).Select(e => e.Type).Should().StartWith("run.started").And.EndWith("run.completed");
    }

    [Fact]
    public async Task The_totals_are_the_sum_of_the_steps()
    {
        await using var rig = await RigAsync([Find("1").WithUsage(100, 10), Find("2").WithUsage(200, 20), ScriptedSteps.Answer("Done.").WithUsage(300, 30)],
            host: h => h.WithModelGateway(g => g.WithPrices("scripted/helper", inputPerMillion: 1m, outputPerMillion: 2m)), runHost: true);

        var result = await rig.Host.Runner.RunAsync(Request(), Ct);

        (result.Usage.ModelCalls, result.Usage.InputTokens, result.Usage.OutputTokens, result.Usage.TotalTokens).Should().Be((3, 600L, 60L, 660L));
        result.Usage.InputTokens.Should().Be(result.ModelCalls.Sum(c => c.Usage.InputTokens ?? 0));
        result.EstimatedCost.Should().Be(result.ModelCalls.Sum(c => c.Usage.Cost!.Value)).And.Be(0.00072m);
        result.Currency.Should().NotBeNull();
    }

    [Fact]
    public async Task An_unpriced_call_makes_the_runs_cost_unknown()
    {
        await using var rig = await RigAsync([Find("1").WithUsage(100, 10), ScriptedSteps.Answer("Done.").WithUsage(100, 10)], runHost: true);

        var result = await rig.Host.Runner.RunAsync(Request(), Ct);

        result.EstimatedCost.Should().BeNull("a model with no price has an unknown cost, and so has the run");
    }

    [Fact]
    public async Task A_failed_run_carries_its_reason_its_error_and_what_it_produced()
    {
        await using var rig = await RigAsync([Find("42").WithUsage(100, 10), ScriptedResponse.Failing(new ModelRequestException("400", null, null))], runHost: true);

        var result = await rig.Host.Runner.RunAsync(Request(), Ct);

        (result.Status, result.EndReason, result.Error!.Code, result.Output).Should().Be((RunStatus.Failed, RunEndReason.ModelFailed, AgentErrorCodes.ModelBadRequest, (string?)null));
        (result.Steps, result.ModelCalls.Count, result.Usage.InputTokens).Should().Be((1, 1, 100L), "a failed run keeps what it produced");
        result.Messages.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_cancelled_run_says_so()
    {
        await using var rig = await RigAsync([Find("42"), ScriptedSteps.Answer("unused")], runHost: true);
        rig.Find.Blocks();
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);
        await WaitUntilAsync(() => rig.Find.Calls.Count == 1);

        await handle.CancelAsync(null, Ct);
        var result = await handle.WaitAsync(Ct);

        (result.Status, result.EndReason, result.Error!.Code).Should().Be((RunStatus.Cancelled, RunEndReason.Cancelled, AgentErrorCodes.RunCancelled));
    }

    [Fact]
    public async Task A_result_read_later_equals_the_one_returned()
    {
        await using var rig = await RigAsync([Find("42").WithUsage(100, 10), ScriptedSteps.Answer("It shipped.").WithUsage(150, 20)], runHost: true);
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);
        var returned = await handle.WaitAsync(Ct);

        var attached = await rig.Host.Runner.AttachAsync(handle.Tenant, handle.Id, Ct);
        var later = await attached.WaitAsync(Ct);

        later.Should().BeEquivalentTo(returned, o => o.Excluding(r => r.Events).Excluding(r => r.Messages));
        later.Messages.Select(m => (m.Role, m.Text)).Should().Equal(returned.Messages.Select(m => (m.Role, m.Text)));
        (await later.Events.CollectAsync()).Select(e => e.Id).Should().Equal((await returned.Events.CollectAsync()).Select(e => e.Id));
    }

    [Fact]
    public async Task A_caller_who_streamed_a_run_reads_the_same_content_in_its_result()
    {
        await using var rig = await RigAsync([Find("42"), new ScriptedResponse { Text = "It shipped on Monday.", ChunkSize = 3 }], runHost: true);

        var streamed = await rig.Host.Runner.RunStreamingAsync(Request(), Ct).CollectAsync();
        var run = streamed[0].Run;
        var result = await (await rig.Host.Runner.AttachAsync(rig.Host.Tenant, run, Ct)).WaitAsync(Ct);

        string.Concat(streamed.OfType<Prism.Agents.Events.ContentDeltaEvent>().Select(d => d.Text)).Should().Be(result.Output);
        streamed.Where(e => !e.IsTransient).Select(e => e.Id).Should().Equal((await result.Events.CollectAsync()).Select(e => e.Id));
        var ended = streamed[^1].Should().BeOfType<Prism.Agents.Events.RunEndedEvent>().Which;
        ended.Usage.Should().BeEquivalentTo(result.Usage);
    }

    [Fact]
    public async Task Attaching_to_a_run_the_tenant_does_not_have_is_refused()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], runHost: true);

        var attach = async () => await rig.Host.Runner.AttachAsync(rig.Host.Tenant, RunId.New(TimeProvider.System), Ct);

        (await attach.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotFound);
    }
}
