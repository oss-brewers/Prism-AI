using CsCheck;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Text;
using PrismRag.Models.Contracts;

namespace PrismRag.Infrastructure.Tests.Text;

/// <summary>Texts of many kinds, from which the property tests build their strings.</summary>
internal static class TextFixtures
{
    public static readonly string[] Fragments =
    [
        "The", " quick", " brown", " fox", " jumps", " over", " the", " lazy", " dog", ".", ",", "!", "?", ";", ":",
        " warranty", " claims", " within", " 24", " months", " 2025", " 3.14159", " 1234567890", " v2.1.0",
        " public", " sealed", " class", " Foo", "(", ")", "{", "}", " =>", " //", " <source id=\"1\">", "</source>",
        "\n", "\n\n", "  ", "\t", " ", "\"", "'", "-", "_", "/", "\\", "@", "#", "$", "%", "&", "*", "[ID:3]",
        " Größenordnung", " été", " naïve", " Ærøskøbing", " привет", " мир", " Γειά", " مرحبا", " שלום", " नमस्ते",
        "你好", "世界", "知识库", "こんにちは", "カタカナ", "안녕하세요", "🙂", "🚀", "👍🏽", "∑", "≥", "€", "©",
    ];

    public static Gen<string> Texts { get; } = Gen.Int[0, Fragments.Length - 1].Array[0, 60].Select(indexes => string.Concat(indexes.Select(index => Fragments[index])));

    public static readonly TiktokenTokenCounter Cl100k = new("cl100k_base");

    public static readonly TiktokenTokenCounter O200k = new("o200k_base");
}

[Trait("Category", "Unit")]
public sealed class TiktokenTokenCounterTests
{
    [Theory]
    [InlineData("cl100k_base", "hello world", 2)]
    [InlineData("cl100k_base", "The quick brown fox jumps over the lazy dog.", 10)]
    [InlineData("o200k_base", "hello world", 2)]
    [InlineData("o200k_base", "The quick brown fox jumps over the lazy dog.", 10)]
    [InlineData("cl100k_base", "", 0)]
    public void Known_strings__count_as_the_encoding_does(string encoding, string text, int expected)
    {
        var counter = encoding == "cl100k_base" ? TextFixtures.Cl100k : TextFixtures.O200k;

        counter.Count(text).Should().Be(expected);
        counter.Name.Should().Be(encoding);
        counter.IsApproximate.Should().BeFalse();
    }

    [Fact]
    public void Messages__count_their_text_and_their_framing() =>
        TextFixtures.Cl100k.Count([new ChatMessage(ChatRole.System, "hello world"), new ChatMessage(ChatRole.User, "hello world")])
            .Should().Be(2 + 4 + 2 + 4 + 3);

    [Fact]
    public void Truncation__never_exceeds_the_limit_and_never_splits_a_surrogate_pair() =>
        TextFixtures.Texts.Select(Gen.Int[0, 40]).Sample((text, limit) =>
        {
            foreach (var counter in new[] { TextFixtures.Cl100k, TextFixtures.O200k })
            {
                var truncated = counter.Truncate(text, limit);
                if (counter.Count(truncated) > limit || !text.StartsWith(truncated, StringComparison.Ordinal) || EndsInsidePair(text, truncated.Length))
                {
                    return false;
                }
            }

            return true;
        });

    [Fact]
    public void Split_ranges__cover_the_text_exactly_and_keep_to_the_limit() =>
        TextFixtures.Texts.Select(Gen.Int[1, 30]).Sample((text, limit) =>
        {
            var ranges = TextFixtures.Cl100k.Split(text, limit);
            var position = 0;
            foreach (var range in ranges)
            {
                var (start, length) = range.GetOffsetAndLength(text.Length);
                var part = text.Substring(start, length);
                if (start != position || length == 0 || EndsInsidePair(text, start + length) || (TextFixtures.Cl100k.Count(part) > limit && part.EnumerateRunes().Count() > 1))
                {
                    return false;
                }

                position += length;
            }

            return position == text.Length;
        });

