using PrismRag.Conversations.Application;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Domain;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Tests;

/// <summary>A conversation's messages, exchanges, title and feedback (WP-4.7; FR-CHAT-014, 015).</summary>
[Trait("Category", "Unit")]
public sealed class ConversationTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);

    private static Conversation Start(string? title = null) =>
        Conversation.Start(ConversationId.New(), WorkspaceId.New(), AssistantId.New(), UserId.New(), title, _now).Value;

    private static Message Answer(Conversation conversation, string content = "An answer.", int minutes = 1) =>
        conversation.AppendAssistant(IdFactory.System.NewGuid(), content, "reasoning", "naive", new MessageUsage(10, 5), "stop", [new CitationSpan(0, 3, [1])], [], _now.AddMinutes(minutes)).Value;

    private static Message Ask(Conversation conversation, string content = "A question?", int minutes = 0) =>
        conversation.AppendUser(IdFactory.System.NewGuid(), content, _now.AddMinutes(minutes)).Value;

    [Fact]
    public void A_new_conversation__is_untitled__has_no_messages__and_starts_numbering_at_one()
    {
        var conversation = Start();

        conversation.Title.Should().Be(Conversation.Untitled);
        conversation.TitledByUser.Should().BeFalse();
        conversation.MessageCount.Should().Be(0);
        conversation.NextSeq.Should().Be(1);
        conversation.LastMessageAt.Should().BeNull();
        conversation.CreatedAt.Should().Be(_now);
        conversation.HasFirstExchange.Should().BeFalse();
    }

    [Fact]
    public void A_conversation_started_with_a_title__is_titled_by_its_user__and_a_bad_title_is_refused()
    {
        var titled = Start("  Travel plans  ");
        var refused = Conversation.Start(ConversationId.New(), WorkspaceId.New(), AssistantId.New(), UserId.New(), " ", _now);

        titled.Title.Should().Be("Travel plans");
        titled.TitledByUser.Should().BeTrue();
        refused.IsFailure.Should().BeTrue();
        refused.Error.Code.Should().Be(ConversationsErrors.ConversationInvalid);
    }

    [Fact]
    public void Messages__take_increasing_numbers__count__and_move_the_last_message_time()
    {
        var conversation = Start();

        var question = Ask(conversation);
        var answer = Answer(conversation, minutes: 2);
        var next = Ask(conversation, minutes: 3);

        new[] { question.Seq, answer.Seq, next.Seq }.Should().Equal(1, 2, 3);
        conversation.NextSeq.Should().Be(4);
        conversation.MessageCount.Should().Be(3);
        conversation.LastMessageAt.Should().Be(_now.AddMinutes(3));
        question.Role.Should().Be(Message.UserRole);
        question.ConversationId.Should().Be(conversation.Id);
        question.WorkspaceId.Should().Be(conversation.WorkspaceId);
        answer.Role.Should().Be(Message.AssistantRole);
        answer.Reasoning.Should().Be("reasoning");
        answer.Mode.Should().Be("naive");
        answer.Usage.Should().Be(new MessageUsage(10, 5));
        answer.FinishReason.Should().Be("stop");
        answer.Citations.Should().ContainSingle();
        conversation.Messages.Should().Equal(question, answer, next);
    }

    [Fact]
    public void An_answer__must_follow_a_question__and_a_question_must_follow_an_answer()
    {
        var conversation = Start();

        var early = conversation.AppendAssistant(IdFactory.System.NewGuid(), "Too soon.", null, null, null, null, [], [], _now);
        Ask(conversation);
        var twice = conversation.AppendUser(IdFactory.System.NewGuid(), "Again?", _now);
        Answer(conversation);
        var answeredTwice = conversation.AppendAssistant(IdFactory.System.NewGuid(), "More.", null, null, null, null, [], [], _now);

        early.IsFailure.Should().BeTrue();
        early.Error.Kind.Should().Be(ErrorKind.Conflict);
        twice.IsFailure.Should().BeTrue();
        twice.Error.Code.Should().Be(ConversationsErrors.ConversationInvalid);
        answeredTwice.IsFailure.Should().BeTrue();
        conversation.MessageCount.Should().Be(2);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_message_without_content__is_refused(string content)
    {
        var conversation = Start();

        var refused = conversation.AppendUser(IdFactory.System.NewGuid(), content, _now);

        refused.IsFailure.Should().BeTrue();
        refused.Error.Should().BeOfType<ValidationError>();
        conversation.NextSeq.Should().Be(1);
    }

    [Fact]
    public void A_message_longer_than_the_limit__is_refused__and_one_at_it_is_kept()
    {
        var conversation = Start();

        conversation.AppendUser(IdFactory.System.NewGuid(), new string('a', Conversation.MaximumContentLength + 1), _now).IsFailure.Should().BeTrue();
        conversation.AppendUser(IdFactory.System.NewGuid(), new string('a', Conversation.MaximumContentLength), _now).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void The_first_exchange__is_the_one_after_which_the_conversation_is_titled()
    {
        var conversation = Start();
        Ask(conversation);
        conversation.HasFirstExchange.Should().BeFalse("the question has no answer yet");
        Answer(conversation);
        conversation.HasFirstExchange.Should().BeTrue();
        Ask(conversation);
        Answer(conversation);
        conversation.HasFirstExchange.Should().BeFalse("the second exchange is not the first");

        var named = Start("Mine");
        Ask(named);
        Answer(named);
        named.HasFirstExchange.Should().BeFalse("a conversation its user named is not titled");
    }

    [Fact]
    public void Deleting_an_exchange__by_its_question_or_its_answer__removes_both__and_leaves_a_gap_in_the_numbers()
    {
        var conversation = Start();
        var first = Ask(conversation);
        Answer(conversation);
        var second = Ask(conversation);
        var secondAnswer = Answer(conversation);
        var third = Ask(conversation);

        var byAnswer = conversation.DeleteExchange(secondAnswer.Id);
        var byQuestion = conversation.DeleteExchange(first.Id);

        byAnswer.Value.Should().Equal(second, secondAnswer);
        byQuestion.Value.Should().HaveCount(2);
        conversation.Messages.Should().Equal(third);
        conversation.MessageCount.Should().Be(1);
        conversation.NextSeq.Should().Be(6, "numbers are never reused");
    }

    [Fact]
    public void Deleting_an_unanswered_question__removes_it_alone__and_an_unknown_message_is_not_found()
    {
        var conversation = Start();
        Ask(conversation);
        Answer(conversation);
        var open = Ask(conversation);

        var removed = conversation.DeleteExchange(open.Id);
        var unknown = conversation.DeleteExchange(IdFactory.System.NewGuid());

        removed.Value.Should().Equal(open);
        conversation.MessageCount.Should().Be(2);
        unknown.IsFailure.Should().BeTrue();
        unknown.Error.Code.Should().Be(ConversationsErrors.MessageNotFound);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_blank_title__is_refused(string title)
    {
        var conversation = Start();

        var refused = conversation.Rename(title);

        refused.IsFailure.Should().BeTrue();
        refused.Error.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("title");
        conversation.Title.Should().Be(Conversation.Untitled);
    }

    [Fact]
    public void A_title__of_the_longest_length_is_kept__and_a_longer_one_is_refused()
    {
        var conversation = Start();

        conversation.Rename(new string('t', Conversation.MaximumTitleLength + 1)).IsFailure.Should().BeTrue();
        conversation.Rename(new string('t', Conversation.MaximumTitleLength)).IsSuccess.Should().BeTrue();
        conversation.TitledByUser.Should().BeTrue();
    }

    [Fact]
    public void The_automatic_title__is_set_once__never_over_a_users_title__and_never_blank()
    {
        var automatic = Start();
        var named = Start("Named");

        automatic.SetAutomaticTitle("   ").Should().BeFalse();
        automatic.SetAutomaticTitle(" Trip to Lisbon ").Should().BeTrue();
        automatic.SetAutomaticTitle("Another").Should().BeFalse();
        named.SetAutomaticTitle("Automatic").Should().BeFalse();

        automatic.Title.Should().Be("Trip to Lisbon");
        automatic.TitledAutomatically.Should().BeTrue();
        named.Title.Should().Be("Named");
    }

    [Fact]
    public void An_automatic_title_longer_than_a_title_may_be__is_cut_to_it()
    {
        var conversation = Start();

        conversation.SetAutomaticTitle(new string('x', Conversation.MaximumTitleLength + 10));

        conversation.Title.Should().HaveLength(Conversation.MaximumTitleLength);
    }

    [Fact]
    public void A_user_may_rename_after_the_automatic_title()
    {
        var conversation = Start();
        conversation.SetAutomaticTitle("Automatic");

        conversation.Rename("Mine").IsSuccess.Should().BeTrue();

        conversation.Title.Should().Be("Mine");
        conversation.TitledByUser.Should().BeTrue();
    }

    [Fact]
    public void Feedback__is_set_on_an_answer__replaced__trimmed__and_taken_back()
    {
        var conversation = Start();
        Ask(conversation);
        var answer = Answer(conversation);

        conversation.SetFeedback(answer.Id, new MessageFeedback(1, "  Helpful  ")).IsSuccess.Should().BeTrue();
        answer.Feedback.Should().Be(new MessageFeedback(1, "Helpful"));
        conversation.SetFeedback(answer.Id, new MessageFeedback(-1, "   ")).IsSuccess.Should().BeTrue();
        answer.Feedback.Should().Be(new MessageFeedback(-1, null));
        conversation.SetFeedback(answer.Id, null).IsSuccess.Should().BeTrue();
        answer.Feedback.Should().BeNull();
    }

    [Fact]
    public void Feedback_given__is_published_with_its_rating_and_comment__and_feedback_taken_back_is_not()
    {
        var conversation = Start();
        Ask(conversation);
        var answer = Answer(conversation);
        conversation.TakeDomainEvents();
        var now = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

        conversation.SetFeedback(answer.Id, new MessageFeedback(-1, " Out of date "), now);
        conversation.SetFeedback(answer.Id, null, now);
        var published = new PrismRag.Conversations.Infrastructure.ConversationsEventMapper().Map(conversation.DomainEvents.Should().ContainSingle().Subject).Should().ContainSingle().Subject;

        published.Type.Should().Be(MessageFeedbackGiven.EventType);
        published.Payload.Should().Be(new MessageFeedbackGiven(conversation.WorkspaceId, conversation.AssistantId, conversation.Id, answer.Id, conversation.OwnerUserId, -1, "Out of date"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(-2)]
    public void Feedback_with_a_rating_other_than_one_or_minus_one__is_refused(int rating)
    {
        var conversation = Start();
        Ask(conversation);
        var answer = Answer(conversation);

        var refused = conversation.SetFeedback(answer.Id, new MessageFeedback(rating));

        refused.IsFailure.Should().BeTrue();
        refused.Error.Should().BeOfType<ValidationError>();
        answer.Feedback.Should().BeNull();
    }

    [Fact]
    public void Feedback__with_a_comment_at_the_limit_is_kept__a_longer_one_refused__and_a_question_or_unknown_message_refused()
    {
        var conversation = Start();
        var question = Ask(conversation);
        var answer = Answer(conversation);

        conversation.SetFeedback(answer.Id, new MessageFeedback(1, new string('c', Conversation.MaximumCommentLength))).IsSuccess.Should().BeTrue();
        conversation.SetFeedback(answer.Id, new MessageFeedback(1, new string('c', Conversation.MaximumCommentLength + 1))).IsFailure.Should().BeTrue();
        var onQuestion = conversation.SetFeedback(question.Id, new MessageFeedback(1));
        var unknown = conversation.SetFeedback(IdFactory.System.NewGuid(), new MessageFeedback(1));

        onQuestion.Error.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("message");
        unknown.Error.Code.Should().Be(ConversationsErrors.MessageNotFound);
    }

    [Fact]
    public void Times__are_kept_to_the_microsecond_as_the_database_keeps_them()
    {
        var precise = _now.AddTicks(7);
        var conversation = Conversation.Start(ConversationId.New(), WorkspaceId.New(), AssistantId.New(), UserId.New(), null, precise).Value;

        var message = conversation.AppendUser(IdFactory.System.NewGuid(), "Q", precise.AddTicks(15)).Value;

        conversation.CreatedAt.Should().Be(_now);
        message.CreatedAt.Should().Be(_now.AddTicks(20));
        conversation.LastMessageAt.Should().Be(_now.AddTicks(20));
    }
}

/// <summary>The title the title job makes from a model's answer, or from the question when the model gives none.</summary>
[Trait("Category", "Unit")]
public sealed class ConversationTitleTests
{
    [Theory]
    [InlineData("Lisbon trip", "Lisbon trip")]
    [InlineData("\"Lisbon trip.\"", "Lisbon trip")]
    [InlineData("Title: Lisbon trip", "Lisbon trip")]
    [InlineData("**Lisbon trip!**", "Lisbon trip")]
    [InlineData("# Lisbon trip:", "Lisbon trip")]
    [InlineData("\n\n  Lisbon trip  \nSecond line", "Lisbon trip")]
    [InlineData("“Lisbon trip”", "Lisbon trip")]
    [InlineData("'Lisbon'", "Lisbon")]
    public void Clean__makes_one_plain_line(string answer, string title) =>
        ConversationTitleJobHandler.Clean(answer).Should().Be(title);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n  ")]
    [InlineData("\"\"")]
    [InlineData("Title:")]
    public void Clean__of_nothing_usable__is_null(string? answer) =>
        ConversationTitleJobHandler.Clean(answer).Should().BeNull();

    [Fact]
    public void Clean__cuts_a_long_answer_to_the_longest_title()
    {
        var title = ConversationTitleJobHandler.Clean(new string('w', 200));

        title.Should().HaveLength(ConversationTitleJobHandler.MaximumLength);
    }

    [Fact]
    public void Clean__trims_what_is_left_after_a_cut()
    {
        var title = ConversationTitleJobHandler.Clean(new string('w', ConversationTitleJobHandler.MaximumLength - 1) + " tail");

        title.Should().Be(new string('w', ConversationTitleJobHandler.MaximumLength - 1));
    }

    [Theory]
    [InlineData("How do I book leave?", "How do I book leave?")]
    [InlineData("  How   do I\nbook leave?  ", "How do I book leave?")]
    [InlineData("one two three four five six seven eight", "one two three four five six seven eight")]
    [InlineData("one two three four five six seven eight nine", "one two three four five six seven eight…")]
    public void Fallback__is_the_first_eight_words(string question, string title) =>
        ConversationTitleJobHandler.Fallback(question).Should().Be(title);

    [Fact]
    public void Fallback__of_one_long_word__is_cut_to_the_longest_title_and_marked()
    {
        var title = ConversationTitleJobHandler.Fallback(new string('w', 120));

        title.Should().Be(new string('w', ConversationTitleJobHandler.MaximumLength) + "…");
    }

    [Fact]
    public void Fallback__of_words_that_fit_the_count_but_not_the_length__is_cut_and_marked()
    {
        var words = string.Join(' ', Enumerable.Repeat(new string('w', 15), 8));

        var title = ConversationTitleJobHandler.Fallback(words);

        title.Should().EndWith("…");
        title.Length.Should().BeLessThanOrEqualTo(ConversationTitleJobHandler.MaximumLength + 1);
    }

    [Fact]
    public void The_job__round_trips_through_its_envelope()
    {
        var workspace = WorkspaceId.New();
        var conversation = ConversationId.New();

        var envelope = ConversationTitleJob.Envelope(workspace, conversation, IdFactory.System);
        var job = ConversationTitleJob.FromEnvelope(envelope);

        envelope.Queue.Should().Be(ConversationTitleJob.Queue);
        envelope.JobType.Should().Be(ConversationTitleJob.JobType);
        ConversationTitleJob.JobType.Should().Be("conversations.title");
        envelope.JobId.Should().MatchRegex("^[0-9a-f]{32}$");
        job.Should().Be(new ConversationTitleJob(workspace, conversation));
        FluentActions.Invoking(() => ConversationTitleJob.FromEnvelope(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ConversationTitleJob.Envelope(workspace, conversation, null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ConversationTitleJobHandler.Fallback(null!)).Should().Throw<ArgumentNullException>();
    }
}
