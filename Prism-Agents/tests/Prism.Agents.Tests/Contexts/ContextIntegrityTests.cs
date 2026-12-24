using Microsoft.Extensions.AI;
using Prism.Agents.Contexts;

namespace Prism.Agents.Tests.Contexts;

/// <summary>WP-5.2: no strategy, built-in or supplied, can send a model a broken history (design 07, section 3; MEM-3). Property tests over
/// generated histories, each seed a history of its own: after any strategy, no call is without its result and no result without its call, a
/// call's results follow it, system messages stay first, and the latest user message is kept.</summary>
[Trait("Category", "Unit")]
public sealed class ContextIntegrityTests
{
    private const int Seeds = 150;

    public static TheoryData<string> Strategies => ["drop_oldest(1)", "drop_oldest(3)", "automatic", "automatic_with_summary", "summarize", "whole_turns"];

    [Theory]
    [MemberData(nameof(Strategies))]
    public async Task After_any_strategy_the_history_is_whole(string strategy)
    {
        for (var seed = 0; seed < Seeds; seed++)
        {
            var history = Histories.Generate(new Random(seed));
            var target = Math.Max(1, Histories.Tokens(history) / 3);
            var reduced = (await Apply(strategy, history, target)).ToList();

            var violations = ContextIntegrityChecker.Check(history, reduced);
            violations.Should().BeEmpty($"the strategy {strategy} keeps the history of seed {seed} whole ({string.Join(" ", violations)}; kept {string.Join(", ", reduced.Select(Describe))})");
            reduced.Count.Should().BeLessThanOrEqualTo(history.Count + 1, $"seed {seed}");
        }
    }

    [Fact]
    public void A_reducer_that_drops_a_result_is_named_with_its_call()
    {
        var history = Histories.Turn("Where is order 42?", ("c7", "find_order"));
        var broken = history.Where(m => m.Role != ChatRole.Tool).ToList();

        var violation = ContextIntegrityChecker.Check(history, broken).Should().ContainSingle().Subject;

        (violation.Kind, violation.CallId).Should().Be((ContextViolationKind.CallWithoutResult, "c7"));
        violation.Detail.Should().Contain("c7");
    }

    [Fact]
    public void A_reducer_that_drops_a_call_is_named_with_its_result()
    {
        var history = Histories.Turn("Where is order 42?", ("c8", "find_order"));
        var broken = history.Where(m => !m.Contents.OfType<FunctionCallContent>().Any()).ToList();

        ContextIntegrityChecker.Check(history, broken).Should().ContainSingle(v => v.Kind == ContextViolationKind.ResultWithoutCall && v.CallId == "c8");
    }

    [Fact]
    public void A_reducer_that_puts_a_result_before_its_call_is_caught()
    {
        var history = Histories.Turn("Where is order 42?", ("c9", "find_order"));
        var reordered = new List<ChatMessage> { history[0], history[2], history[1], history[3] };

        ContextIntegrityChecker.Check(history, reordered).Should().Contain(v => v.Kind == ContextViolationKind.ResultBeforeCall && v.CallId == "c9");
    }

    [Fact]
    public void A_reducer_that_drops_the_latest_user_message_is_caught()
    {
        var history = Histories.Turn("First?").Concat(Histories.Turn("Latest?")).ToList();

        ContextIntegrityChecker.Check(history, history.Take(2).ToList()).Should().Contain(v => v.Kind == ContextViolationKind.LatestUserMessageMissing);
    }

    [Fact]
    public void A_reducer_that_drops_the_reasoning_of_a_call_is_caught()
    {
        var history = Histories.Turn("Where is order 42?", ("c1", "find_order"));
        history[1].Contents.Insert(0, new TextReasoningContent("I should look it up.") { ProtectedData = "sig" });
        var stripped = history.Select(m => m.Role == ChatRole.Assistant && m.Contents.OfType<FunctionCallContent>().Any()
            ? new ChatMessage(m.Role, [.. m.Contents.Where(c => c is not TextReasoningContent)])
            : m).ToList();

        ContextIntegrityChecker.Check(history, stripped).Should().ContainSingle(v => v.Kind == ContextViolationKind.ReasoningDropped && v.CallId == "c1");
    }

    [Fact]
    public void A_reducer_that_moves_the_system_messages_is_caught()
    {
        var history = new List<ChatMessage> { new(ChatRole.System, "Be brief.") };
        history.AddRange(Histories.Turn("Hello?"));

        ContextIntegrityChecker.Check(history, history.Skip(1).ToList()).Should().Contain(v => v.Kind == ContextViolationKind.SystemMessagesChanged);
    }

    [Fact]
    public void A_break_the_original_already_had_is_not_the_strategys()
    {
        var history = Histories.Turn("Where is order 42?", ("c1", "find_order")).Where(m => m.Role != ChatRole.Tool).ToList();

        ContextIntegrityChecker.Check(history, history).Should().BeEmpty("the original had the call without its result");
    }

