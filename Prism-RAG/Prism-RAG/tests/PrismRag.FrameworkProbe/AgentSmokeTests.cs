using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace PrismRag.FrameworkProbe;

/// <summary>The agent behaviour the design relies on, run against the pinned framework without a model.</summary>
public class AgentSmokeTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ChatClientAgent__over_a_scripted_chat_client__returns_its_text()
    {
        using var client = new ScriptedChatClient().Reply("Hello from the script.");
        var agent = client.AsAIAgent(instructions: "Be brief.", name: "probe");

        var response = await agent.RunAsync("Hi", cancellationToken: Cancellation);

        response.Text.Should().Be("Hello from the script.");
        client.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task RunStreamingAsync__yields_updates_that_add_up_to_the_reply()
    {
        using var client = new ScriptedChatClient().Reply("A streamed reply.");
        var agent = client.AsAIAgent();

        var updates = new List<AgentResponseUpdate>();
        await foreach (var update in agent.RunStreamingAsync("Hi", cancellationToken: Cancellation))
        {
            updates.Add(update);
        }

        updates.Should().NotBeEmpty();
        string.Concat(updates.Select(update => update.Text)).Should().Be("A streamed reply.");
    }

    [Fact]
    public async Task AIContextProvider__contributes_a_message_before_the_call_and_is_told_the_outcome_after_it()
    {
        using var client = new ScriptedChatClient().Reply("Answer.");
        var provider = new KnowledgeProvider();
        var agent = client.AsAIAgent(new ChatClientAgentOptions { AIContextProviders = [provider] });

        await agent.RunAsync("Question?", cancellationToken: Cancellation);

        client.Requests[0].Select(message => message.Text).Should().Contain("Retrieved knowledge: the sky is blue.");
        provider.StoredResponses.Should().ContainSingle().Which.Should().Be("Answer.");
    }

    [Fact]
    public async Task ChatHistoryProvider__supplies_earlier_turns_and_stores_new_ones()
    {
        using var client = new ScriptedChatClient().Reply("First answer.").Reply("Second answer.");
        var history = new ListHistoryProvider();
        var agent = client.AsAIAgent(new ChatClientAgentOptions { ChatHistoryProvider = history });
        var session = await agent.CreateSessionAsync(Cancellation);

        await agent.RunAsync("First question.", session, cancellationToken: Cancellation);
        await agent.RunAsync("Second question.", session, cancellationToken: Cancellation);

        client.Requests[1].Select(message => message.Text)
            .Should().ContainInOrder("First question.", "First answer.", "Second question.");
        history.Stored.Select(message => message.Text)
            .Should().Equal("First question.", "First answer.", "Second question.", "Second answer.");
    }

    [Fact]
    public async Task Session__serialised_and_deserialised__keeps_the_conversation()
    {
        using var client = new ScriptedChatClient().Reply("First answer.").Reply("Second answer.");
        var agent = client.AsAIAgent();
        var session = await agent.CreateSessionAsync(Cancellation);
        await agent.RunAsync("First question.", session, cancellationToken: Cancellation);

        var serialised = await agent.SerializeSessionAsync(session, cancellationToken: Cancellation);
        var restored = await agent.DeserializeSessionAsync(serialised, cancellationToken: Cancellation);
        await agent.RunAsync("Second question.", restored, cancellationToken: Cancellation);

        client.Requests[1].Select(message => message.Text)
            .Should().ContainInOrder("First question.", "First answer.", "Second question.");
    }

    [Fact]
    public async Task Function_tool__requested_by_the_model__is_invoked_and_its_result_sent_back()
    {
        var invokedWith = new List<string>();
        var weather = AIFunctionFactory.Create(
            (string city) =>
            {
                invokedWith.Add(city);
                return $"Sunny in {city}.";
            },
            "get_weather",
            "Gets the weather for a city.");

        var toolCall = new ChatMessage(
            ChatRole.Assistant,
            [new FunctionCallContent("call-1", "get_weather", new Dictionary<string, object?> { ["city"] = "Oslo" })]);
        using var client = new ScriptedChatClient().Reply(toolCall).Reply("It is sunny in Oslo.");
        var agent = client.AsAIAgent(tools: [weather]);

        var response = await agent.RunAsync("What is the weather in Oslo?", cancellationToken: Cancellation);

        invokedWith.Should().Equal("Oslo");
        response.Text.Should().Be("It is sunny in Oslo.");
        client.Requests[1].SelectMany(message => message.Contents).OfType<FunctionResultContent>()
            .Should().ContainSingle().Which.CallId.Should().Be("call-1");
    }

    /// <summary>Overrides both protected points of <see cref="AIContextProvider"/>, which is itself part of the probe.</summary>
    private sealed class KnowledgeProvider : AIContextProvider
    {
        public List<string> StoredResponses { get; } = [];

        protected override ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default) =>
            new(new AIContext { Messages = [new ChatMessage(ChatRole.System, "Retrieved knowledge: the sky is blue.")] });

        protected override ValueTask StoreAIContextAsync(InvokedContext context, CancellationToken cancellationToken = default)
        {
            StoredResponses.AddRange((context.ResponseMessages ?? []).Select(message => message.Text));
            return default;
        }
    }

    /// <summary>Overrides both protected points of <see cref="ChatHistoryProvider"/>, which is itself part of the probe.</summary>
    private sealed class ListHistoryProvider : ChatHistoryProvider
    {
        public List<ChatMessage> Stored { get; } = [];

        protected override ValueTask<IEnumerable<ChatMessage>> ProvideChatHistoryAsync(InvokingContext context, CancellationToken cancellationToken = default) =>
            new([.. Stored]);

        protected override ValueTask StoreChatHistoryAsync(InvokedContext context, CancellationToken cancellationToken = default)
        {
            Stored.AddRange(context.RequestMessages);
            Stored.AddRange(context.ResponseMessages ?? []);
            return default;
        }
    }
}
