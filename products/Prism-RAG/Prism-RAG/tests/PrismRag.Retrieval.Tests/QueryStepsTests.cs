using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.Models.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Pipeline;
using PrismRag.Retrieval.Ranking;

namespace PrismRag.Retrieval.Tests;

/// <summary>A chat model that answers each prompt with what a function makes of it, and keeps the prompts.</summary>
internal sealed class PromptChatClient(Func<string, string> answer) : IChatClient
{
    public ConcurrentQueue<string> Prompts { get; } = new();

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var prompt = messages.Last(message => message.Role == ChatRole.User).Text;
        Prompts.Enqueue(prompt);
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer(prompt))));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

/// <summary>A reranker that scores each document by a function of it, after an optional delay or with a failure.</summary>
internal sealed class FunctionReranker(Func<string, double> score, TimeSpan delay = default, Exception? failure = null) : IReranker
{
    public int Calls { get; private set; }

    public async Task<IReadOnlyList<RerankScore>> RerankAsync(string query, IReadOnlyList<string> documents, RerankOptions? options = null, CancellationToken cancellationToken = default)
    {
        Calls++;
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, cancellationToken);
        }

        return failure is null ? [.. documents.Select((document, index) => new RerankScore(index, score(document)))] : throw failure;
    }
}

internal static class Steps
{
    public static QueryModelCalls Calls(RetrievalHarness harness) => new(harness.Models, new QueryModelCache(TimeProvider.System));

    public static async Task RunAsync(IBuiltInRetrievalStep step, RetrievalContext context) => await step.InvokeAsync(context, Contexts.Done, TestContext.Current.CancellationToken);

    public static IReadOnlyList<string> Notes(RetrievalRun run) => run.TakeNotes();

    public static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();
}

[Trait("Category", "Unit")]
public sealed class MultiTurnRewriteStepTests
{
    private static readonly RetrievalTurn[] _history = [new("user", "Who leads the Leeds office?"), new("assistant", "Ada Lovelace leads it.")];

    private static RetrievalRequest Request(bool multiTurn = true, IReadOnlyList<RetrievalTurn>? history = null) =>
        new("When did she start?", [Records.Dataset]) { Settings = RetrievalSettings.Default with { MultiTurn = multiTurn }, History = history };

    [Fact]
    public async Task A_follow_up__is_rewritten_with_the_history__and_the_original_is_in_the_trace()
    {
        using var harness = new RetrievalHarness();
        var model = new PromptChatClient(_ => """{"question": "When did Ada Lovelace start at the Leeds office?"}""");
        harness.Models.Chat = model;
        var (context, run) = Contexts.For(Request(history: _history));

        await Steps.RunAsync(new MultiTurnRewriteStep(Steps.Calls(harness)), context);

        context.Query.Should().Be("When did Ada Lovelace start at the Leeds office?");
        Steps.Notes(run).Should().ContainSingle().Which.Should().Contain("\"When did she start?\"");
        model.Prompts.Single().Should().Contain("user: Who leads the Leeds office?\nassistant: Ada Lovelace leads it.").And.Contain("Last question:\nWhen did she start?");
        harness.Models.Uses.Should().ContainSingle().Which.Feature.Should().Be("retrieval.rewrite");
    }

