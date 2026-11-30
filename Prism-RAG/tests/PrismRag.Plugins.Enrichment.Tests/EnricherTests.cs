using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;

namespace PrismRag.Plugins.Enrichment.Tests;

/// <summary>An enrichment context in memory: its settings and model, a cache in a dictionary, and the warnings it is given.</summary>
internal sealed class TestEnrichment(string? settings, IChatClient? chat) : EnrichmentContext
{
    public ConcurrentDictionary<ContentHash, string> Cache { get; } = new();

    public ConcurrentQueue<StageWarning> Warnings { get; } = new();

    public override WorkspaceId Workspace { get; } = WorkspaceId.New();

    public override DatasetId Dataset { get; } = DatasetId.New();

    public override DocumentId Document { get; } = DocumentId.New();

    public override string DocumentName => "handbook.pdf";

    public override DateTimeOffset DocumentUpdatedAt => new(2026, 11, 29, 9, 30, 0, TimeSpan.Zero);

    public override JsonElement? Settings { get; } = settings is null ? null : JsonDocument.Parse(settings).RootElement.Clone();

    public override IChatClient? ChatModel => chat;

    public override IProgress<StageProgress> Progress { get; } = new Progress<StageProgress>();

    public override void Warn(StageWarning warning) => Warnings.Enqueue(warning);

    public override ValueTask<string?> GetCachedAsync(ContentHash key, CancellationToken cancellationToken) => ValueTask.FromResult(Cache.TryGetValue(key, out var value) ? value : null);

    public override ValueTask SetCachedAsync(ContentHash key, string value, CancellationToken cancellationToken)
    {
        Cache[key] = value;
        return ValueTask.CompletedTask;
    }
}

/// <summary>A chat model that answers each request with what a function makes of its prompt, and counts them.</summary>
internal sealed class FunctionChatClient(Func<string, string> answer) : IChatClient
{
    private int _requests;

    public int Requests => Volatile.Read(ref _requests);

    public ConcurrentQueue<string> Prompts { get; } = new();

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _requests);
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

internal static class Chunks
{
    public static Chunk Of(int ordinal, string text, params string[] path) => new() { Id = $"c{ordinal}", Kind = ChunkKind.Text, Ordinal = ordinal, Text = text, HeadingPath = path };

    public static IReadOnlyList<string> Field(Chunk chunk, string name) => ListEnricher.Texts(chunk.Fields.GetValueOrDefault(name));
}