    [Fact]
    public void A_limit__must_make_sense()
    {
        var negative = () => TextFixtures.Cl100k.Truncate("text", -1);
        var zero = () => TextFixtures.Cl100k.Split("text", 0);
        var unnamed = () => new TiktokenTokenCounter(" ");

        negative.Should().Throw<ArgumentOutOfRangeException>();
        zero.Should().Throw<ArgumentOutOfRangeException>();
        unnamed.Should().Throw<ArgumentException>();
        TextFixtures.Cl100k.Truncate("anything", 0).Should().BeEmpty();
        TextFixtures.Cl100k.Split(string.Empty, 5).Should().BeEmpty();
    }

    [Fact]
    public void A_character_of_more_tokens_than_the_limit__makes_a_range_of_its_own()
    {
        var ranges = TextFixtures.Cl100k.Split("🚀🚀", 1);

        ranges.Select(range => range.GetOffsetAndLength(4)).Should().Equal((0, 2), (2, 2));
    }

    internal static bool EndsInsidePair(string text, int length) =>
        length > 0 && length < text.Length && char.IsHighSurrogate(text[length - 1]) && char.IsLowSurrogate(text[length]);
}

[Trait("Category", "Unit")]
public sealed class FallbackTokenCounterTests
{
    private static readonly FallbackTokenCounter _fallback = FallbackTokenCounter.Instance;

    [Fact]
    public void It_never_counts_fewer_tokens_than_the_exact_counters() =>
        TextFixtures.Texts.Sample(text => _fallback.Count(text) >= Math.Max(TextFixtures.Cl100k.Count(text), TextFixtures.O200k.Count(text)), iter: 2000);

    [Fact]
    public void CJK__is_counted_per_character__two_tokens_each_as_cl100k_takes_up_to_two()
    {
        _fallback.Count("你好世界").Should().Be(8);
        _fallback.Count("こんにちは").Should().Be(10);
        _fallback.Count("1234567").Should().Be(3, "digits go in threes");
        _fallback.Count("\nword").Should().Be(3, "a line break is a token of its own");
        _fallback.Count("привет").Should().Be(6);
    }

    [Fact]
    public void Latin_words__are_counted_a_token_for_every_three_characters__and_say_they_are_approximate()
    {
        _fallback.Count("hello world").Should().Be(4);
        _fallback.Count("a  b").Should().Be(3, "two spaces in a row are a token");
        _fallback.Count("🙂").Should().Be(3);
        _fallback.Count(string.Empty).Should().Be(0);
        _fallback.IsApproximate.Should().BeTrue();
        _fallback.Name.Should().Be("fallback");
    }

    [Fact]
    public void Truncation__keeps_to_the_limit_and_whole_characters() =>
        TextFixtures.Texts.Select(Gen.Int[0, 40]).Sample((text, limit) =>
        {
            var truncated = _fallback.Truncate(text, limit);
            return _fallback.Count(truncated) <= limit && text.StartsWith(truncated, StringComparison.Ordinal) && !TiktokenTokenCounterTests.EndsInsidePair(text, truncated.Length);
        });

    [Fact]
    public void Split_ranges__cover_the_text() =>
        TextFixtures.Texts.Select(Gen.Int[1, 30]).Sample((text, limit) =>
            _fallback.Split(text, limit).Sum(range => range.GetOffsetAndLength(text.Length).Length) == text.Length);
}

[Trait("Category", "Unit")]
public sealed class TokenCounterProviderTests
{
    private readonly TokenCounterProvider _provider = new();

    [Theory]
    [InlineData("cl100k_base", "cl100k_base")]
    [InlineData("cl100k", "cl100k_base")]
    [InlineData("O200K_BASE", "o200k_base")]
    [InlineData("o200k", "o200k_base")]
    public void It_selects_by_the_tokenizer_id(string tokenizer, string expected) =>
        _provider.For(new ModelDescriptor("m", ModelCapabilities.Chat, TokenizerId: tokenizer)).Name.Should().Be(expected);

