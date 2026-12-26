using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.AI.Conversations;
using PrismRag.Client;
using PrismRag.Conversations.Application;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;

namespace PrismRag.Conversations.Tests;

/// <summary>What the conversation tests share: an assistant with a conversation, and exchanges written as the completion service will write them.</summary>
internal static class ConversationSeeds
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static async Task<UserId> UserIdAsync(PrismRagClient client)
    {
        var (_, me, _) = await ConversationsHost.SendAsync(client, HttpMethod.Get, "api/v1/me");
        return UserId.Parse(me.GetProperty("id").GetString()!);
    }

    public static async Task<string> AssistantAsync(PrismRagClient client, string name = "Helper")
    {
        var (status, body, _) = await ConversationsHost.SendAsync(client, HttpMethod.Post, "api/v1/assistants", new { name });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetString()!;
    }

    public static async Task<string> ConversationAsync(PrismRagClient client, string assistant, string? title = null)
    {
        var (status, body, _) = await ConversationsHost.SendAsync(client, HttpMethod.Post, $"api/v1/assistants/{assistant}/conversations", title is null ? new { } : new { title });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetString()!;
    }

    /// <summary>Adds a question and its answer, at the time given, as the user.</summary>
    public static async Task<(Guid Question, Guid Answer)> ExchangeAsync(ConversationsHost fixture, UserId user, string conversation, string question, string answer, DateTimeOffset at)
    {
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team), user, WorkspaceRole.Owner);
        var context = scope.ServiceProvider.GetRequiredService<ConversationsDbContext>();
        var id = ConversationId.Parse(conversation);
        var found = await context.Conversations.Include(found => found.Messages.OrderBy(message => message.Seq)).SingleAsync(found => found.Id == id, Cancellation);
        var asked = found.AppendUser(IdFactory.System.NewGuid(), question, at).Value;
        var answered = found.AppendAssistant(IdFactory.System.NewGuid(), answer, "Reasoning.", "naive", new MessageUsage(12, 7), "stop", [], [], at.AddSeconds(1)).Value;
        await context.SaveChangesAsync(Cancellation);
        return (asked.Id, answered.Id);
    }

    public static string Path(string assistant, string? conversation = null, string? rest = null) =>
        $"api/v1/assistants/{assistant}/conversations{(conversation is null ? string.Empty : "/" + conversation)}{rest}";
}

