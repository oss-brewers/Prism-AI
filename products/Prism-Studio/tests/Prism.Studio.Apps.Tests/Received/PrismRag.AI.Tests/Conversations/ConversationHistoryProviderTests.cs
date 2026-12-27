using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PrismRag.AI.Conversations;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;

namespace PrismRag.AI.Tests.Conversations;

/// <summary>
/// The history an agent is given (WP-4.7): the most recent whole turns of the stored conversation within the budget,
/// oldest first, without the reasoning, and read from the platform's store, never from a provider's conversation state.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ConversationHistoryProviderTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // One token a character, so that a budget is a count of characters.
    private static int Characters(string text) => text.Length;

    private static HistoryMessage User(string text) => new(HistoryMessage.User, text);

    private static HistoryMessage Assistant(string text, string? reasoning = null) => new(HistoryMessage.Assistant, text, reasoning);

    [Fact]
    public void Within__keeps_whole_turns_newest_first_within_the_budget__and_returns_them_oldest_first()
    {
        HistoryMessage[] messages = [User("aaaa"), Assistant("bbbb"), User("cc"), Assistant("dd"), User("e"), Assistant("f")];

        var kept = ConversationHistoryProvider.Within(messages, budget: 7, Characters);

        kept.Select(message => message.Content).Should().Equal("cc", "dd", "e", "f");
    }

    [Fact]
    public void Within__never_splits_a_turn__and_stops_at_the_first_turn_that_does_not_fit()
    {
        HistoryMessage[] messages = [User("a"), Assistant("b"), User("long question"), Assistant("long answer"), User("c"), Assistant("d")];

        var kept = ConversationHistoryProvider.Within(messages, budget: 5, Characters);

        kept.Select(message => message.Content).Should().Equal("c", "d");
    }

    [Fact]
    public void Within__an_empty_conversation__or_a_budget_of_nothing__gives_nothing()
    {
        ConversationHistoryProvider.Within([], budget: 100, Characters).Should().BeEmpty();
        ConversationHistoryProvider.Within([User("a"), Assistant("b")], budget: 0, Characters).Should().BeEmpty();
    }

    [Fact]
    public void Within__an_answer_without_a_question_before_it__is_a_turn_of_its_own()
    {
        HistoryMessage[] messages = [Assistant("greeting"), User("q"), Assistant("a")];

        ConversationHistoryProvider.Within(messages, budget: 100, Characters).Select(message => message.Content).Should().Equal("greeting", "q", "a");
        ConversationHistoryProvider.Within(messages, budget: 2, Characters).Select(message => message.Content).Should().Equal("q", "a");
    }

    [Fact]
    public void Within__a_turn_exactly_at_the_budget__is_kept()
    {
        ConversationHistoryProvider.Within([User("ab"), Assistant("cd")], budget: 4, Characters).Should().HaveCount(2);
        ConversationHistoryProvider.Within([User("ab"), Assistant("cd")], budget: 3, Characters).Should().BeEmpty();
    }

    [Fact]
    public async Task An_agent__is_sent_the_stored_history_before_the_new_question__without_the_reasoning()
    {
        var conversation = ConversationId.New();
        var reader = new StoredHistory(conversation, [User("First question."), Assistant("First answer.", reasoning: "Thinking it through.")]);
        using var client = new ScriptedChatClient().Reply("Second answer.");
        var agent = client.AsAIAgent(new ChatClientAgentOptions { ChatHistoryProvider = new ConversationHistoryProvider(reader, conversation, budget: 1000, Characters) });

        var response = await agent.RunAsync("Second question.", cancellationToken: Cancellation);

        response.Text.Should().Be("Second answer.");
        var sent = client.Requests.Should().ContainSingle().Subject.Messages;
        sent.Select(message => message.Text).Should().ContainInOrder("First question.", "First answer.", "Second question.");
        sent.Should().NotContain(message => message.Text.Contains("Thinking", StringComparison.Ordinal), "reasoning is stored and shown, never sent back to a model");
        sent.Where(message => message.Text == "First answer.").Should().ContainSingle().Which.Role.Should().Be(ChatRole.Assistant);
        reader.Reads.Should().Be(1);
    }

    [Fact]
    public async Task A_second_run_in_the_same_session__reads_the_store_again__and_stores_nothing_itself()
    {
        var conversation = ConversationId.New();
        var reader = new StoredHistory(conversation, [User("Stored question."), Assistant("Stored answer.")]);
        using var client = new ScriptedChatClient().Reply("One.").Reply("Two.");
        var agent = client.AsAIAgent(new ChatClientAgentOptions { ChatHistoryProvider = new ConversationHistoryProvider(reader, conversation, budget: 1000, Characters) });
        var session = await agent.CreateSessionAsync(Cancellation);

        await agent.RunAsync("Run one.", session, cancellationToken: Cancellation);
        await agent.RunAsync("Run two.", session, cancellationToken: Cancellation);

        // The completion service stores the messages; until it does, the second run sees only what the store holds.
        client.Requests[1].Messages.Select(message => message.Text).Should().Equal("Stored question.", "Stored answer.", "Run two.");
        reader.Reads.Should().Be(2);
    }

    [Fact]
    public async Task Another_conversation__gives_no_history()
    {
        var reader = new StoredHistory(ConversationId.New(), [User("Not this one."), Assistant("No.")]);
        using var client = new ScriptedChatClient().Reply("Fresh.");
        var agent = client.AsAIAgent(new ChatClientAgentOptions { ChatHistoryProvider = new ConversationHistoryProvider(reader, ConversationId.New(), budget: 1000, Characters) });

        await agent.RunAsync("Hello.", cancellationToken: Cancellation);

        client.Requests[0].Messages.Select(message => message.Text).Should().Equal("Hello.");
    }

    [Fact]
    public void The_provider__refuses_what_it_cannot_work_with()
    {
        var reader = new StoredHistory(ConversationId.New(), []);

        FluentActions.Invoking(() => new ConversationHistoryProvider(null!, ConversationId.New(), 10, Characters)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new ConversationHistoryProvider(reader, ConversationId.New(), 10, null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new ConversationHistoryProvider(reader, ConversationId.New(), -1, Characters)).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => ConversationHistoryProvider.Within(null!, 1, Characters)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ConversationHistoryProvider.Within([], 1, null!)).Should().Throw<ArgumentNullException>();
    }

    private sealed class StoredHistory(ConversationId conversation, IReadOnlyList<HistoryMessage> messages) : IConversationHistoryReader
    {
        public int Reads { get; private set; }

        public Task<IReadOnlyList<HistoryMessage>> ReadAsync(ConversationId id, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult<IReadOnlyList<HistoryMessage>>(id == conversation ? messages : []);
        }
    }
}