    [Theory]
    [InlineData("sentencepiece-llama")]
    [InlineData(null)]
    public void An_unknown_or_missing_id__gets_the_fallback_flagged_approximate(string? tokenizer)
    {
        var counter = _provider.For(new ModelDescriptor("m", ModelCapabilities.Chat, TokenizerId: tokenizer));

        counter.Should().BeSameAs(FallbackTokenCounter.Instance);
        counter.IsApproximate.Should().BeTrue();
    }

    [Fact]
    public void A_counter__is_made_once() =>
        _provider.For(new ModelDescriptor("a", ModelCapabilities.Chat, TokenizerId: "cl100k")).Should().BeSameAs(_provider.For(new ModelDescriptor("b", ModelCapabilities.Chat, TokenizerId: "cl100k_base")));
}

[Trait("Category", "Unit")]
public sealed class TokenBudgetTests
{
    [Fact]
    public void The_allocation__follows_the_formula()
    {
        var budget = new TokenBudget(ContextWindow: 8000, ReservedOutput: 1000, Approximate: false);

        var allocation = budget.Allocate(promptTokens: 500, historyTokens: 1000, questionTokens: 100).Value;

        budget.SafetyMargin.Should().Be(400);
        allocation.Should().Be(new TokenAllocation(Input: 6600, Prompt: 500, History: 1000, Question: 100, Knowledge: 5000));
    }

    [Fact]
    public void An_approximate_counter__keeps_twice_the_margin()
    {
        TokenBudget.For(8000, 1000, FallbackTokenCounter.Instance).SafetyMargin.Should().Be(800);
        TokenBudget.For(8000, 1000, TextFixtures.Cl100k).SafetyMargin.Should().Be(400);
    }

    [Fact]
    public void The_history__is_capped_at_thirty_percent_of_the_input()
    {
        var allocation = new TokenBudget(10000, 0, Approximate: false).Allocate(0, 9000, 0).Value;

        allocation.History.Should().Be(2850);
        allocation.Knowledge.Should().Be(9500 - 2850);
    }

    [Fact]
    public void No_room_for_knowledge__is_the_error_context_too_small()
    {
        var allocation = new TokenBudget(4000, 1000, Approximate: false).Allocate(promptTokens: 2500, historyTokens: 0, questionTokens: 400);

        allocation.IsFailure.Should().BeTrue();
        allocation.Error.Code.Should().Be(TokenBudgetErrorCodes.ContextTooSmall);
        new TokenBudget(100, 200, Approximate: true).Allocate(0, 0, 0).Error.Code.Should().Be(TokenBudgetErrorCodes.ContextTooSmall, "the output alone is more than the window");
    }

    [Fact]
    public void Negative_counts__are_refused()
    {
        var allocating = () => new TokenBudget(100, 10, false).Allocate(-1, 0, 0);

        allocating.Should().Throw<ArgumentOutOfRangeException>();
    }
}

[Trait("Category", "Unit")]
public sealed class MessageFitterTests
{
    private readonly MessageFitter _fitter = new(TextFixtures.Cl100k);

    private static List<ChatMessage> History() =>
    [
        new(ChatRole.User, "first question"),
        new(ChatRole.Assistant, "first answer"),
        new(ChatRole.User, "second question"),
        new(ChatRole.Assistant, "second answer"),
        new(ChatRole.Tool, "a tool result"),
        new(ChatRole.User, "third question"),
        new(ChatRole.Assistant, "third answer"),
    ];