    [Fact]
    public async Task A_question_that_stands_alone__is_kept__and_asked_again_is_answered_from_the_cache()
    {
        using var harness = new RetrievalHarness();
        var model = new PromptChatClient(_ => """{"question": "When did she start?"}""");
        harness.Models.Chat = model;
        var calls = Steps.Calls(harness);
        var (context, run) = Contexts.For(Request(history: _history));
        var (again, _) = Contexts.For(Request(history: _history));

        await Steps.RunAsync(new MultiTurnRewriteStep(calls), context);
        await Steps.RunAsync(new MultiTurnRewriteStep(calls), again);

        context.Query.Should().Be("When did she start?");
        Steps.Notes(run).Should().ContainSingle().Which.Should().Contain("stands alone");
        model.Prompts.Should().ContainSingle("the second asks the cache");
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Without_the_setting_or_a_history__no_model_is_called(bool multiTurn, bool withHistory)
    {
        using var harness = new RetrievalHarness();
        harness.Models.Chat = new PromptChatClient(_ => throw new InvalidOperationException("No call is made."));
        var (context, run) = Contexts.For(Request(multiTurn, withHistory ? _history : null));

        await Steps.RunAsync(new MultiTurnRewriteStep(Steps.Calls(harness)), context);

        context.Query.Should().Be("When did she start?");
        harness.Models.Uses.Should().BeEmpty();
        Steps.Notes(run).Should().HaveCount(multiTurn ? 1 : 0);
    }

    [Fact]
    public async Task A_model_that_fails_or_gives_no_question__leaves_the_question_with_a_note()
    {
        using var harness = new RetrievalHarness();
        var (failed, failedRun) = Contexts.For(Request(history: _history));
        await Steps.RunAsync(new MultiTurnRewriteStep(Steps.Calls(harness)), failed);
        harness.Models.Chat = new PromptChatClient(_ => "I cannot tell.");
        var (empty, emptyRun) = Contexts.For(Request(history: _history));
        await Steps.RunAsync(new MultiTurnRewriteStep(Steps.Calls(harness)), empty);

        failed.Query.Should().Be("When did she start?");
        Steps.Notes(failedRun).Single().Should().Contain("failed");
        Steps.Notes(emptyRun).Single().Should().Contain("gave no question");
    }
}

[Trait("Category", "Unit")]
public sealed class KeywordAnalysisStepTests
{
    [Fact]
    public async Task The_key_terms__are_added_to_the_keyword_query_with_the_strongest_weight__and_not_to_the_vector()
    {
        using var harness = new RetrievalHarness();
        harness.Models.Chat = new PromptChatClient(prompt => prompt.StartsWith("List up to 8", StringComparison.Ordinal) ? """{"terms": ["holiday", "annual leave", "holiday"]}""" : "{}");
        await harness.SeedAsync(new Seed("a", "Annual leave is booked in the portal."), new Seed("b", "Parking is behind the building."));

        var response = await harness.ResponseAsync("How do I book time off?", request => request with { Settings = request.Settings with { KeywordAnalysis = true, SimilarityThreshold = 0 }, IncludeTrace = true });

        var lexical = harness.Search.Searches.Last().Lexical!;
        var terms = lexical.Terms.ToDictionary(term => term.Text, term => term.Weight, StringComparer.Ordinal);
        terms.Should().ContainKeys("holiday", "annual", "leave");
        terms["holiday"].Should().Be(terms.Values.Max());
        response.Trace!.Steps.Single(step => step.Id == RetrievalSteps.Expansion).Notes.Single().Should().Contain("holiday, annual leave");
        response.Chunks.Select(chunk => chunk.Id).Should().Contain("a");
    }

    [Fact]
    public async Task A_failure__degrades_to_the_question_alone()
    {
        using var harness = new RetrievalHarness();
        await harness.SeedAsync(new Seed("a", "Annual leave is booked in the portal."));

        var response = await harness.ResponseAsync("annual leave", request => request with { Settings = request.Settings with { KeywordAnalysis = true }, IncludeTrace = true });

        response.Chunks.Should().ContainSingle();
        response.Trace!.Steps.Single(step => step.Id == RetrievalSteps.Expansion).Notes.Single().Should().Contain("failed");
    }
}

[Trait("Category", "Unit")]
public sealed class CrossLanguageStepTests
{
    [Fact]
    public async Task Each_translation__is_a_variant_whose_terms_the_keyword_query_ORs_in()
    {
        using var harness = new RetrievalHarness();
        var model = new PromptChatClient(_ => """{"de": "Urlaub buchen", "fr": "réserver des congés"}""");
        harness.Models.Chat = model;
        await harness.SeedAsync(new Seed("de", "Den Urlaub buchen Sie im Portal."), new Seed("en", "Parking is behind the building."));

        var response = await harness.ResponseAsync("book leave", request => request with { Settings = request.Settings with { CrossLanguages = ["de", "fr"], SimilarityThreshold = 0 }, IncludeTrace = true });

        model.Prompts.Single().Should().Contain("into each of these languages: de, fr");
        var lexical = harness.Search.Searches.Last().Lexical!;
        lexical.Terms.Select(term => term.Text).Should().Contain("urlaub");
        lexical.MinimumShouldMatch.Should().BeLessThan(0.3, "the term match is lowered in proportion");
        response.Chunks.Select(chunk => chunk.Id).Should().Contain("de", "a German chunk is found by the German variant");
        response.Trace!.Steps.Single(step => step.Id == RetrievalSteps.Expansion).Notes.Single().Should().Contain("de, fr");
    }

    [Fact]
    public async Task No_translation__or_a_failure__is_skipped_with_a_note()
    {
        using var harness = new RetrievalHarness();
        harness.Models.Chat = new PromptChatClient(_ => """{"es": "otro"}""");
        await harness.SeedAsync(new Seed("en", "Leave is booked in the portal."));

        var response = await harness.ResponseAsync("book leave", request => request with { Settings = request.Settings with { CrossLanguages = ["de"], KeywordAnalysis = true }, IncludeTrace = true });

        var notes = response.Trace!.Steps.Single(step => step.Id == RetrievalSteps.Expansion).Notes;
        notes.Should().Contain(note => note.Contains("gave no translation", StringComparison.Ordinal)).And.Contain(note => note.Contains("gave no terms", StringComparison.Ordinal));
    }
}

[Trait("Category", "Unit")]
public sealed class MetadataConditionTranslatorTests
{
    private static readonly MetadataFieldDefinition[] _fields =
    [
        new("department", "text"), new("pages", "number"), new("published", "date"), new("draft", "boolean"), new("topics", "list"),
    ];

