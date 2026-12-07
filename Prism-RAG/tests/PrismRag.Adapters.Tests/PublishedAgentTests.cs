using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PrismRag.AI.Runs;
using PrismRag.SharedKernel;

namespace PrismRag.Adapters.Tests;

/// <summary>
/// A published agent as an Agent Framework agent: a run through the Agents module's completions, its answer and
/// reasoning as updates, its session the caller's, and a failure as an exception with the run's code.
/// </summary>
[Trait("Category", "Unit")]
public sealed class PublishedAgentTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_run__answers_with_the_text__keeps_the_reasoning__and_records_the_run()
    {
        var completions = new FakeCompletions
        {
            Script = run =>
                [
                    FakeCompletions.Event(run, 1, RunEventTypes.ReasoningDelta, new { text = "Thinking." }),
                    FakeCompletions.Event(run, 2, RunEventTypes.ContentDelta, new { text = "Open " }),
                    FakeCompletions.Event(run, 3, RunEventTypes.ContentDelta, new { text = "9 to 5." }),
                    FakeCompletions.Event(run, 4, RunEventTypes.RunCompleted, new { }),
                ],
        };
        var agent = new PublishedAgent(FakeCompletions.Agent, "Helpdesk", "Answers.", completions);

        var response = await agent.RunAsync([new ChatMessage(ChatRole.System, "ignored"), new ChatMessage(ChatRole.User, "When are you open?")], cancellationToken: Cancellation);

        response.Text.Should().Be("Open 9 to 5.");
        response.Messages.SelectMany(message => message.Contents).OfType<TextReasoningContent>().Single().Text.Should().Be("Thinking.");
        response.AgentId.Should().Be(FakeCompletions.Agent.ToString());
        (agent.Name, agent.Description, agent.Id).Should().Be(("Helpdesk", "Answers.", FakeCompletions.Agent.ToString()));
        completions.Started.Should().ContainSingle().Which.Query.Should().Be("When are you open?");
        completions.Recorded.Should().ContainSingle();
    }

    [Fact]
    public async Task A_session__carries_the_callers_session_into_the_next_run__and_survives_serialisation()
    {
        var completions = new FakeCompletions();
        var agent = new PublishedAgent(FakeCompletions.Agent, null, null, completions);
        var session = await agent.CreateSessionAsync(Cancellation);

        await agent.RunAsync("First", session, cancellationToken: Cancellation);
        var saved = await agent.SerializeSessionAsync(session, cancellationToken: Cancellation);
        var restored = await agent.DeserializeSessionAsync(saved, cancellationToken: Cancellation);
        await agent.RunAsync("Second", restored, cancellationToken: Cancellation);
        var empty = await agent.DeserializeSessionAsync(JsonSerializer.SerializeToElement("not an object"), cancellationToken: Cancellation);
        var fresh = await agent.SerializeSessionAsync(await agent.CreateSessionAsync(Cancellation), cancellationToken: Cancellation);

        completions.Started[0].Session.Should().BeNull();
        completions.Started[1].Session.Should().Be(((PublishedAgentSession)session).SessionId);
        ((PublishedAgentSession)empty).SessionId.Should().BeNull();
        fresh.GetProperty("sessionId").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Without_a_user_question__or_when_the_run_cannot_start_or_fails__the_run_throws_with_the_code()
    {
        var completions = new FakeCompletions();
        var agent = new PublishedAgent(FakeCompletions.Agent, "Helpdesk", null, completions);

        var noQuestion = () => agent.RunAsync([new ChatMessage(ChatRole.Assistant, "Hello")], cancellationToken: Cancellation);
        (await noQuestion.Should().ThrowAsync<PublishedAgentException>()).Which.Code.Should().Be(PublishedAgentException.QueryRequired);

        completions.StartFailure = Error.NotFound("agent.not_found", "No such agent.");
        var refused = () => agent.RunAsync("Hi", cancellationToken: Cancellation);
        (await refused.Should().ThrowAsync<PublishedAgentException>()).Which.Code.Should().Be("agent.not_found");

        completions.StartFailure = null;
        completions.Script = run => [FakeCompletions.Event(run, 1, RunEventTypes.RunCancelled, new { title = "Cancelled." })];
        var cancelled = () => agent.RunAsync("Hi", cancellationToken: Cancellation);
        var thrown = (await cancelled.Should().ThrowAsync<PublishedAgentException>()).Which;
        (thrown.Code, thrown.Message).Should().Be((RunEventTypes.RunCancelled, "Cancelled."));
        completions.Recorded.Should().ContainSingle("a run that ended is recorded even when it failed");
    }

    [Fact]
    public async Task A_run_that_waits_for_approval__ends_with_a_message_naming_the_request__marked_as_pending()
    {
        var completions = new FakeCompletions { Script = run => [FakeCompletions.Event(run, 1, RunEventTypes.ApprovalRequested, new { requestId = "req-9", data = new { title = "Send the email?" } })] };
        var agent = new PublishedAgent(FakeCompletions.Agent, null, null, completions);

        var updates = new List<AgentResponseUpdate>();
        await foreach (var update in agent.RunStreamingAsync("Send it", cancellationToken: Cancellation))
        {
            updates.Add(update);
        }

        var last = updates.Should().ContainSingle().Subject;
        last.Text.Should().Contain("an approval").And.Contain("Send the email?").And.Contain("req-9").And.Contain("/approvals");
        last.AdditionalProperties.Should().ContainKey(PublishedAgent.PendingRequestProperty);
    }

    [Fact]
    public void The_exception__has_the_standard_constructors()
    {
        new PublishedAgentException().Code.Should().BeNull();
        new PublishedAgentException("a").Message.Should().Be("a");
        new PublishedAgentException("b", new InvalidOperationException("c")).InnerException!.Message.Should().Be("c");
    }
}
