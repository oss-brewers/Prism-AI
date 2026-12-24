using Microsoft.Extensions.AI;
using PrismRag.AI.Agents;
using PrismRag.Infrastructure.Text;
using PrismRag.Testing.Models;

namespace PrismRag.AI.Tests.Agents;

/// <summary>A session far longer than its model's window, kept within it by automatic compaction (design document 04, section 3.4).</summary>
[Trait("Category", "Component")]
public sealed class LongSessionCompactionTests
{
    private const int Window = 2_000;

    [Fact]
    public async Task Two_hundred_scripted_turns__never_send_the_model_more_than_its_window()
    {
        using var model = new ScriptedChatClient { EchoWhenUnscripted = true };
        // The tokens are counted as a real model's tokenizer counts them, and a request over the window would be refused.
        using var guard = new ContextWindowGuard(model, CompactionSelector.InputBudget(Window, 0), new TiktokenTokenCounter("cl100k_base").Count);
        var compaction = CompactionSelector.Provider(CompactionSelector.Select(new CompactionSettings(), Window, maxOutputTokens: 0))!;
        var agent = new AgentFactory().Create(guard, new AgentSpec("long") { Instructions = "Answer briefly.", ContextProviders = [compaction] });
        var history = new List<ChatMessage>();

        for (var turn = 0; turn < 200; turn++)
        {
            history.Add(new ChatMessage(ChatRole.User, $"Turn {turn}: tell me about item number {turn} of the catalogue, with its colour and price."));
            var response = await agent.RunAsync(history, cancellationToken: TestContext.Current.CancellationToken);
            history.Add(new ChatMessage(ChatRole.Assistant, response.Text));
        }

        model.Requests.Should().HaveCount(200);
        var received = model.Requests.Select(request => guard.Count(request.Messages, request.Options)).ToList();
        received.Should().OnlyContain(tokens => tokens <= Window, "the guard refuses nothing, and the model never receives more than its window");
        received.Max().Should().BeGreaterThan(Window / 2, "the session grew to the window and was compacted there, not before");
        model.Requests[^1].Messages.Should().Contain(message => message.Text.StartsWith("Turn 199:", StringComparison.Ordinal));
    }
}