/// <summary>Starting, listing, reading, renaming and deleting conversations, and feedback on answers, through the API (FR-CHAT-014, 015).</summary>
[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class ConversationCommandsTests(ConversationsHost fixture) : IClassFixture<ConversationsHost>
{
    private static DateTimeOffset _start => TimeProvider.System.GetUtcNow();

    [Fact]
    public async Task A_conversation__starts_untitled_or_with_the_title_given__and_reads_back_without_messages()
    {
        using var editor = await fixture.MemberAsync("editor");
        var assistant = await ConversationSeeds.AssistantAsync(editor);

        var (status, created, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Post, ConversationSeeds.Path(assistant), new { });
        var (_, titled, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Post, ConversationSeeds.Path(assistant), new { title = "Leave questions" });
        var (blank, blankBody, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Post, ConversationSeeds.Path(assistant), new { title = " " });
        var (_, read, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Get, ConversationSeeds.Path(assistant, created.GetProperty("id").GetString()));

        status.Should().Be(HttpStatusCode.Created, created.ToString());
        created.GetProperty("title").GetString().Should().Be("New conversation");
        created.GetProperty("assistant").GetString().Should().Be(assistant);
        created.GetProperty("messageCount").GetInt32().Should().Be(0);
        created.GetProperty("lastMessageAt").ValueKind.Should().Be(JsonValueKind.Null);
        titled.GetProperty("title").GetString().Should().Be("Leave questions");
        blank.Should().Be(HttpStatusCode.BadRequest);
        blankBody.GetProperty("code").GetString().Should().Be(ConversationsErrors.ConversationInvalid);
        read.GetProperty("conversation").GetProperty("id").GetString().Should().Be(created.GetProperty("id").GetString());
        read.GetProperty("messages").GetArrayLength().Should().Be(0);
        read.GetProperty("nextCursor").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task The_list__is_the_callers_conversations_with_the_assistant__the_most_recent_message_first__and_paged()
    {
        using var editor = await fixture.MemberAsync("editor");
        var user = await ConversationSeeds.UserIdAsync(editor);
        var assistant = await ConversationSeeds.AssistantAsync(editor);
        var other = await ConversationSeeds.AssistantAsync(editor, "Other");
        var older = await ConversationSeeds.ConversationAsync(editor, assistant, "Older");
        var newer = await ConversationSeeds.ConversationAsync(editor, assistant, "Newer");
        var silent = await ConversationSeeds.ConversationAsync(editor, assistant, "Silent");
        await ConversationSeeds.ConversationAsync(editor, other, "Elsewhere");
        await ConversationSeeds.ExchangeAsync(fixture, user, newer, "Q1", "A1", _start.AddMinutes(10));
        await ConversationSeeds.ExchangeAsync(fixture, user, older, "Q2", "A2", _start.AddMinutes(20));

        var (_, all, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Get, $"{ConversationSeeds.Path(assistant)}?includeTotal=true");
        var (_, first, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Get, $"{ConversationSeeds.Path(assistant)}?limit=2");
        var (_, second, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Get, $"{ConversationSeeds.Path(assistant)}?limit=2&cursor={Uri.EscapeDataString(first.GetProperty("nextCursor").GetString()!)}");

        // The conversation without messages counts from when it was started, which is before the times of the exchanges.
        Titles(all).Should().Equal("Older", "Newer", "Silent");
        all.GetProperty("total").GetInt64().Should().Be(3);
        Titles(first).Should().Equal("Older", "Newer");
        Titles(second).Should().Equal("Silent");
        second.GetProperty("nextCursor").ValueKind.Should().Be(JsonValueKind.Null);
        all.GetProperty("items")[0].GetProperty("messageCount").GetInt32().Should().Be(2);
        silent.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task A_conversation__reads_back_its_messages_oldest_first__paged__with_what_each_answer_carries()
    {
        using var editor = await fixture.MemberAsync("editor");
        var user = await ConversationSeeds.UserIdAsync(editor);
        var assistant = await ConversationSeeds.AssistantAsync(editor);
        var conversation = await ConversationSeeds.ConversationAsync(editor, assistant);
        await ConversationSeeds.ExchangeAsync(fixture, user, conversation, "First?", "First.", _start);
        await ConversationSeeds.ExchangeAsync(fixture, user, conversation, "Second?", "Second.", _start.AddMinutes(1));

        var (_, page, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Get, $"{ConversationSeeds.Path(assistant, conversation)}?limit=3");
        var (_, rest, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Get, $"{ConversationSeeds.Path(assistant, conversation)}?limit=3&cursor={Uri.EscapeDataString(page.GetProperty("nextCursor").GetString()!)}");

        var messages = page.GetProperty("messages").EnumerateArray().ToList();
        messages.Select(message => message.GetProperty("content").GetString()).Should().Equal("First?", "First.", "Second?");
        messages.Select(message => message.GetProperty("seq").GetInt32()).Should().Equal(1, 2, 3);
        messages[1].GetProperty("role").GetString().Should().Be("assistant");
        messages[1].GetProperty("reasoning").GetString().Should().Be("Reasoning.");
        messages[1].GetProperty("mode").GetString().Should().Be("naive");
        messages[1].GetProperty("usage").GetProperty("outputTokens").GetInt64().Should().Be(7);
        messages[1].GetProperty("finishReason").GetString().Should().Be("stop");
        rest.GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("content").GetString()).Should().Equal("Second.");
        rest.GetProperty("nextCursor").ValueKind.Should().Be(JsonValueKind.Null);
        page.GetProperty("conversation").GetProperty("messageCount").GetInt32().Should().Be(4);
    }

    [Fact]
    public async Task A_rename__changes_the_title__and_a_bad_title_is_refused()
    {
        using var editor = await fixture.MemberAsync("editor");
        var assistant = await ConversationSeeds.AssistantAsync(editor);
        var conversation = await ConversationSeeds.ConversationAsync(editor, assistant);

        var (status, renamed, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Patch, ConversationSeeds.Path(assistant, conversation), new { title = "  Expenses  " });
        var (tooLong, tooLongBody, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Patch, ConversationSeeds.Path(assistant, conversation), new { title = new string('t', 257) });

        status.Should().Be(HttpStatusCode.OK, renamed.ToString());
        renamed.GetProperty("title").GetString().Should().Be("Expenses");
        tooLong.Should().Be(HttpStatusCode.BadRequest);
        tooLongBody.GetProperty("errors").TryGetProperty("title", out _).Should().BeTrue();
    }

    [Fact]
    public async Task A_conversation_and_a_bulk_of_them__are_deleted__leaving_alone_those_that_are_not_the_callers()
    {
        using var editor = await fixture.MemberAsync("editor");
        var assistant = await ConversationSeeds.AssistantAsync(editor);
        var other = await ConversationSeeds.AssistantAsync(editor, "Other");
        var one = await ConversationSeeds.ConversationAsync(editor, assistant);
        var two = await ConversationSeeds.ConversationAsync(editor, assistant);
        var three = await ConversationSeeds.ConversationAsync(editor, assistant);
        var elsewhere = await ConversationSeeds.ConversationAsync(editor, other);

        var (single, _, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Delete, ConversationSeeds.Path(assistant, one));
        var (again, againBody, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Delete, ConversationSeeds.Path(assistant, one));
        var (bulk, bulkBody, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Delete, ConversationSeeds.Path(assistant), new { conversations = new[] { two, three, two, elsewhere, ConversationId.New().ToString() } });
        var (empty, _, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Delete, ConversationSeeds.Path(assistant), new { conversations = Array.Empty<string>() });
        var (tooMany, _, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Delete, ConversationSeeds.Path(assistant), new { conversations = Enumerable.Range(0, 501).Select(_ => ConversationId.New().ToString()).ToArray() });
        var (_, left, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Get, ConversationSeeds.Path(assistant));
        var (kept, _, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Get, ConversationSeeds.Path(other, elsewhere));

        single.Should().Be(HttpStatusCode.NoContent);
        again.Should().Be(HttpStatusCode.NotFound);
        againBody.GetProperty("code").GetString().Should().Be(ConversationsErrors.ConversationNotFound);
        bulk.Should().Be(HttpStatusCode.OK, bulkBody.ToString());
        bulkBody.GetProperty("deleted").GetInt32().Should().Be(2);
        empty.Should().Be(HttpStatusCode.BadRequest);
        tooMany.Should().Be(HttpStatusCode.BadRequest);
        left.GetProperty("items").GetArrayLength().Should().Be(0);
        kept.Should().Be(HttpStatusCode.OK, "a conversation of another assistant is not deleted through this one");
    }

    [Fact]
    public async Task A_conversation_of_another_assistant_or_of_another_member__is_not_found()
    {
        using var editor = await fixture.MemberAsync("editor");
        using var stranger = await fixture.MemberAsync("editor");
        var assistant = await ConversationSeeds.AssistantAsync(editor);
        var other = await ConversationSeeds.AssistantAsync(editor, "Other");
        var conversation = await ConversationSeeds.ConversationAsync(editor, assistant);

        var (wrongAssistant, wrongBody, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Get, ConversationSeeds.Path(other, conversation));
        var (rename, _, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Patch, ConversationSeeds.Path(other, conversation), new { title = "Moved" });
        var (theirs, _, _) = await ConversationsHost.SendAsync(stranger, HttpMethod.Get, ConversationSeeds.Path(assistant, conversation));
        var (theirList, _, _) = await ConversationsHost.SendAsync(stranger, HttpMethod.Get, ConversationSeeds.Path(assistant));
        var (malformed, malformedBody, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Get, ConversationSeeds.Path(assistant, "not-an-id"));

        wrongAssistant.Should().Be(HttpStatusCode.NotFound);
        wrongBody.GetProperty("code").GetString().Should().Be(ConversationsErrors.ConversationNotFound);
        rename.Should().Be(HttpStatusCode.NotFound);
        theirs.Should().Be(HttpStatusCode.NotFound, "the assistant, and so its conversations, are its creator's alone");
        theirList.Should().Be(HttpStatusCode.NotFound);
        malformed.Should().Be(HttpStatusCode.NotFound);
        malformedBody.GetProperty("code").GetString().Should().Be(ConversationsErrors.ConversationNotFound);
    }

    [Fact]
    public async Task Feedback__is_stored__replaced__and_taken_back__and_only_an_answer_takes_it()
    {
        using var editor = await fixture.MemberAsync("editor");
        var user = await ConversationSeeds.UserIdAsync(editor);
        var assistant = await ConversationSeeds.AssistantAsync(editor);
        var conversation = await ConversationSeeds.ConversationAsync(editor, assistant);
        var (question, answer) = await ConversationSeeds.ExchangeAsync(fixture, user, conversation, "Q?", "A.", _start);
        var feedback = ConversationSeeds.Path(assistant, conversation, $"/messages/{answer}/feedback");

        var (stored, storedBody, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Put, feedback, new { rating = 1, comment = "Spot on" });
        var (replaced, replacedBody, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Put, feedback, new { rating = -1 });
        var (_, read, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Get, ConversationSeeds.Path(assistant, conversation));
        var (cleared, clearedBody, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Put, feedback);
        var (onQuestion, _, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Put, ConversationSeeds.Path(assistant, conversation, $"/messages/{question}/feedback"), new { rating = 1 });
        var (badRating, _, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Put, feedback, new { rating = 5 });
        var (unknown, unknownBody, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Put, ConversationSeeds.Path(assistant, conversation, "/messages/not-a-guid/feedback"), new { rating = 1 });

        stored.Should().Be(HttpStatusCode.OK, storedBody.ToString());
        storedBody.GetProperty("feedback").GetProperty("comment").GetString().Should().Be("Spot on");
        replaced.Should().Be(HttpStatusCode.OK);
        replacedBody.GetProperty("feedback").GetProperty("rating").GetInt32().Should().Be(-1);
        replacedBody.GetProperty("feedback").GetProperty("comment").ValueKind.Should().Be(JsonValueKind.Null);
        read.GetProperty("messages")[1].GetProperty("feedback").GetProperty("rating").GetInt32().Should().Be(-1);
        cleared.Should().Be(HttpStatusCode.OK, clearedBody.ToString());
        clearedBody.GetProperty("feedback").ValueKind.Should().Be(JsonValueKind.Null);
        onQuestion.Should().Be(HttpStatusCode.BadRequest);
        badRating.Should().Be(HttpStatusCode.BadRequest);
        unknown.Should().Be(HttpStatusCode.NotFound);
        unknownBody.GetProperty("code").GetString().Should().Be(ConversationsErrors.MessageNotFound);
    }

    [Fact]
    public async Task Deleting_an_exchange__removes_the_question_and_its_answer__and_an_unknown_message_is_not_found()
    {
        using var editor = await fixture.MemberAsync("editor");
        var user = await ConversationSeeds.UserIdAsync(editor);
        var assistant = await ConversationSeeds.AssistantAsync(editor);
        var conversation = await ConversationSeeds.ConversationAsync(editor, assistant);
        var (_, firstAnswer) = await ConversationSeeds.ExchangeAsync(fixture, user, conversation, "First?", "First.", _start);
        await ConversationSeeds.ExchangeAsync(fixture, user, conversation, "Second?", "Second.", _start.AddMinutes(1));

        var (deleted, _, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Delete, ConversationSeeds.Path(assistant, conversation, $"/messages/{firstAnswer}"));
        var (again, againBody, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Delete, ConversationSeeds.Path(assistant, conversation, $"/messages/{firstAnswer}"));
        var (_, read, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Get, ConversationSeeds.Path(assistant, conversation));

        deleted.Should().Be(HttpStatusCode.NoContent);
        again.Should().Be(HttpStatusCode.NotFound);
        againBody.GetProperty("code").GetString().Should().Be(ConversationsErrors.MessageNotFound);
        read.GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("content").GetString()).Should().Equal("Second?", "Second.");
        read.GetProperty("conversation").GetProperty("messageCount").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task Deleting_an_assistants_conversations_goes_with_the_assistant__and_the_history_reader_reads_them_oldest_first()
    {
        using var editor = await fixture.MemberAsync("editor");
        var user = await ConversationSeeds.UserIdAsync(editor);
        var assistant = await ConversationSeeds.AssistantAsync(editor);
        var conversation = await ConversationSeeds.ConversationAsync(editor, assistant);
        await ConversationSeeds.ExchangeAsync(fixture, user, conversation, "First?", "First.", _start);

        IReadOnlyList<HistoryMessage> history;
        await using (var scope = fixture.Host.App.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team), user, WorkspaceRole.Owner))
        {
            history = await scope.ServiceProvider.GetRequiredService<IConversationHistoryReader>().ReadAsync(ConversationId.Parse(conversation), TestContext.Current.CancellationToken);
        }

        history.Should().Equal(new HistoryMessage("user", "First?"), new HistoryMessage("assistant", "First.", "Reasoning."));
        (await ConversationsHost.SendAsync(editor, HttpMethod.Delete, $"api/v1/assistants/{assistant}")).Status.Should().Be(HttpStatusCode.NoContent);
        (await ConversationsHost.SendAsync(editor, HttpMethod.Get, ConversationSeeds.Path(assistant, conversation))).Status.Should().Be(HttpStatusCode.NotFound);
    }

    private static IReadOnlyList<string?> Titles(JsonElement page) => [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("title").GetString())];
}