    private static Filter? One(string key, string op, string? value = null) =>
        MetadataConditionTranslator.Translate([new MetadataCondition(key, op, value is null ? null : Steps.Json(value))], "and", _fields).Filter;

    [Theory]
    [InlineData("department", "=", "\"Finance\"", """{"op":"eq","field":"metadata.department","value":"Finance"}""")]
    [InlineData("department", "≠", "\"Finance\"", """{"op":"not","operand":{"op":"eq","field":"metadata.department","value":"Finance"}}""")]
    [InlineData("department", "contains", "\"fin\"", """{"op":"contains","field":"metadata.department","text":"fin"}""")]
    [InlineData("department", "not contains", "\"fin\"", """{"op":"not","operand":{"op":"contains","field":"metadata.department","text":"fin"}}""")]
    [InlineData("department", "starts with", "\"Fi\"", """{"op":"startsWith","field":"metadata.department","text":"Fi"}""")]
    [InlineData("department", "ends with", "\"ce\"", """{"op":"endsWith","field":"metadata.department","text":"ce"}""")]
    [InlineData("department", "in", "[\"Finance\",\"Legal\"]", """{"op":"in","field":"metadata.department","values":["Finance","Legal"]}""")]
    [InlineData("department", "not in", "[\"Legal\"]", """{"op":"not","operand":{"op":"in","field":"metadata.department","values":["Legal"]}}""")]
    [InlineData("pages", ">", "10", """{"op":"range","field":"metadata.pages","from":10.0,"includeFrom":false,"includeTo":true}""")]
    [InlineData("pages", "≥", "\"10\"", """{"op":"range","field":"metadata.pages","from":10.0,"includeFrom":true,"includeTo":true}""")]
    [InlineData("pages", "<", "10", """{"op":"range","field":"metadata.pages","to":10.0,"includeFrom":true,"includeTo":false}""")]
    [InlineData("pages", "≤", "10", """{"op":"range","field":"metadata.pages","to":10.0,"includeFrom":true,"includeTo":true}""")]
    [InlineData("published", "≥", "\"1 March 2024\"", """{"op":"range","field":"metadata.published","from":"2024-03-01","includeFrom":true,"includeTo":true}""")]
    [InlineData("published", "≥", "2024", """{"op":"range","field":"metadata.published","from":"2024-01-01","includeFrom":true,"includeTo":true}""")]
    [InlineData("draft", "=", "false", """{"op":"eq","field":"metadata.draft","value":false}""")]
    [InlineData("topics", "contains", "\"energy\"", """{"op":"eq","field":"metadata.topics","value":"energy"}""")]
    [InlineData("topics", "is empty", null, """{"op":"not","operand":{"op":"exists","field":"metadata.topics"}}""")]
    [InlineData("topics", "is not empty", null, """{"op":"exists","field":"metadata.topics"}""")]
    public void Each_operator__translates_for_its_type(string key, string op, string? value, string filter)
    {
        var translated = One(key, op, value);

        translated.Should().NotBeNull();
        JsonDocument.Parse(FilterSerializer.Serialize(translated!)).RootElement.GetRawText().Should().Be(JsonDocument.Parse(filter).RootElement.GetRawText());
    }

    [Theory]
    [InlineData("pages", "contains", "\"x\"")]
    [InlineData("pages", "=", "\"many\"")]
    [InlineData("department", ">", "\"A\"")]
    [InlineData("draft", "=", "\"perhaps\"")]
    [InlineData("department", "in", "\"Finance\"")]
    [InlineData("department", "=", null)]
    [InlineData("published", "≥", "\"soon\"")]
    [InlineData("published", "≥", "0")]
    [InlineData("published", "≥", "true")]
    [InlineData("pages", "in", "[]")]
    [InlineData("pages", "in", "[1,\"x\"]")]
    [InlineData("pages", "starts with", "\"1\"")]
    [InlineData("topics", "starts with", "\"en\"")]
    [InlineData("topics", "ends with", "\"gy\"")]
    [InlineData("department", "=", "\"\"")]
    [InlineData("department", "=", "true")]
    [InlineData("department", "<", "\"B\"")]
    [InlineData("draft", "contains", "true")]
    [InlineData("pages", "≤", "\"few\"")]
    [InlineData("department", "between", "\"A\"")]
    public void An_operator_the_type_does_not_take__or_a_value_not_of_it__is_refused(string key, string op, string? value)
    {
        One(key, op, value).Should().BeNull();
    }

