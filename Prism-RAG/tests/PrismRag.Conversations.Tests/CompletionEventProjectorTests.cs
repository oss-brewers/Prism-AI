using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Conversations.Completions;
using PrismRag.Conversations.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Tests;

/// <summary>Agent updates as completion events (product document 05, section 4.1), and the run that keeps them.</summary>
[Trait("Category", "Unit")]
public sealed class CompletionEventProjectorTests
{
    private static AgentResponseUpdate Update(params AIContent[] contents) => new(ChatRole.Assistant, [.. contents]);

    [Fact]
    public void A_text_update__is_a_content_delta()
    {
        var projector = new CompletionEventProjector();

        var events = projector.Project(Update(new TextContent("Hello"))).ToList();

        events.Should().ContainSingle().Which.Should().Be((CompletionEvents.ContentDelta, new CompletionEvent { Text = "Hello" }));
        projector.Text.Should().Be("Hello");
        projector.Reasoning.Should().BeNull();
    }

    [Fact]
    public void Reasoning__is_a_reasoning_delta_only__and_never_part_of_the_answer()
    {
        var projector = new CompletionEventProjector();

        var events = projector.Project(Update(new TextReasoningContent("Thinking"), new TextContent("Answer"))).ToList();

        events.Select(item => item.Name).Should().Equal(CompletionEvents.ReasoningDelta, CompletionEvents.ContentDelta);
        events[0].Data.Text.Should().Be("Thinking");
        projector.Text.Should().Be("Answer");
        projector.Reasoning.Should().Be("Thinking");
    }

    [Fact]
    public void Usage__of_every_call_is_added_up__and_gives_no_event_of_its_own()
    {
        var projector = new CompletionEventProjector();

        var first = projector.Project(Update(new UsageContent(new UsageDetails { InputTokenCount = 10, OutputTokenCount = 2, CachedInputTokenCount = 4, ReasoningTokenCount = 1 }))).ToList();
        _ = projector.Project(Update(new UsageContent(new UsageDetails { InputTokenCount = 5, OutputTokenCount = 3 }))).ToList();
        projector.Add(null);

        first.Should().BeEmpty();
        projector.Usage.Should().Be(new CompletionUsage(15, 5, 4, 1));
    }

    [Fact]
    public void Empty_text__and_control_characters__are_left_out()
    {
        var projector = new CompletionEventProjector();

        var events = projector.Project(Update(new TextContent(string.Empty), new TextContent("A\u0000B\u0007\tC\n"), new TextReasoningContent(string.Empty))).ToList();

        events.Should().ContainSingle().Which.Data.Text.Should().Be("AB\tC\n");
    }

    [Fact]
    public void The_finish_reason__is_the_last_one_the_model_gave__and_an_empty_response_stops()
    {
        var projector = new CompletionEventProjector();

        _ = projector.Project(new AgentResponseUpdate(ChatRole.Assistant, "x") { FinishReason = ChatFinishReason.Length }).ToList();
        var length = projector.FinishReason;
        projector.Answer("Fixed\u0001 text.");

        length.Should().Be("length");
        projector.FinishReason.Should().Be("stop");
        projector.Text.Should().Be("Fixed text.");
    }

