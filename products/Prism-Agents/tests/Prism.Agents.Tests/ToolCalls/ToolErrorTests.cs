using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.3: a tool's failure is a result (design 06, section 4.3; TOOL-3). A tool that throws gives the model a safe message and the
/// run goes on; the exception's detail goes to the log under the error's identifier and never to the model, unless the tool wrote it for the
/// model as a <see cref="ToolException"/>; a tool marked <c>ErrorsEndRun</c> ends the run with <c>ToolFailed</c>.</summary>
[Trait("Category", "Component")]
public sealed class ToolErrorTests
{
    [Fact]
    public async Task A_tool_that_throws_yields_a_failed_result_with_a_safe_message_and_the_run_continues()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("It failed, sorry.")]);
        rig.Refund.Fails(new InvalidOperationException("secret-db.internal:5432 refused the connection for user admin"));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Finished>().Subject;

        outcome.Completion.Status.Should().Be(RunStatus.Completed, "a failed tool is a result the model reads, and the run goes on");
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.State, call.ErrorCode).Should().Be((ToolCallState.Failed, AgentErrorCodes.ToolFailed));
        var text = await rig.ResultTextAsync(cursor, "c1");
        text.Should().Be($"The tool failed. Error {cursor.Run}/0/c1#1.");
        text.Should().NotContain("secret-db").And.NotContain("admin");
    }

    [Fact]
    public async Task The_detail_is_logged_under_the_errors_identifier_and_not_sent_to_the_model()
    {
        var logs = new CapturedLogs();
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("It failed.")], host: h => h.LoggingTo(logs));
        rig.Refund.Fails(new InvalidOperationException("secret-db.internal:5432 refused the connection"));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var logged = logs.Records.Should().Contain(r => r.Exception != null && r.Exception.Message.Contains("secret-db", StringComparison.Ordinal)).Subject;
        logged.Message.Should().Contain($"{cursor.Run}/0/c1#1", "the log is found from the identifier the model was given");
        rig.Model.Requests[^1].Messages.SelectMany(m => m.Contents).Select(c => c.ToString()).Should().NotContain(t => t != null && t.Contains("secret-db", StringComparison.Ordinal));
        (await rig.HistoryAsync(cursor)).Should().NotContain(m => m.Text.Contains("secret-db", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_tool_exception_gives_the_model_its_message_and_is_recorded_with_its_code()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("No such order.")]);
        rig.Refund.Fails(new ToolException("Order 42 does not exist.", "orders.not_found", new InvalidOperationException("row not found in orders_v2")));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.State, call.ErrorCode).Should().Be((ToolCallState.Failed, "orders.not_found"));
        (await rig.ResultTextAsync(cursor, "c1")).Should().Be("Order 42 does not exist.");
    }

    [Fact]
    public async Task A_tool_exception_without_a_code_is_recorded_as_tool_failed()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("No.")]);
        rig.Refund.Fails(new ToolException("The refund window has closed."));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        (await rig.StepAsync(cursor, 0))!.Calls.Single().ErrorCode.Should().Be(AgentErrorCodes.ToolFailed);
        (await rig.ResultTextAsync(cursor, "c1")).Should().Be("The refund window has closed.");
    }

    [Fact]
    public async Task A_failed_tool_marked_ErrorsEndRun_ends_the_run_with_ToolFailed()
    {
        var charge = new FakeTool("charge_card", "Charges a card.").Fails(new ToolException("The card was declined.", "card.declined"));
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("charge_card", new { amount = 10 }, "c1"), ScriptedSteps.Answer("unused")],
            a => a.AddTool(charge, ToolRisk.StateChanging, o => o.ErrorsEndRun = true), h => h.WithTool(charge));
        var cursor = await rig.StartAsync();

        var finished = (await rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Finished>().Subject;

        (finished.Completion.Status, finished.Completion.Reason, finished.Completion.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.ToolFailed, AgentErrorCodes.ToolFailed));
        rig.ModelCalls.Should().Be(1, "the model is not asked again once the run has ended");
    }

    [Fact]
    public void A_tool_exception_refuses_an_empty_message_or_code()
    {
        var empty = () => new ToolException(" ");
        var noCode = () => new ToolException("Declined.", " ");
        var transient = new ToolTransientException("Busy.", "orders.busy");

        empty.Should().Throw<ArgumentException>();
        noCode.Should().Throw<ArgumentException>();
        (transient.Message, transient.Code).Should().Be(("Busy.", "orders.busy"));
        new ToolTransientException("Busy.").Code.Should().Be(AgentErrorCodes.ToolFailed);
    }
}