    [Fact]
    public void Conditions_join_with_and_or_or__and_an_unknown_field_refuses_them_all()
    {
        MetadataCondition[] two = [new("department", "=", Steps.Json("\"Finance\"")), new("pages", ">", Steps.Json("3"))];

        FilterSerializer.Serialize(MetadataConditionTranslator.Translate(two, "or", _fields).Filter!).Should().StartWith("""{"op":"or",""");
        FilterSerializer.Serialize(MetadataConditionTranslator.Translate(two, "and", _fields).Filter!).Should().StartWith("""{"op":"and",""");
        var (filter, problems) = MetadataConditionTranslator.Translate([.. two, new("author", "=", Steps.Json("\"Ada\""))], "and", _fields);
        filter.Should().BeNull();
        problems.Should().ContainSingle().Which.Should().Contain("no metadata field author");
        MetadataConditionTranslator.Translate([], "and", _fields).Filter.Should().BeNull();
    }

    [Fact]
    public void The_filter__evaluates_in_memory_as_the_store_would()
    {
        var record = new IndexRecord
        {
            Id = "r",
            Workspace = Records.Workspace,
            Dataset = Records.Dataset,
            Fields = new Dictionary<string, object?> { [IndexFields.Metadata] = Steps.Json("""{"department":"Finance","pages":12,"topics":["energy","water"],"draft":false}"""), [IndexFields.Kind] = "text" },
        };

        bool Matches(string key, string op, string? value) => FilterEvaluator.Matches(One(key, op, value)!, record);

        Matches("department", "=", "\"finance\"").Should().BeTrue();
        Matches("department", "starts with", "\"Fin\"").Should().BeTrue();
        Matches("department", "ends with", "\"nce\"").Should().BeTrue();
        Matches("department", "not in", "[\"Legal\"]").Should().BeTrue();
        Matches("pages", ">", "12").Should().BeFalse();
        Matches("pages", "≥", "12").Should().BeTrue();
        Matches("pages", "<", "20").Should().BeTrue();
        Matches("topics", "contains", "\"water\"").Should().BeTrue();
        Matches("draft", "=", "true").Should().BeFalse();
        Matches("published", "is empty", null).Should().BeTrue();
        FilterEvaluator.Matches(Filter.Eq(IndexFields.Kind, "text"), record).Should().BeTrue();
        FilterEvaluator.Matches(Filter.Or(Filter.Eq(IndexFields.Kind, "child"), Filter.Exists("metadata.pages")), record).Should().BeTrue();
    }

    private static IndexRecord Record(object? metadata, Dictionary<string, object?>? more = null)
    {
        var fields = new Dictionary<string, object?>(more ?? [], StringComparer.Ordinal) { [IndexFields.Metadata] = metadata };
        return new IndexRecord { Id = "r", Workspace = Records.Workspace, Dataset = Records.Dataset, Fields = fields };
    }