    [Fact]
    public void Markdown_and_tags__are_kept_as_text()
    {
        OutputSanitizer.Clean("**bold** <b>tag</b> `code`").Should().Be("**bold** <b>tag</b> `code`");
        FluentActions.Invoking(() => OutputSanitizer.Clean(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new CompletionEventProjector().Project(null!).ToList()).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task A_run__numbers_its_events_from_one__carries_the_schema_version__and_replays_after_an_id()
    {
        using var run = new CompletionRun(ConversationId.New(), AssistantId.New(), UserId.New(), new FakeTimeProvider(), TimeSpan.FromSeconds(1));

        run.Add(CompletionEvents.Started, new CompletionEvent { Mode = "naive" });
        run.Add(CompletionEvents.ContentDelta, new CompletionEvent { Text = "Hi" });
        run.Add(CompletionEvents.Completed, new CompletionEvent { FinishReason = "stop" });
        run.Finish(new Contracts.CompletionResponse(null!, null!, null!));
        var replayed = new List<string>();
        await foreach (var item in run.ReadAsync(1, TestContext.Current.CancellationToken))
        {
            replayed.Add(item.Id);
        }

        run.Events.Select(item => item.Id).Should().Equal("1", "2", "3");
        run.Events.Should().OnlyContain(item => JsonDocument.Parse(item.Data).RootElement.GetProperty("schemaVersion").GetInt32() == CompletionEvents.SchemaVersion);
        JsonDocument.Parse(run.Events[1].Data).RootElement.TryGetProperty("mode", out _).Should().BeFalse("fields an event does not carry are left out");
        replayed.Should().Equal("2", "3");
    }

    [Fact]
    public async Task A_run_no_one_reads__is_cancelled_after_the_grace_period__unless_a_reader_comes_back()
    {
        var time = new FakeTimeProvider();
        using var run = new CompletionRun(ConversationId.New(), AssistantId.New(), UserId.New(), time, TimeSpan.FromSeconds(5));
        using (var leaving = new CancellationTokenSource())
        {
            var reading = Read(run, leaving.Token);
            await Task.Yield();
            await leaving.CancelAsync();
            await FluentActions.Awaiting(() => reading).Should().ThrowAsync<OperationCanceledException>();
        }

        time.Advance(TimeSpan.FromSeconds(4));
        using var back = new CancellationTokenSource();
        var again = Read(run, back.Token);
        await Task.Yield();
        time.Advance(TimeSpan.FromSeconds(10));
        run.Cancellation.IsCancellationRequested.Should().BeFalse("a reader came back in time");

        await back.CancelAsync();
        await FluentActions.Awaiting(() => again).Should().ThrowAsync<OperationCanceledException>();
        time.Advance(TimeSpan.FromSeconds(5));
        run.Cancellation.IsCancellationRequested.Should().BeTrue();
    }

    [Fact]
    public void Runs__allow_one_answer_a_conversation_at_a_time__and_find_only_the_users_own()
    {
        var time = new FakeTimeProvider();
        var runs = new CompletionRuns(time, Options.Create(new CompletionOptions { Retention = TimeSpan.FromMinutes(1) }));
        var conversation = ConversationId.New();
        var assistant = AssistantId.New();
        var user = UserId.New();

        var first = runs.TryBegin(conversation, assistant, user);
        var second = runs.TryBegin(conversation, assistant, user);

        first.Should().NotBeNull();
        second.Should().BeNull();
        runs.IsRunning(conversation).Should().BeTrue();
        runs.Find(conversation, assistant, UserId.New()).Should().BeNull();
        runs.Find(conversation, AssistantId.New(), user).Should().BeNull();
        runs.Find(conversation, assistant, user).Should().BeSameAs(first);

        first!.Finish(PrismRag.SharedKernel.Error.Conflict(CompletionErrors.Cancelled, "Cancelled."));
        runs.Retire(first);
        runs.IsRunning(conversation).Should().BeFalse();
        runs.Find(conversation, assistant, user).Should().BeSameAs(first, "a finished answer is kept for reconnecting clients");
        var third = runs.TryBegin(conversation, assistant, user);
        third.Should().NotBeNull("a finished answer gives way to a new one");
        time.Advance(TimeSpan.FromMinutes(2));
        runs.Find(conversation, assistant, user).Should().BeSameAs(third, "retiring the old run leaves the new one");
    }

    private static async Task Read(CompletionRun run, CancellationToken cancellationToken)
    {
        await foreach (var _ in run.ReadAsync(0, cancellationToken))
        {
        }
    }
}