    [Fact]
    public void The_window_of_whole_turns_never_splits_a_pair_and_keeps_the_last_turn()
    {
        for (var seed = 0; seed < Seeds; seed++)
        {
            var history = Histories.Generate(new Random(seed));
            var reduced = WholeTurnWindow.Reduce(history, _ => false);

            ContextIntegrityChecker.Check(history, reduced).Should().BeEmpty($"seed {seed}");
            reduced[^1].Should().BeSameAs(history[^1]);
        }
    }

    private static string Describe(ChatMessage m) =>
        $"{m.Role}:{string.Join("+", m.Contents.Select(c => c switch { FunctionCallContent f => "call " + f.CallId, FunctionResultContent r => "result " + r.CallId, TextReasoningContent => "reasoning", _ => c.GetType().Name }))}";

    private static async Task<IEnumerable<ChatMessage>> Apply(string strategy, IReadOnlyList<ChatMessage> history, int target)
    {
        var summarizer = new SummarizingClient();
        IChatReducer reducer = strategy switch
        {
            "drop_oldest(1)" => (IChatReducer)ContextStrategies.DropOldest(1),
            "drop_oldest(3)" => ContextStrategies.DropOldest(3),
            "automatic" => ((IBoundContextStrategy)ContextStrategies.Automatic()).Bind(new ContextStrategyBinding(target, null)),
            "automatic_with_summary" => ((IBoundContextStrategy)ContextStrategies.Automatic(Gateway.ModelRef.Parse("scripted/summarizer")))
                .Bind(new ContextStrategyBinding(target, summarizer)),
            "summarize" => ((IBoundContextStrategy)ContextStrategies.Summarize(Gateway.ModelRef.Parse("scripted/summarizer"), 2)).Bind(new ContextStrategyBinding(target, summarizer)),
            _ => new WholeTurns(target),
        };
        return await reducer.ReduceAsync(history, TestContext.Current.CancellationToken);
    }

    private sealed class WholeTurns(int target) : IChatReducer
    {
        public Task<IEnumerable<ChatMessage>> ReduceAsync(IEnumerable<ChatMessage> messages, CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<ChatMessage>>(WholeTurnWindow.Reduce([.. messages], h => Histories.Tokens(h) <= target));
    }
}

/// <summary>A model that summarises: it answers every request with a short summary.</summary>
internal sealed class SummarizingClient : IChatClient
{
    public int Calls { get; private set; }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Summary: the user asked about orders.")));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

/// <summary>Generated conversations: turns of a user message, rounds of tool calls with their results (some with reasoning), and an answer.</summary>
internal static class Histories
{
    public static List<ChatMessage> Generate(Random random)
    {
        var history = new List<ChatMessage>();
        if (random.Next(4) == 0)
        {
            history.Add(new ChatMessage(ChatRole.System, "Answer briefly."));
        }

        var turns = random.Next(1, 9);
        var call = 0;
        for (var t = 0; t < turns; t++)
        {
            history.Add(new ChatMessage(ChatRole.User, $"Question {t}: {Words(random, random.Next(3, 40))}"));
            for (var round = random.Next(0, 4); round > 0; round--)
            {
                var calls = Enumerable.Range(0, random.Next(1, 4)).Select(_ => $"c{call++}").ToList();
                var asking = new ChatMessage(ChatRole.Assistant, [.. calls.Select(c => new FunctionCallContent(c, "find_order", new Dictionary<string, object?> { ["number"] = c }))]);
                if (random.Next(3) == 0)
                {
                    asking.Contents.Insert(0, new TextReasoningContent("Look it up.") { ProtectedData = "sig" });
                }

                history.Add(asking);
                history.Add(new ChatMessage(ChatRole.Tool, [.. calls.Select(c => new FunctionResultContent(c, $"result of {c}: {Words(random, random.Next(5, 120))}"))]));
            }

            if (t < turns - 1 || random.Next(2) == 0)
            {
                history.Add(new ChatMessage(ChatRole.Assistant, $"Answer {t}: {Words(random, random.Next(3, 60))}"));
            }
        }

        return history;
    }

    public static List<ChatMessage> Turn(string question, params (string Id, string Tool)[] calls)
    {
        var turn = new List<ChatMessage> { new(ChatRole.User, question) };
        if (calls.Length > 0)
        {
            turn.Add(new ChatMessage(ChatRole.Assistant, [.. calls.Select(c => (AIContent)new FunctionCallContent(c.Id, c.Tool))]));
            turn.Add(new ChatMessage(ChatRole.Tool, [.. calls.Select(c => (AIContent)new FunctionResultContent(c.Id, "found"))]));
        }

        turn.Add(new ChatMessage(ChatRole.Assistant, "Done."));
        return turn;
    }

    public static int Tokens(IEnumerable<ChatMessage> messages) =>
        messages.Sum(m => ContextBlock.Estimate(string.Concat(m.Contents.Select(c => c switch
        {
            TextContent t => t.Text,
            FunctionResultContent r => r.Result?.ToString(),
            FunctionCallContent f => f.Name,
            _ => string.Empty,
        }))) + 4);

    private static string Words(Random random, int count) => string.Join(' ', Enumerable.Range(0, count).Select(_ => "word" + random.Next(100)));
}