    [Fact]
    public void The_evaluator__compares_by_the_kind_of_value__and_a_value_that_does_not_compare_never_matches()
    {
        var record = Record(Steps.Json("""{"pages":"12","draft":true,"size":3.5,"empty":null,"title":"Annual report"}"""), new() { [IndexFields.Pages] = Steps.Json("[1,2]") });

        FilterEvaluator.Matches(Filter.Range("metadata.pages", 10, 20), record).Should().BeTrue("a number written as text compares as a number");
        FilterEvaluator.Matches(Filter.Range("metadata.pages", 13, null), record).Should().BeFalse();
        FilterEvaluator.Matches(Filter.Range("metadata.pages", null, 12, includeTo: false), record).Should().BeFalse();
        FilterEvaluator.Matches(Filter.Eq("metadata.draft", true), record).Should().BeTrue();
        FilterEvaluator.Matches(Filter.Eq("metadata.draft", "true"), record).Should().BeTrue("a Boolean reads as its text");
        FilterEvaluator.Matches(Filter.Eq("metadata.size", 3.5), record).Should().BeTrue();
        FilterEvaluator.Matches(Filter.Range("metadata.title", 1, null), record).Should().BeFalse("a text does not compare with a number");
        FilterEvaluator.Matches(Filter.Eq("metadata.title", true), record).Should().BeFalse();
        FilterEvaluator.Matches(Filter.Exists("metadata.empty"), record).Should().BeFalse();
        FilterEvaluator.Matches(Filter.Contains("metadata.empty", "x"), record).Should().BeFalse();
        FilterEvaluator.Matches(Filter.Contains("metadata.title", "REPORT"), record).Should().BeTrue();
        FilterEvaluator.Matches(Filter.StartsWith("metadata.size", "3"), record).Should().BeTrue();
        FilterEvaluator.Matches(Filter.EndsWith("metadata.missing", "x"), record).Should().BeFalse();
        FilterEvaluator.Matches(Filter.In(IndexFields.Pages, [2, 5]), record).Should().BeTrue("a list field matches when an item does");
        FilterEvaluator.Matches(Filter.Eq("metadata.title", "annual report"), Record(Steps.Json("[1]"))).Should().BeFalse("metadata that is not an object has no keys");
        FilterEvaluator.Matches(Filter.Exists("metadata.title"), Record(null)).Should().BeFalse();
    }
}

[Trait("Category", "Unit")]
public sealed class QueryModelCallsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("no object here")]
    [InlineData("} and then {")]
    [InlineData("{not json}")]
    public void An_answer_without_a_JSON_object__is_none(string? answer)
    {
        QueryModelCalls.Parse(answer).Should().BeNull();
    }

    [Fact]
    public void A_JSON_object__is_read_from_a_code_fence_or_a_sentence()
    {
        QueryModelCalls.Parse("```json\n{\"question\":\"q\"}\n```")!.Value.GetProperty("question").GetString().Should().Be("q");
        QueryModelCalls.Parse("Here it is: {\"terms\":[\"a\"]} as asked.")!.Value.GetProperty("terms").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task The_cache__keeps_an_answer_ten_minutes__keeps_no_none__and_drops_the_oldest_when_full()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero));
        var cache = new QueryModelCache(clock);
        var asked = 0;
        Task<JsonElement?> Ask(CancellationToken token)
        {
            asked++;
            return Task.FromResult<JsonElement?>(Steps.Json("{}"));
        }

        var ct = TestContext.Current.CancellationToken;
        await cache.GetAsync("m", "first", Ask, ct);
        await cache.GetAsync("m", "first", Ask, ct);
        asked.Should().Be(1);
        await cache.GetAsync("m", "nothing", _ => Task.FromResult<JsonElement?>(null), ct);
        (await cache.GetAsync("m", "nothing", Ask, ct)).Should().NotBeNull("no answer is not kept");
        clock.Advance(QueryModelCache.Lifetime + TimeSpan.FromSeconds(1));
        await cache.GetAsync("m", "first", Ask, ct);
        asked.Should().Be(3);

        for (var index = 0; index < QueryModelCache.Capacity; index++)
        {
            clock.Advance(TimeSpan.FromTicks(1));
            await cache.GetAsync("m", $"prompt {index}", Ask, ct);
        }

        asked = 0;
        await cache.GetAsync("m", "first", Ask, ct);
        asked.Should().Be(1, "the oldest answer made room for the newest");
        await cache.GetAsync("m", $"prompt {QueryModelCache.Capacity - 1}", Ask, ct);
        asked.Should().Be(1);
    }
}

[Trait("Category", "Component")]
public sealed class MetadataFilterStepTests
{
    private static readonly MetadataFieldDefinition[] _fields = [new("year", "number", "The year of the report"), new("department", "text", Values: ["Finance", "Legal"])];

    private static async Task<RetrievalHarness> HarnessAsync(SearchCapabilities masked = SearchCapabilities.None)
    {
        var harness = new RetrievalHarness(masked);
        harness.Catalog.Datasets[harness.Dataset] = harness.Catalog.Datasets[harness.Dataset] with { MetadataFields = _fields };
        await harness.SeedAsync(
            new Seed("old", "The annual report of the region.") { Metadata = new Dictionary<string, object?> { ["year"] = 2023, ["department"] = "Finance" } },
            new Seed("new", "The annual report of the region, revised.") { Metadata = new Dictionary<string, object?> { ["year"] = 2025, ["department"] = "Legal" } },
            new Seed("none", "The annual report draft."));
        return harness;
    }

    private static Func<RetrievalRequest, RetrievalRequest> With(MetadataFilterSettings filter) => request => request with { Settings = request.Settings with { MetadataFilter = filter, SimilarityThreshold = 0 }, IncludeTrace = true };

    private static readonly MetadataFilterSettings _since2024 = new("manual", [new MetadataCondition("year", "≥", Steps.Json("2024"))]);

    [Fact]
    public async Task A_manual_condition__excludes_the_older_documents()
    {
        using var harness = await HarnessAsync();

        var response = await harness.ResponseAsync("annual report", With(_since2024));

        response.Chunks.Select(chunk => chunk.Id).Should().Equal("new");
        harness.Search.Searches.Last().Filter.Should().NotBeNull();
    }