    [Fact]
    public void The_most_recent_whole_turns__are_kept()
    {
        var history = History();
        var lastTurn = _fitter.Cost(history[5]) + _fitter.Cost(history[6]);

        var fitted = _fitter.FitHistory(history, lastTurn + 1);

        fitted.Messages.Should().Equal(history[5], history[6]);
        fitted.Tokens.Should().Be(lastTurn);
        fitted.DroppedTurns.Should().Be(2);
        fitted.DroppedMessages.Should().Be(5);
    }

    [Fact]
    public void The_oldest_turns__go_first__and_a_turn_is_never_cut()
    {
        var history = History();
        var lastTwo = history.Skip(2).Sum(_fitter.Cost);

        _fitter.FitHistory(history, lastTwo).Messages.Should().Equal(history.Skip(2));
        _fitter.FitHistory(history, lastTwo - 1).Messages.Should().Equal([history[5], history[6]], "the middle turn does not fit whole");
        _fitter.FitHistory(history, 0).Messages.Should().BeEmpty();
        _fitter.FitHistory([new ChatMessage(ChatRole.Assistant, "a greeting first")], 1000).Messages.Should().ContainSingle("an answer before any question is a turn of its own");
    }

    [Fact]
    public void Passages__are_added_in_rank_order_until_the_budget_is_used_and_the_rest_counted()
    {
        string[] passages = ["one two three", "four five six", "seven eight nine", "ten"];
        var firstTwo = TextFixtures.Cl100k.Count(passages[0]) + TextFixtures.Cl100k.Count(passages[1]);

        var fitted = _fitter.FitPassages(passages, passage => passage, firstTwo + 1);

        fitted.Passages.Should().Equal(passages[0], passages[1]);
        fitted.Tokens.Should().Be(firstTwo);
        fitted.Dropped.Should().Be(2, "the third does not fit, and rank order stops there");
    }
}

/// <summary>The completion criterion: the budget never lets a request grow beyond the model's window.</summary>
[Trait("Category", "Unit")]
public sealed class TokenBudgetProperties
{
    private static readonly Gen<(int Window, int Output, string Prompt, string[] History, string Question, string[] Passages, bool Fallback)> _requests =
        Gen.Select(
            Gen.Int[512, 16000],
            Gen.Int[0, 2000],
            TextFixtures.Texts,
            TextFixtures.Texts.Array[0, 12],
            TextFixtures.Texts,
            TextFixtures.Texts.Array[0, 30],
            Gen.Bool,
            (window, output, prompt, history, question, passages, fallback) => (window, output, prompt, history, question, passages, fallback));

    [Fact]
    public void Budgeting_never_produces_a_request_above_the_window() =>
        _requests.Sample(request =>
        {
            ITokenCounter counter = request.Fallback ? FallbackTokenCounter.Instance : TextFixtures.Cl100k;
            var fitter = new MessageFitter(counter);
            var messages = request.History.Select((text, index) => new ChatMessage(index % 2 == 0 ? ChatRole.User : ChatRole.Assistant, text)).ToList();
            var historyTokens = messages.Sum(fitter.Cost);
            var budget = TokenBudget.For(request.Window, request.Output, counter);
            var allocation = budget.Allocate(counter.Count(request.Prompt) + TokenCounterBase.PerMessage, historyTokens, counter.Count(request.Question) + TokenCounterBase.PerMessage + TokenCounterBase.PerRequest);
            if (allocation.IsFailure)
            {
                return allocation.Error.Code == TokenBudgetErrorCodes.ContextTooSmall;
            }

            var history = fitter.FitHistory(messages, allocation.Value.History);
            var passages = fitter.FitPassages(request.Passages, passage => passage, allocation.Value.Knowledge);
            var sent = new List<ChatMessage> { new(ChatRole.System, request.Prompt + string.Concat(passages.Passages)) };
            sent.AddRange(history.Messages);
            sent.Add(new ChatMessage(ChatRole.User, request.Question));

            // The request as sent, with the passages joined into the prompt, and the answer's tokens still fit the window.
            return counter.Count(sent) + request.Output <= request.Window;
        });
}