[Trait("Category", "Unit")]
public sealed class KeywordEnricherTests
{
    [Fact]
    public async Task One_call_per_batch__gives_each_chunk_at_most_N_keywords__keyed_back_by_its_number()
    {
        var model = new ScriptedChatClient().Reply("```json\n{\"1\": [\"solar\", \"panels\", \"roof\", \"capacity\"], \"2\": [\"Wind\", \"wind\", \"turbines\"]}\n```");
        var context = new TestEnrichment("""{"count":3}""", model);
        Chunk[] batch = [Chunks.Of(0, "Rooftop solar panels added capacity."), Chunks.Of(1, "Wind turbines turned all winter.")];

        await new KeywordEnricher().EnrichAsync(context, batch, TestContext.Current.CancellationToken);

        Chunks.Field(batch[0], "keywords").Should().Equal("solar", "panels", "roof");
        Chunks.Field(batch[1], "keywords").Should().Equal("Wind", "turbines");
        model.VerifyRequestCount(1);
        var prompt = model.Requests[0].LastUserText;
        prompt.Should().Contain("language of the passage").And.Contain("up to 3").And.Contain("[1]\nRooftop solar panels").And.Contain("[2]\nWind turbines");
        model.Requests[0].Options!.ResponseFormat.Should().Be(ChatResponseFormat.Json);
        context.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task A_cached_chunk__is_not_sent_again__and_a_count_of_0__makes_no_call()
    {
        var model = new ScriptedChatClient().Reply("""{"1": ["solar"]}""").Reply("""{"1": ["wind"]}""");
        var context = new TestEnrichment("""{"count":2}""", model);
        var solar = Chunks.Of(0, "Solar.");

        await new KeywordEnricher().EnrichAsync(context, [solar], TestContext.Current.CancellationToken);
        var again = Chunks.Of(0, "Solar.");
        var wind = Chunks.Of(1, "Wind.");
        await new KeywordEnricher().EnrichAsync(context, [again, wind], TestContext.Current.CancellationToken);
        await new KeywordEnricher().EnrichAsync(new TestEnrichment("""{"count":0}""", model), [Chunks.Of(2, "Hydro.")], TestContext.Current.CancellationToken);
        await new KeywordEnricher().EnrichAsync(new TestEnrichment(null, null), [Chunks.Of(3, "Tide.")], TestContext.Current.CancellationToken);

        Chunks.Field(again, "keywords").Should().Equal("solar");
        Chunks.Field(wind, "keywords").Should().Equal("wind");
        model.VerifyRequestCount(2);
        model.Requests[1].LastUserText.Should().NotContain("Solar.").And.Contain("[1]\nWind.");
    }

    [Fact]
    public async Task Malformed_output__is_sent_back_once_for_repair__and_warned_of_when_it_stays_malformed()
    {
        var repaired = new ScriptedChatClient().Reply("Here you are: solar, panels").Reply("""{"1": ["solar"]}""");
        var broken = new ScriptedChatClient().Reply("no").Reply("still no");
        var good = new TestEnrichment("""{"count":5}""", repaired);
        var bad = new TestEnrichment("""{"count":5}""", broken);
        var first = Chunks.Of(0, "Solar.");
        var second = Chunks.Of(0, "Solar.");

        await new KeywordEnricher().EnrichAsync(good, [first], TestContext.Current.CancellationToken);
        await new KeywordEnricher().EnrichAsync(bad, [second], TestContext.Current.CancellationToken);

        Chunks.Field(first, "keywords").Should().Equal("solar");
        repaired.Requests[1].Messages.Should().HaveCount(3).And.Contain(message => message.Text.Contains("not a valid JSON object", StringComparison.Ordinal));
        second.Fields.Should().NotContainKey("keywords");
        bad.Warnings.Should().ContainSingle().Which.Code.Should().Be(StructuredCall.MalformedWarning);
        good.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task A_chunk_the_answer_leaves_out__is_warned_of__and_an_empty_chunk_is_not_sent()
    {
        var model = new ScriptedChatClient().Reply("""{"1": ["solar"], "2": "not a list"}""");
        var context = new TestEnrichment("""{"count":2}""", model);
        Chunk[] batch = [Chunks.Of(0, "Solar."), Chunks.Of(1, "   "), Chunks.Of(2, "Wind.")];

        await new KeywordEnricher().EnrichAsync(context, batch, TestContext.Current.CancellationToken);

        Chunks.Field(batch[0], "keywords").Should().Equal("solar");
        batch[2].Fields.Should().NotContainKey("keywords");
        model.Requests[0].LastUserText.Should().Contain("[2]\nWind.");
        context.Warnings.Should().ContainSingle().Which.Code.Should().Be(ListEnricher.MissingWarning);
    }
}

[Trait("Category", "Unit")]
public sealed class QuestionEnricherTests
{
    [Fact]
    public async Task Questions__join_those_the_chunk_has__at_most_N__with_a_prompt_of_the_datasets_own()
    {
        var model = new ScriptedChatClient().Reply("""{"1": ["When does it open?", "Where is it?", "Who runs it?"]}""");
        var context = new TestEnrichment("""{"count":2,"prompt":"Ask {{ topn }} questions in the chunk's language.\n{{ chunks }}"}""", model);
        var chunk = Chunks.Of(0, "The office opens at eight.");
        chunk.Fields["questions"] = JsonSerializer.SerializeToElement(new[] { "What time is it open?" });

        await new QuestionEnricher().EnrichAsync(context, [chunk], TestContext.Current.CancellationToken);

        Chunks.Field(chunk, "questions").Should().Equal("What time is it open?", "When does it open?", "Where is it?");
        model.Requests[0].LastUserText.Should().StartWith("Ask 2 questions in the chunk's language.\n[1]\nThe office opens at eight.");
        new QuestionEnricher().Descriptor.ProducesFields.Should().Equal("questions");
        ListEnricher.Texts(42).Should().BeEmpty();
        ListEnricher.Texts("one").Should().Equal("one");
        ListEnricher.Texts(JsonSerializer.SerializeToElement("two")).Should().Equal("two");
    }
}

[Trait("Category", "Unit")]
public sealed class SummaryEnricherTests
{
    private static FunctionChatClient Model() => new(prompt => prompt.StartsWith("Summarise", StringComparison.Ordinal)
        ? "A report on the energy of the region."
        : "About " + prompt[(prompt.LastIndexOf('\n') + 1)..]);

    [Fact]
    public async Task The_document_summary__is_made_once__and_each_chunk_call_carries_it()
    {
        var model = Model();
        var context = new TestEnrichment("""{"concurrency":2}""", model);
        Chunk[] chunks = [Chunks.Of(0, "Solar grew.", "Report", "Sources"), Chunks.Of(1, "Wind grew.", "Report", "Sources"), Chunks.Of(2, "  "), Chunks.Of(3, "Storage fell.", "Report", "Storage")];

        await new SummaryEnricher().EnrichAsync(context, chunks, TestContext.Current.CancellationToken);

        model.Requests.Should().Be(4, "one for the document and one for each chunk with text");
        model.Prompts.Count(prompt => prompt.StartsWith("Summarise", StringComparison.Ordinal)).Should().Be(1);
        model.Prompts.Single(prompt => prompt.StartsWith("Summarise", StringComparison.Ordinal)).Should().Contain("Report > Sources\nReport > Storage").And.Contain("Solar grew.");
        model.Prompts.Where(prompt => !prompt.StartsWith("Summarise", StringComparison.Ordinal)).Should().OnlyContain(prompt => prompt.Contains("A report on the energy of the region.", StringComparison.Ordinal));
        chunks[0].Fields["summary"].Should().Be("About Solar grew.");
        chunks[2].Fields.Should().NotContainKey("summary");
    }

    [Fact]
    public async Task A_second_run__makes_no_call__and_no_document_summary__leaves_the_chunks_with_a_warning()
    {
        var model = Model();
        var context = new TestEnrichment(null, model);

        await new SummaryEnricher().EnrichAsync(context, [Chunks.Of(0, "Solar grew.")], TestContext.Current.CancellationToken);
        await new SummaryEnricher().EnrichAsync(context, [Chunks.Of(0, "Solar grew.")], TestContext.Current.CancellationToken);
        var silent = new TestEnrichment(null, new FunctionChatClient(_ => "  "));
        var chunk = Chunks.Of(0, "Wind.");
        await new SummaryEnricher().EnrichAsync(silent, [chunk], TestContext.Current.CancellationToken);
        await new SummaryEnricher().EnrichAsync(silent, [Chunks.Of(1, " ")], TestContext.Current.CancellationToken);

        model.Requests.Should().Be(2);
        chunk.Fields.Should().NotContainKey("summary");
        silent.Warnings.Should().ContainSingle().Which.Code.Should().Be(SummaryEnricher.NoSummaryWarning);
    }

    [Fact]
    public void The_opening__takes_the_first_chunks_up_to_its_length__and_children_are_left_out()
    {
        var long_ = new string('a', SummaryEnricher.OpeningCharacters + 10);
        Chunk[] chunks = [Chunks.Of(0, "First."), new Chunk { Id = "k", Kind = ChunkKind.Child, Ordinal = 1, Text = "Child." }, Chunks.Of(2, long_)];

        SummaryEnricher.Opening(chunks).Should().Be("First.");
        SummaryEnricher.Opening([Chunks.Of(0, long_)]).Should().HaveLength(SummaryEnricher.OpeningCharacters);
        SummaryEnricher.Outline([Chunks.Of(0, "x")]).Should().BeEmpty();
    }
}

[Trait("Category", "Unit")]
public sealed class MetadataEnricherTests
{
    private const string Fields = """
        {"fields":[
          {"name":"department","description":"The department that wrote it","type":"text","values":["Finance","Legal"]},
          {"name":"pages","type":"number"},
          {"name":"published","type":"date"},
          {"name":"draft","type":"boolean"},
          {"name":"topics","type":"list","values":["energy","water"]}
        ],"builtIn":["file_name","update_time"]}
        """;

    [Fact]
    public void The_schema__is_built_from_the_fields__with_their_types_descriptions_and_values()
    {
        var schema = MetadataEnricher.Schema(MetadataEnricher.Fields(JsonDocument.Parse(Fields).RootElement)).ToJsonString();

        schema.Should().Be("""{"type":"object","properties":{"department":{"type":"string","enum":["Finance","Legal"],"description":"The department that wrote it"},"pages":{"type":"number"},"published":{"type":"string","format":"date"},"draft":{"type":"boolean"},"topics":{"type":"array","items":{"type":"string","enum":["energy","water"]}}},"additionalProperties":false}""");
        MetadataEnricher.Fields(JsonDocument.Parse("""{"fields":[{"name":"x","type":"colour"},{"type":"text"},7]}""").RootElement).Should().BeEmpty();
        MetadataEnricher.Fields(null).Should().BeEmpty();
    }

    [Fact]
    public async Task One_call_per_document__fills_every_chunk__with_values_coerced_and_built_in_fields_without_a_model()
    {
        var model = new ScriptedChatClient().Reply("""{"department":"finance","pages":"12","published":"1 March 2026","draft":"no","topics":["Energy","sport"],"extra":1}""");
        var context = new TestEnrichment(Fields, model);
        Chunk[] chunks = [Chunks.Of(0, "Budget report."), Chunks.Of(1, "Energy costs.")];
        chunks[1].Fields["metadata"] = JsonSerializer.SerializeToElement(new { price = 5 });

        await new MetadataEnricher().EnrichAsync(context, chunks, TestContext.Current.CancellationToken);

        var metadata = (IReadOnlyDictionary<string, object?>)chunks[0].Fields["metadata"]!;
        metadata.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["file_name"] = "handbook.pdf",
            ["update_time"] = "2026-11-29T09:30:00Z",
            ["department"] = "Finance",
            ["pages"] = 12.0,
            ["published"] = "2026-03-01",
            ["draft"] = false,
            ["topics"] = new List<string> { "energy" },
        });
        ((IReadOnlyDictionary<string, object?>)chunks[1].Fields["metadata"]!).Should().ContainKey("price").And.ContainKey("department");
        model.VerifyRequestCount(1);
        model.Requests[0].LastUserText.Should().Contain("\"enum\":[\"Finance\",\"Legal\"]").And.Contain("[2]\nEnergy costs.");
        context.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task A_value_outside_the_allowed_ones__is_left_out_with_a_warning__and_built_in_fields_need_no_model()
    {
        var model = new ScriptedChatClient().Reply("""{"department":"Sales","pages":"many","published":"soon","draft":3,"topics":["sport"]}""");
        var context = new TestEnrichment(Fields, model);
        var chunk = Chunks.Of(0, "Report.");
        var plain = Chunks.Of(0, "Report.");

        await new MetadataEnricher().EnrichAsync(context, [chunk], TestContext.Current.CancellationToken);
        await new MetadataEnricher().EnrichAsync(new TestEnrichment("""{"builtIn":["file_name"]}""", null), [plain], TestContext.Current.CancellationToken);

        ((IReadOnlyDictionary<string, object?>)chunk.Fields["metadata"]!).Keys.Should().BeEquivalentTo("file_name", "update_time");
        context.Warnings.Should().HaveCount(5).And.OnlyContain(warning => warning.Code == MetadataEnricher.RejectedWarning);
        ((IReadOnlyDictionary<string, object?>)plain.Fields["metadata"]!).Should().ContainSingle().Which.Value.Should().Be("handbook.pdf");
    }

    [Theory]
    [InlineData("number", "3.5", 3.5)]
    [InlineData("boolean", "true", true)]
    [InlineData("boolean", "\"YES\"", true)]
    [InlineData("text", "42", "42")]
    [InlineData("date", "\"2026-02-03T10:00:00Z\"", "2026-02-03")]
    public void A_value__is_read_as_its_fields_type(string type, string json, object expected)
    {
        MetadataEnricher.Coerce(JsonDocument.Parse(json).RootElement, new MetadataField("f", string.Empty, type, [])).Should().Be(expected);
    }

    [Fact]
    public void A_list__takes_a_single_text_too__and_the_samples_spread_through_the_document()
    {
        MetadataEnricher.Coerce(JsonDocument.Parse("\"energy\"").RootElement, new MetadataField("f", string.Empty, "list", [])).Should().BeEquivalentTo(new List<string> { "energy" });
        MetadataEnricher.Coerce(JsonDocument.Parse("[]").RootElement, new MetadataField("f", string.Empty, "list", [])).Should().BeNull();
        MetadataEnricher.Coerce(JsonDocument.Parse("true").RootElement, new MetadataField("f", string.Empty, "text", [])).Should().BeNull();
        MetadataEnricher.Coerce(JsonDocument.Parse("\" \"").RootElement, new MetadataField("f", string.Empty, "text", [])).Should().BeNull();
        var chunks = Enumerable.Range(0, 10).Select(index => Chunks.Of(index, $"Part {index}.")).ToList();
        MetadataEnricher.Sample(chunks, 3).Select(chunk => chunk.Ordinal).Should().Equal(0, 5, 9);
        MetadataEnricher.Sample(chunks, 1).Select(chunk => chunk.Ordinal).Should().Equal(0);
        MetadataEnricher.Sample(chunks[..2], 8).Should().HaveCount(2);
    }

    [Fact]
    public async Task A_document_without_text_or_fields__gets_nothing__and_a_cached_answer_is_reused()
    {
        var model = new ScriptedChatClient().Reply("""{"pages":3}""");
        var context = new TestEnrichment("""{"fields":[{"name":"pages","type":"number"}]}""", model);
        var empty = Chunks.Of(0, " ");

        await new MetadataEnricher().EnrichAsync(context, [empty], TestContext.Current.CancellationToken);
        await new MetadataEnricher().EnrichAsync(context, [Chunks.Of(0, "Text.")], TestContext.Current.CancellationToken);
        var again = Chunks.Of(0, "Text.");
        await new MetadataEnricher().EnrichAsync(context, [again], TestContext.Current.CancellationToken);

        empty.Fields.Should().NotContainKey("metadata");
        ((IReadOnlyDictionary<string, object?>)again.Fields["metadata"]!)["pages"].Should().Be(3.0);
        model.VerifyRequestCount(1);
    }
}

[Trait("Category", "Unit")]
public sealed class EnrichmentPluginTests
{
    [Fact]
    public void The_plugin__registers_the_four_enrichers__and_a_prompt_setting_replaces_the_default_within_its_length()
    {
        new EnrichmentPlugin().Manifest.Id.Should().Be(EnrichmentPlugin.PluginId);
        new SummaryEnricher().Descriptor.WholeDocument.Should().BeTrue();
        new KeywordEnricher().Descriptor.WholeDocument.Should().BeFalse();
        EnrichmentPrompts.Of(JsonDocument.Parse($$"""{"prompt":"{{new string('x', EnrichmentPrompts.MaximumLength + 1)}}"}""").RootElement, "prompt", "default").Should().Be("default");
        EnrichmentPrompts.Of(null, "prompt", "default").Should().Be("default");
        EnrichmentPrompts.Render("{{topn}} and {{ topn }}", new Dictionary<string, string> { ["topn"] = "5" }).Should().Be("5 and 5");
        StructuredCall.Parse("[1, 2]").Should().BeNull();
        StructuredCall.Parse("{ not json }").Should().BeNull();
        StructuredCall.Parse(null).Should().BeNull();
    }
}