    [Fact]
    public async Task The_automatic_mode__draws_the_same_condition_from_the_question()
    {
        using var harness = await HarnessAsync();
        var model = new PromptChatClient(_ => """{"logic":"and","conditions":[{"key":"year","operator":"≥","value":2024}]}""");
        harness.Models.Chat = model;

        var response = await harness.ResponseAsync("annual reports since 2024", With(new MetadataFilterSettings("auto")));

        response.Chunks.Select(chunk => chunk.Id).Should().Equal(["new"], string.Join(" | ", response.Trace!.Steps.Select(step => $"{step.Id}:{step.Candidates}:{string.Join(";", step.Notes)}")));
        model.Prompts.Single().Should().Contain("\"key\":\"year\"").And.Contain("\"key\":\"department\"").And.Contain("Question:\nannual reports since 2024");
        response.Trace!.Steps.Single(step => step.Id == RetrievalSteps.MetadataFilter).Notes.Should().Contain(note => note.Contains("year ≥ 2024", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_semi_automatic_mode__offers_the_chosen_fields_alone()
    {
        using var harness = await HarnessAsync();
        var model = new PromptChatClient(_ => """{"conditions":[{"key":"year","operator":"≥","value":2024}]}""");
        harness.Models.Chat = model;

        var response = await harness.ResponseAsync("annual report", With(new MetadataFilterSettings("semi", Fields: ["department"])));

        model.Prompts.Single().Should().Contain("\"key\":\"department\"").And.NotContain("\"key\":\"year\"");
        response.Chunks.Should().HaveCount(3, "the model named a field it was not offered, so no filter applies");
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("""{"conditions":[{"key":"author","operator":"=","value":"Ada"}]}""")]
    [InlineData("""{"conditions":[]}""")]
    [InlineData("""{"conditions":"year"}""")]
    [InlineData("""{"conditions":[1,{"key":2,"operator":"="},{"key":"year"},{"key":"year","operator":7}]}""")]
    [InlineData("""{"conditions":[{"key":"year","operator":"≥"}]}""")]
    public async Task An_answer_that_does_not_check_out__means_no_filter(string answer)
    {
        using var harness = await HarnessAsync();
        harness.Models.Chat = new PromptChatClient(_ => answer);

        var response = await harness.ResponseAsync("annual report", With(new MetadataFilterSettings("auto")));

        response.Chunks.Should().HaveCount(3);
    }

    [Fact]
    public async Task The_model_may_join_its_conditions_with_or__and_a_failing_model_means_no_filter()
    {
        using var harness = await HarnessAsync();
        harness.Models.Chat = new PromptChatClient(_ => """{"logic":"or","conditions":[{"key":"year","operator":"=","value":2023},{"key":"department","operator":"=","value":"Legal"}]}""");

        var response = await harness.ResponseAsync("annual report", With(new MetadataFilterSettings("auto")));

        response.Chunks.Select(chunk => chunk.Id).Should().BeEquivalentTo(["old", "new"]);
        response.Trace!.Steps.Single(step => step.Id == RetrievalSteps.MetadataFilter).Notes.Should().Contain(note => note.Contains(" or ", StringComparison.Ordinal));

        harness.Models.Chat = new PromptChatClient(_ => throw new InvalidOperationException("The model is down."));
        var failed = await harness.ResponseAsync("annual report again", With(new MetadataFilterSettings("auto")));
        failed.Chunks.Should().HaveCount(3);
        failed.Trace!.Steps.Single(step => step.Id == RetrievalSteps.MetadataFilter).Notes.Should().Contain(note => note.Contains("The model is down.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task In_the_store_or_on_the_candidates__the_filter_gives_the_same_results()
    {
        using var pushed = await HarnessAsync();
        using var applied = await HarnessAsync(SearchCapabilities.FilterPushdown);

        var inStore = await pushed.ResponseAsync("annual report", With(_since2024 with { Conditions = [new MetadataCondition("department", "in", Steps.Json("[\"Legal\",\"Finance\"]")), new MetadataCondition("year", "<", Steps.Json("2025"))] }));
        var inMemory = await applied.ResponseAsync("annual report", With(_since2024 with { Conditions = [new MetadataCondition("department", "in", Steps.Json("[\"Legal\",\"Finance\"]")), new MetadataCondition("year", "<", Steps.Json("2025"))] }));

        inStore.Chunks.Select(chunk => chunk.Id).Should().Equal("old");
        inMemory.Chunks.Select(chunk => chunk.Id).Should().Equal(inStore.Chunks.Select(chunk => chunk.Id));
        inMemory.Trace!.Steps.Single(step => step.Id == RetrievalSteps.MetadataFilter).Notes.Single().Should().Contain("applied to the candidates");
        applied.Search.Searches.Should().OnlyContain(search => search.Filter == null || !FilterSerializer.Serialize(search.Filter).Contains("metadata", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_manual_condition_on_a_field_the_datasets_lack__refuses_the_retrieval()
    {
        using var harness = await HarnessAsync();

        var result = await harness.RetrieveAsync("annual report", With(new MetadataFilterSettings("manual", [new MetadataCondition("author", "=", Steps.Json("\"Ada\""))])));

        result.IsFailure.Should().BeTrue();
        result.Error.Message.Should().Contain("no metadata field author");
    }

    [Fact]
    public async Task Datasets_without_fields__skip_the_automatic_filter()
    {
        using var harness = new RetrievalHarness();
        await harness.SeedAsync(new Seed("a", "The annual report."));

        var response = await harness.ResponseAsync("annual report", With(new MetadataFilterSettings("auto")));

        response.Chunks.Should().ContainSingle();
        response.Trace!.Steps.Single(step => step.Id == RetrievalSteps.MetadataFilter).Notes.Single().Should().Contain("no metadata fields");
    }
}

[Trait("Category", "Component")]
public sealed class RerankRankingTests
{
    private static async Task<RetrievalHarness> HarnessAsync(IReranker reranker, Dictionary<string, string?>? settings = null)
    {
        var harness = new RetrievalHarness(settings: settings);
        harness.Models.Reranker = reranker;
        await harness.SeedAsync(new Seed("short", "solar panels"), new Seed("long", "solar panels on the roofs of the town hall and the school"), new Seed("mid", "solar panels on the roof"));
        return harness;
    }

    private static Func<RetrievalRequest, RetrievalRequest> With(double keywordWeight) => request => request with
    {
        Settings = request.Settings with { RerankModel = "rerank@main@scripted", KeywordWeight = keywordWeight, SimilarityThreshold = 0 },
        IncludeTrace = true,
    };

    [Fact]
    public async Task The_order__follows_the_rerank_scores_in_place_of_the_vector_similarity()
    {
        using var harness = await HarnessAsync(new FunctionReranker(text => text.Length / 100.0));

        var response = await harness.ResponseAsync("solar panels", With(0));
        var blended = await harness.ResponseAsync("solar panels", With(0.5));

        response.Chunks.Select(chunk => chunk.Id).Should().Equal("long", "mid", "short");
        response.Chunks.Should().OnlyContain(chunk => Math.Abs(chunk.Relevance - chunk.SemanticSimilarity) < 1e-9, "with no keyword weight the relevance is the rerank score");
        blended.Chunks.Should().OnlyContain(chunk => Math.Abs(chunk.Relevance - ((0.5 * chunk.KeywordSimilarity) + (0.5 * chunk.SemanticSimilarity))) < 1e-9);
        harness.Models.Uses.Should().Contain(use => use.Feature == RankingStep.RerankFeature);
    }

    [Fact]
    public async Task A_rerank_model_that_takes_too_long_or_fails__leaves_the_hybrid_ranking_with_a_note()
    {
        using var slow = await HarnessAsync(new FunctionReranker(_ => 1, TimeSpan.FromSeconds(5)), new Dictionary<string, string?> { ["PrismRag:Retrieval:Ranking:RerankTimeout"] = "00:00:00.100" });
        using var failing = await HarnessAsync(new FunctionReranker(_ => 1, failure: new TransientPortException("down")));
        using var none = new RetrievalHarness();
        await none.SeedAsync(new Seed("a", "solar panels"));

        var timedOut = await slow.ResponseAsync("solar panels", With(0));
        var failed = await failing.ResponseAsync("solar panels", With(0));
        var missing = await none.ResponseAsync("solar panels", With(0));
        var unparsed = await none.ResponseAsync("solar panels", request => With(0)(request) with { Settings = With(0)(request).Settings with { RerankModel = "not a reference" } });

        static string Note(RetrievalResponse response) => response.Trace!.Steps.Single(step => step.Id == RetrievalSteps.Ranking).Notes.Single();
        Note(timedOut).Should().Contain("took longer");
        Note(failed).Should().Contain("failed");
        Note(missing).Should().Contain("cannot be used");
        Note(unparsed).Should().Contain("not a model reference");
        timedOut.Chunks.Should().HaveCount(3);
    }

    [Fact]
    public async Task A_records_share__lowers_its_datasets_priority_as_it_is_now()
    {
        using var harness = new RetrievalHarness();
        harness.Catalog.Datasets[harness.Dataset] = harness.Catalog.Datasets[harness.Dataset] with { Priority = 1 };
        await harness.SeedAsync(new Seed("main", "solar power in the region"), new Seed("references", "solar power in the region") { Share = 0.2 });

        var response = await harness.ResponseAsync("solar power", request => request with { Settings = request.Settings with { SimilarityThreshold = 0 } });

        response.Chunks.Select(chunk => chunk.Id).Should().Equal("main", "references");
        (response.Chunks[0].FeatureBoost - response.Chunks[1].FeatureBoost).Should().BeApproximately(0.8, 1e-9);
    }
}

[Trait("Category", "Unit")]
public sealed class ParentExpansionStepTests
{
    private static RankedRecord Ranked(string id, double relevance, string kind = "text", string? parent = null, string? text = null)
    {
        var fields = new Dictionary<string, object?> { [IndexFields.Kind] = kind, [IndexFields.Text] = text ?? id };
        if (parent is not null)
        {
            fields[IndexFields.ParentId] = parent;
        }

        return new RankedRecord(new IndexRecord { Id = id, Workspace = Records.Workspace, Dataset = Records.Dataset, Fields = fields }, relevance, 0, 0, 0);
    }

    private static IndexRecord Parent(string id, string text) => new() { Id = id, Workspace = Records.Workspace, Dataset = Records.Dataset, Fields = new Dictionary<string, object?> { [IndexFields.Kind] = "text", [IndexFields.Text] = text } };

    [Fact]
    public void A_child__is_replaced_by_its_parent_once__at_its_best_childs_place__with_the_childs_spans()
    {
        RankedRecord[] page = [Ranked("c1", 0.9, "child", "p", "Rooftop panels."), Ranked("t", 0.8), Ranked("c2", 0.7, "child", "p", "Wind farms."), Ranked("c3", 0.6, "child", "gone")];
        var parents = new Dictionary<string, IndexRecord> { ["p"] = Parent("p", "Rooftop panels. Wind farms. Storage.") };

        var expanded = ParentExpansionStep.Expand(page, parents);

        expanded.Select(ranked => ranked.Record.Id).Should().Equal("p", "t", "c3");
        expanded[0].Relevance.Should().Be(0.9);
        expanded[0].MatchedSpans.Should().Equal("Rooftop panels.", "Wind farms.");
    }

    [Fact]
    public void The_highlight_of_a_parent__marks_its_childrens_spans()
    {
        var highlighted = Highlighter.Highlight("Rooftop panels. Wind <farms>. Storage.", [], Analysis.Analyzers.For("en"), ["Wind <farms>."]);

        highlighted.Should().Be("Rooftop panels. <em>Wind &lt;farms&gt;.</em> Storage.");
    }

    [Fact]
    public async Task The_retrieval__returns_the_parent_of_children_found__and_not_with_expansion_off()
    {
        using var harness = new RetrievalHarness();
        await harness.SeedAsync(
            new Seed("parent", "Rooftop panels added capacity. Wind farms were built offshore.", Available: false),
            new Seed("child-1", "Rooftop panels added capacity.", Kind: "child") { Parent = "parent" },
            new Seed("child-2", "Wind farms were built offshore.", Kind: "child", Ordinal: 1) { Parent = "parent" });

        var expanded = await harness.ResponseAsync("rooftop panels, wind farms", request => request with { Settings = request.Settings with { SimilarityThreshold = 0 }, IncludeTrace = true });
        var plain = await harness.ResponseAsync("rooftop panels, wind farms", request => request with { Settings = request.Settings with { SimilarityThreshold = 0, ExpandParents = false } });

        expanded.Chunks.Should().ContainSingle().Which.Id.Should().Be("parent", string.Join(" | ", expanded.Trace!.Steps.Select(step => $"{step.Id}:{step.Candidates}:{string.Join(";", step.Notes)}")));
        expanded.Chunks[0].HighlightedText.Should().Contain("<em>Rooftop panels added capacity.</em>", string.Join(" | ", expanded.Trace!.Steps.Select(step => $"{step.Id}:{step.Candidates}:{string.Join(";", step.Notes)}")));
        expanded.Trace!.Steps.Single(step => step.Id == RetrievalSteps.Expand).Notes.Single().Should().Contain("2 child chunks became 1 parent");
        plain.Chunks.Select(chunk => chunk.Id).Should().BeEquivalentTo("child-1", "child-2");
    }
}

[Trait("Category", "Unit")]
public sealed class RetrievalSettingsTests
{
    [Fact]
    public void The_new_settings__are_checked()
    {
        RetrievalSettings.Default.ExpandParents.Should().BeTrue();
        (RetrievalSettings.Default with { CrossLanguages = [.. Enumerable.Repeat("de", 9)] }).Problem().Should().StartWith("crossLanguages");
        (RetrievalSettings.Default with { MetadataFilter = new MetadataFilterSettings("sometimes") }).Problem().Should().Be("metadataFilter.mode: manual, auto or semi.");
        (RetrievalSettings.Default with { MetadataFilter = new MetadataFilterSettings("manual") }).Problem().Should().Contain("conditions");
        (RetrievalSettings.Default with { MetadataFilter = new MetadataFilterSettings("semi") }).Problem().Should().Contain("fields");
        (RetrievalSettings.Default with { MetadataFilter = new MetadataFilterSettings("auto", Logic: "xor") }).Problem().Should().Contain("logic");
        (RetrievalSettings.Default with { MetadataFilter = new MetadataFilterSettings("manual", [new MetadataCondition("a", "like")]) }).Problem().Should().Contain("operators");
        (RetrievalSettings.Default with { MetadataFilter = new MetadataFilterSettings("auto"), CrossLanguages = ["de"] }).Problem().Should().BeNull();
        QueryModelCalls.Parse("```json\n{\"a\":1}\n```")!.Value.GetProperty("a").GetInt32().Should().Be(1);
        QueryModelCalls.Parse("[1]").Should().BeNull();
        QueryModelCalls.Parse("{ nope }").Should().BeNull();
        QueryModelCalls.IsSkippable(new ModelResolutionException("x")).Should().BeTrue();
    }
}
