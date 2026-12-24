using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tools;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.10, <c>AskUserTests</c> (design 08, section 4.6; HIL-4): on the Prism AI Workflow host, a call of <c>ask_user</c> parks the run
/// as waiting for input, with the question; the answer, through <c>IRunControl</c>, resumes it and reaches the model as the call's result; a
/// second answer and another user are refused; and the question survives the loss of the process that asked it.</summary>
[Trait("Category", "Component")]
public sealed class AskUserTests
{
    private static Task<AgentRig> RigAsync() => AgentRig.StartAsync(
        [ScriptedSteps.ToolCall(RuntimeTools.AskUserName, new { question = "Which order do you mean?", answer_schema = new { type = "string" } }, "q1"),
         ScriptedSteps.Answer("Order 42 is refunded.")]);

    [Fact]
    public async Task A_question_parks_the_run_and_the_answer_resumes_it_as_the_calls_result()
    {
        await using var rig = await RigAsync();
        var handle = await rig.StartRunAsync("Refund my order.");

        var request = (await rig.ParkedAsync(handle.Id, RunStatus.WaitingForInput)).Pending.Single();
        (request.Kind, request.Question).Should().Be((PendingRequestKind.Input, "Which order do you mean?"));
        var invalid = async () => await rig.Control.AnswerAsync(Callers.Of("cust-1", []), handle.Id, request.RequestId, JsonElement.Parse("42"), Runs.Ct);
        (await invalid.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ToolArgumentsInvalid, "the answer must match the question's schema");

        await rig.Control.AnswerAsync(Callers.Of("cust-1", []), handle.Id, request.RequestId, JsonElement.Parse("\"42\""), Runs.Ct);

        var result = await rig.ResultAsync(handle);
        (result.Status, result.Output).Should().Be((RunStatus.Completed, "Order 42 is refunded."));
        var call = await rig.CallAsync(handle.Id, "q1");
        (call.Verdict, call.State, call.Result!.Value.GetString()).Should().Be((ToolVerdict.Input, ToolCallState.Completed, "42"));
        (await rig.ToolResultsAsync(handle)).Should().ContainSingle().Which.Should().Contain("42", "the model reads the answer as the tool's result");
        var events = (await Runs.EventsAsync(rig.Host, handle.Id)).Select(e => e.Event).ToList();
        events.OfType<InputRequestedEvent>().Should().ContainSingle().Which.Question.Should().Be("Which order do you mean?");
        events.OfType<InputReceivedEvent>().Should().ContainSingle().Which.AnsweredBy.Should().Be("cust-1");
    }

    [Fact]
    public async Task A_second_answer_is_refused_and_another_user_needs_the_permission()
    {
        await using var rig = await RigAsync();
        var handle = await rig.StartRunAsync("Refund my order.");
        var request = (await rig.ParkedAsync(handle.Id, RunStatus.WaitingForInput)).Pending.Single();

        var other = async () => await rig.Control.AnswerAsync(Callers.Of("mallory", []), handle.Id, request.RequestId, JsonElement.Parse("\"7\""), Runs.Ct);
        await other.Should().ThrowAsync<PermissionDeniedException>("another user needs runs.answer");
        await rig.Control.AnswerAsync(Callers.Of("agent-desk", [Permissions.RunsAnswer]), handle.Id, request.RequestId, JsonElement.Parse("\"42\""), Runs.Ct);
        await Runs.UntilAsync(() => rig.CallAsync(handle.Id, "q1"), c => c.IsSettled);

        var again = async () => await rig.Control.AnswerAsync(Callers.Of("cust-1", []), handle.Id, request.RequestId, JsonElement.Parse("\"43\""), Runs.Ct);

        (await again.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().BeOneOf(AgentErrorCodes.RunAlreadyAnswered, AgentErrorCodes.RunAlreadyEnded);
        (await rig.ResultAsync(handle)).Status.Should().Be(RunStatus.Completed);
        (await rig.CallAsync(handle.Id, "q1")).Result!.Value.GetString().Should().Be("42", "the first answer stands");
    }

    [Fact]
    public async Task A_question_nobody_answers_in_time_is_answered_by_the_hosts_sweep_and_the_run_goes_on()
    {
        await using var rig = await AgentRig.StartAsync(
            [ScriptedSteps.ToolCall(RuntimeTools.AskUserName, new { question = "Which order do you mean?" }, "q1"), ScriptedSteps.Answer("I could not tell which order.")],
            configure: o =>
            {
                var agents = o.Agents;
                o.Agents = a =>
                {
                    agents?.Invoke(a);
                    a.Approvals.QuestionExpiry = TimeSpan.FromSeconds(1);
                };
            });
        var handle = await rig.StartRunAsync("Refund my order.");
        var request = (await rig.ParkedAsync(handle.Id, RunStatus.WaitingForInput)).Pending.Single();
        request.ExpiresAt.Should().NotBeNull("the question has a time limit");
        var sweep = rig.Process.Services.GetRequiredService<QuestionExpirySweep>();

        // The limit is on the system clock, as Prism AI Workflow runs: the sweep answers once it has passed.
        await Runs.UntilAsync(async () => await sweep.SweepOnceAsync(Runs.Ct) > 0 || (await rig.CallAsync(handle.Id, "q1")).IsSettled, answered => answered);

        var result = await rig.ResultAsync(handle);
        result.Status.Should().Be(RunStatus.Completed);
        (await rig.CallAsync(handle.Id, "q1")).Result!.Value.GetString().Should().Be("No answer was given in time.");
        var events = (await Runs.EventsAsync(rig.Host, handle.Id)).Select(e => e.Event).ToList();
        events.OfType<InputRequestedEvent>().Should().ContainSingle().Which.ExpiresAt.Should().Be(request.ExpiresAt);
        events.OfType<InputReceivedEvent>().Should().ContainSingle().Which.AnsweredBy.Should().Be(AgentTurnExecutor.ExpiryDecider);
        (await sweep.SweepOnceAsync(Runs.Ct)).Should().Be(0, "nothing is left to answer");
    }

    [Fact]
    public async Task The_question_survives_the_loss_of_the_process_that_asked_it()
    {
        await using var rig = await RigAsync();
        var handle = await rig.StartRunAsync("Refund my order.");
        var request = (await rig.ParkedAsync(handle.Id, RunStatus.WaitingForInput)).Pending.Single();
        rig.Process.Kill();

        var second = await rig.StartProcessAsync("b");
        (await rig.ParkedAsync(handle.Id, RunStatus.WaitingForInput, second.Host)).Pending.Single().Question.Should().Be("Which order do you mean?");
        await second.Host.AnswerAsync(Runs.Tenant, handle.Id, new RequestAnswer(request.RequestId, null, JsonElement.Parse("\"42\""), "cust-1", DateTimeOffset.UtcNow), Runs.Ct);

        await Runs.EndedAsync(second.Host, handle.Id);
        (await rig.CallAsync(handle.Id, "q1", process: second)).Result!.Value.GetString().Should().Be("42");
    }
}