/// <summary>The title a conversation is given after its first exchange (FR-CHAT-014), with a scripted model.</summary>
[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class ConversationTitleJobTests(ConversationsHost fixture) : IClassFixture<ConversationsHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private async Task<(string Assistant, string Conversation, UserId User, PrismRagClient Editor)> ExchangedAsync(string question = "How many days of leave do I get each year?")
    {
        var editor = await fixture.MemberAsync("editor");
        var user = await ConversationSeeds.UserIdAsync(editor);
        var assistant = await ConversationSeeds.AssistantAsync(editor);
        var conversation = await ConversationSeeds.ConversationAsync(editor, assistant);
        await ConversationSeeds.ExchangeAsync(fixture, user, conversation, question, "Twenty-five days.", TimeProvider.System.GetUtcNow());
        return (assistant, conversation, user, editor);
    }

    private async Task<(JobOutcome Outcome, ScriptedModels Models)> RunAsync(string conversation, UserId user, ScriptedChatClient? client = null, Exception? failure = null)
    {
        var models = new ScriptedModels(client, failure);
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team), user, WorkspaceRole.Owner);
        var handler = new ConversationTitleJobHandler(scope.ServiceProvider.GetRequiredService<ConversationsDbContext>(), models);
        var job = new ConversationTitleJob(WorkspaceId.Parse(fixture.Team), ConversationId.Parse(conversation));
        var outcome = await handler.HandleAsync(job, new JobContext(ConversationTitleJob.Envelope(job.Workspace, job.Conversation, IdFactory.System), 1, 3), Cancellation);
        return (outcome, models);
    }

    private static async Task<string> TitleAsync(PrismRagClient editor, string assistant, string conversation) =>
        (await ConversationsHost.SendAsync(editor, HttpMethod.Get, ConversationSeeds.Path(assistant, conversation))).Body.GetProperty("conversation").GetProperty("title").GetString()!;

    [Fact]
    public async Task The_job__titles_the_conversation_with_the_models_short_answer__in_the_background_lane()
    {
        var (assistant, conversation, user, editor) = await ExchangedAsync();
        using var signedIn = editor;
        using var client = new ScriptedChatClient().Reply("\"Annual leave allowance.\"");

        var (outcome, models) = await RunAsync(conversation, user, client);

        outcome.Should().Be(JobOutcome.Completed);
        (await TitleAsync(editor, assistant, conversation)).Should().Be("Annual leave allowance");
        models.Use.Should().NotBeNull();
        models.Use!.Feature.Should().Be(ConversationTitleJobHandler.Feature);
        models.Use.Lane.Should().Be(ModelLane.Background);
        models.Model.Should().Be(ModelRef.Parse(ConversationsHost.ChatModel));
        var sent = client.Requests.Should().ContainSingle().Subject;
        sent.LastUserText.Should().Contain("How many days of leave").And.Contain("Twenty-five days.");
        sent.Options!.MaxOutputTokens.Should().Be(32);
    }

    [Theory]
    [InlineData("transient")]
    [InlineData("resolution")]
    [InlineData("http")]
    [InlineData("empty")]
    public async Task A_model_that_fails_or_answers_nothing__leaves_the_first_words_of_the_question(string failure)
    {
        var (assistant, conversation, user, editor) = await ExchangedAsync("Where do I find the travel policy for visiting clients abroad next month?");
        using var signedIn = editor;
        using var client = failure == "empty" ? new ScriptedChatClient().Reply("  ") : null;
        Exception? thrown = failure switch
        {
            "transient" => new TransientPortException("The provider is down."),
            "resolution" => new ModelResolutionException("No such model."),
            "http" => new HttpRequestException("Connection refused."),
            _ => null,
        };

        var (outcome, _) = await RunAsync(conversation, user, client, thrown);

        outcome.Should().Be(JobOutcome.Completed);
        (await TitleAsync(editor, assistant, conversation)).Should().Be("Where do I find the travel policy for…");
    }

    [Fact]
    public async Task The_model_is_asked_for_a_short_title__from_the_first_exchange__or_from_the_question_alone_while_it_has_no_answer()
    {
        var (assistant, conversation, user, editor) = await ExchangedAsync("What is the notice period?");
        using var signedIn = editor;
        await ConversationSeeds.ExchangeAsync(fixture, user, conversation, "And for managers?", "Three months.", TimeProvider.System.GetUtcNow().AddMinutes(1));
        var unanswered = await ConversationSeeds.ConversationAsync(editor, assistant);
        await using (var scope = fixture.Host.App.Services.CreateAsyncScope())
        {
            using var acting = WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team), user, WorkspaceRole.Owner);
            var context = scope.ServiceProvider.GetRequiredService<ConversationsDbContext>();
            var id = ConversationId.Parse(unanswered);
            var found = await context.Conversations.Include(found => found.Messages).SingleAsync(found => found.Id == id, Cancellation);
            found.AppendUser(IdFactory.System.NewGuid(), "Is parking free?", TimeProvider.System.GetUtcNow()).IsSuccess.Should().BeTrue();
            await context.SaveChangesAsync(Cancellation);
        }

        using var exchanged = new ScriptedChatClient().Reply("Notice period");
        using var asked = new ScriptedChatClient().Reply("Free parking");

        await RunAsync(conversation, user, exchanged);
        await RunAsync(unanswered, user, asked);

        var first = exchanged.Requests.Should().ContainSingle().Subject;
        first.Messages[0].Role.Should().Be(ChatRole.System);
        first.Messages[0].Text.Should().Contain("short titles").And.Contain("at most eight words");
        first.LastUserText.Should().Be("Question: What is the notice period?\nAnswer: Twenty-five days.", "the title comes from the first exchange");
        first.Options!.Temperature.Should().Be(0.2f);
        asked.Requests.Should().ContainSingle().Which.LastUserText.Should().Be("Question: Is parking free?");
        (await TitleAsync(editor, assistant, conversation)).Should().Be("Notice period");
        (await TitleAsync(editor, assistant, unanswered)).Should().Be("Free parking");
    }

    [Fact]
    public async Task A_conversation_its_user_renamed__keeps_its_name__and_the_model_is_not_asked()
    {
        var (assistant, conversation, user, editor) = await ExchangedAsync();
        using var signedIn = editor;
        (await ConversationsHost.SendAsync(editor, HttpMethod.Patch, ConversationSeeds.Path(assistant, conversation), new { title = "My leave" })).Status.Should().Be(HttpStatusCode.OK);
        using var client = new ScriptedChatClient();

        var (outcome, models) = await RunAsync(conversation, user, client);

        outcome.Should().Be(JobOutcome.Completed);
        (await TitleAsync(editor, assistant, conversation)).Should().Be("My leave");
        models.Use.Should().BeNull();
    }

    [Fact]
    public async Task A_second_run__keeps_the_first_title__and_a_conversation_that_is_gone_or_has_no_question_is_left_alone()
    {
        var (assistant, conversation, user, editor) = await ExchangedAsync();
        using var signedIn = editor;
        using var first = new ScriptedChatClient().Reply("Leave allowance");
        using var second = new ScriptedChatClient();
        var empty = await ConversationSeeds.ConversationAsync(editor, assistant);

        await RunAsync(conversation, user, first);
        var (again, againModels) = await RunAsync(conversation, user, second);
        var (gone, _) = await RunAsync(ConversationId.New().ToString(), user);
        var (unasked, unaskedModels) = await RunAsync(empty, user);

        (await TitleAsync(editor, assistant, conversation)).Should().Be("Leave allowance");
        again.Should().Be(JobOutcome.Completed);
        againModels.Use.Should().BeNull();
        gone.Should().Be(JobOutcome.Completed);
        unasked.Should().Be(JobOutcome.Completed);
        unaskedModels.Use.Should().BeNull();
        (await TitleAsync(editor, assistant, empty)).Should().Be("New conversation");
    }

    /// <summary>A model resolver that hands out one scripted chat client, or fails as told, and records what it was asked for.</summary>
    private sealed class ScriptedModels(ScriptedChatClient? client, Exception? failure) : IPlatformModelResolver
    {
        public ModelUse? Use { get; private set; }

        public ModelRef? Model { get; private set; }

        public IPlatformModelResolver InWorkspace(WorkspaceId owningWorkspace) => this;

        public ValueTask<IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default)
        {
            Use = use;
            Model = model;
            if (failure is not null)
            {
                throw failure;
            }

            return ValueTask.FromResult<IChatClient>(client ?? throw new InvalidOperationException("The test scripted no model."));
        }

        public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ISpeechToText> GetSpeechToTextAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ITextToSpeech> GetTextToSpeechAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<IDocumentOcr> GetDocumentOcrAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ModelDescriptor> DescribeAsync(ModelRef model, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ModelRef> ResolveDefaultAsync(ModelCapabilities capability, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
