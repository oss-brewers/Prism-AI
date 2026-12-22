using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Indexing;
using PrismRag.Ingestion.Pipeline;
using PrismRag.Knowledge.Contracts;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Ingestion.Tests;

/// <summary>An enricher of a test: it records the batches it is given and how many run at once, and writes a field, or fails.</summary>
internal sealed class RecordingEnricher(string id, bool wholeDocument = false, bool fails = false) : IChunkEnricher
{
    private int _running;
    private int _most;

    public ConcurrentQueue<int> Batches { get; } = new();

    public ConcurrentQueue<JsonElement?> Settings { get; } = new();

    public int MostAtOnce => Volatile.Read(ref _most);

    public EnricherDescriptor Descriptor { get; } = new() { Id = id, DisplayName = $"Test {id}", ProducesFields = [id], WholeDocument = wholeDocument };

    public async Task EnrichAsync(EnrichmentContext context, IReadOnlyList<Chunk> batch, CancellationToken cancellationToken)
    {
        var running = Interlocked.Increment(ref _running);
        int most;
        do
        {
            most = Volatile.Read(ref _most);
        }
        while (running > most && Interlocked.CompareExchange(ref _most, running, most) != most);

        try
        {
            Batches.Enqueue(batch.Count);
            Settings.Enqueue(context.Settings);
            await Task.Delay(20, cancellationToken);
            if (fails)
            {
                throw new InvalidOperationException("The test enricher failed.");
            }

            foreach (var chunk in batch)
            {
                chunk.Fields[id] = new List<string> { $"{id} of {chunk.Text}" };
            }
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }
}

[Trait("Category", "Component")]
public sealed class TransformerStageExecutorTests
{
    private static readonly string _lines = string.Join('\n', Enumerable.Range(1, 40).Select(index => $"line {index}")) + "\n";

    private static ParsingMode Mode(EnrichmentSettings enrichment) => Modes.General() with { Enrichment = enrichment };

    private static async Task<List<Chunk>> EnrichedAsync(StageHarness stages)
    {
        var handoff = stages.Seen.Single();
        return [.. ChunkerNodeFactory.ReadChunks(await new StageResultStore(stages.Blobs).ReadAsync(BlobKey.Parse(handoff.Chunks!), handoff.ChunksHash, TestContext.Current.CancellationToken))];
    }

    [Fact]
    public async Task Only_the_enabled_enrichers_run__in_batches_of_16__at_most_4_at_once__with_their_own_settings()
    {
        var keywords = new RecordingEnricher("keywords");
        var questions = new RecordingEnricher("questions");
        await using var stages = await StageHarness.CreateAsync(configure: services => services.AddSingleton<IChunkEnricher>(keywords).AddSingleton<IChunkEnricher>(questions));
        stages.Harness.Models.Chat = new ScriptedChatClient();
        var document = await stages.DocumentAsync(_lines, mode: Mode(new EnrichmentSettings(Keywords: 3, Prompts: new Dictionary<string, string> { ["keywords"] = "Mine: {{ chunks }}" })));

        var (_, outcome) = await stages.IngestAsync(document);
        var chunks = await EnrichedAsync(stages);

        outcome.Should().Be(JobOutcome.Completed);
        keywords.Batches.Order().Should().Equal(8, 16, 16);
        keywords.MostAtOnce.Should().BeInRange(1, 4);
        keywords.Settings.Should().OnlyContain(settings => settings!.Value.GetProperty("count").GetInt32() == 3 && settings.Value.GetProperty("prompt").GetString() == "Mine: {{ chunks }}");
        questions.Batches.Should().BeEmpty("the dataset does not ask for questions");
        chunks.Should().HaveCount(40).And.OnlyContain(chunk => chunk.Fields.ContainsKey("keywords") && !chunk.Fields.ContainsKey("questions"));
        stages.Harness.Models.Uses.Should().Contain(use => use.Feature == "ingestion.enrichment.keywords" && use.ResourceId == document.Id.ToString(), "the model's cost is metered to the document");
        stages.Seen.Single().Unenriched.Should().NotBeNull().And.NotBe(stages.Seen.Single().Chunks);
    }

    [Fact]
    public async Task An_enricher_that_fails__leaves_the_other_fields__and_the_chunks_are_indexed_with_a_warning()
    {
        var keywords = new RecordingEnricher("keywords", fails: true);
        var summary = new RecordingEnricher("summary", wholeDocument: true);
        await using var stages = await StageHarness.CreateAsync(configure: services => services.AddSingleton<IChunkEnricher>(keywords).AddSingleton<IChunkEnricher>(summary));
        stages.Harness.Models.Chat = new ScriptedChatClient();
        var document = await stages.DocumentAsync("alpha\nbeta\n", mode: Mode(new EnrichmentSettings(Keywords: 2, Summary: true)));

        var (_, outcome) = await stages.IngestAsync(document);
        var chunks = await EnrichedAsync(stages);

        outcome.Should().Be(JobOutcome.Completed);
        summary.Batches.Should().Equal(2);
        chunks.Should().OnlyContain(chunk => chunk.Fields.ContainsKey("summary") && !chunk.Fields.ContainsKey("keywords"));
        stages.Seen.Single().Warnings.Should().Contain(warning => warning.Code == TransformerNodeFactory.FailedWarning && warning.Message.Contains("Test keywords", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_required_enrichment_that_fails__fails_the_run()
    {
        var keywords = new RecordingEnricher("keywords", fails: true);
        await using var stages = await StageHarness.CreateAsync(configure: services => services.AddSingleton<IChunkEnricher>(keywords));
        stages.Harness.Models.Chat = new ScriptedChatClient();
        var document = await stages.DocumentAsync("alpha\n", mode: Mode(new EnrichmentSettings(Keywords: 2, Required: true)));

        var (run, _) = await stages.IngestAsync(document);
        var failed = await stages.Harness.RunAsync(run);

        failed.Status.Should().Be(IngestionRunStatus.Failed);
        failed.Stage.Should().Be("enrich");
        stages.Seen.Should().BeEmpty("the indexer is not reached");
    }

    [Fact]
    public async Task No_enrichment__passes_the_chunks_on__and_an_enricher_that_is_not_registered__is_warned_of()
    {
        await using var plain = await StageHarness.CreateAsync();
        var untouched = await plain.DocumentAsync("alpha\n");
        await plain.IngestAsync(untouched);
        await using var missing = await StageHarness.CreateAsync();
        missing.Harness.Models.Chat = new ScriptedChatClient();
        var document = await missing.DocumentAsync("alpha\n", mode: Mode(new EnrichmentSettings(Questions: 2)));

        var (_, outcome) = await missing.IngestAsync(document);

        plain.Seen.Single().Unenriched.Should().BeNull();
        outcome.Should().Be(JobOutcome.Completed);
        missing.Seen.Single().Warnings.Should().Contain(warning => warning.Code == TransformerNodeFactory.FailedWarning && warning.Message.Contains("enrichment.builtin", StringComparison.Ordinal));
    }

    [Fact]
    public void The_batches__keep_to_the_size_and_the_characters__and_parents_and_empty_chunks_are_not_enriched()
    {
        Chunk Of(int ordinal, string text) => new() { Id = $"c{ordinal}", Kind = ChunkKind.Text, Ordinal = ordinal, Text = text };
        var parent = Of(9, "Parent.");
        parent.Fields["searchable"] = false;

        TransformerNodeFactory.Batches([.. Enumerable.Range(0, 5).Select(index => Of(index, new string('x', 400)))], 16, 1000).Select(batch => batch.Count).Should().Equal(2, 2, 1);
        TransformerNodeFactory.Batches([Of(0, new string('x', 5000)), Of(1, "y")], 16, 1000).Select(batch => batch.Count).Should().Equal(1, 1);
        TransformerNodeFactory.IsEnriched(parent).Should().BeFalse();
        TransformerNodeFactory.IsEnriched(Of(1, "  ")).Should().BeFalse();
        TransformerNodeFactory.IsEnriched(Of(2, "Text.")).Should().BeTrue();
        TransformerNodeFactory.Enabled(JsonDocument.Parse("""{"keywords":{"count":2},"model":"m@i@p","questions":3}""").RootElement).Select(entry => entry.Id).Should().Equal("keywords");
        TransformerNodeFactory.Enabled(default).Should().BeEmpty();
    }
}

[Trait("Category", "Component")]
public sealed class EnrichmentCacheTests
{
    private static readonly EnrichmentSettings _keywords = new(Keywords: 2, Model: "chat@main@scripted");

    [Fact]
    public async Task A_second_run__makes_no_model_calls__a_prompt_change_and_a_model_change__do()
    {
        await using var stages = await StageHarness.CreateAsync(configure: services => services.AddSingleton<IChunkEnricher>(new PrismRag.Plugins.Enrichment.KeywordEnricher()));
        var model = new ScriptedChatClient { EchoWhenUnscripted = false };
        for (var answer = 0; answer < 3; answer++)
        {
            model.Reply("""{"1": ["solar", "wind"]}""");
        }

        stages.Harness.Models.Chat = model;

        // Another document of the same content is chunked afresh, so only the enrichment cache can spare the call.
        await stages.IngestAsync(await stages.DocumentAsync("Solar and wind.\n", mode: Modes.General() with { Enrichment = _keywords }));
        await stages.IngestAsync(await stages.DocumentAsync("Solar and wind.\n", name: "copy.txt", mode: Modes.General() with { Enrichment = _keywords }));
        var calls = model.Requests.Count;
        await stages.IngestAsync(await stages.DocumentAsync("Solar and wind.\n", name: "prompt.txt", mode: Modes.General() with { Enrichment = _keywords with { Prompts = new Dictionary<string, string> { ["keywords"] = "Up to {{ topn }} keywords of each, in its language, as JSON: {{ chunks }}" } } }));
        var afterPrompt = model.Requests.Count;
        await stages.IngestAsync(await stages.DocumentAsync("Solar and wind.\n", name: "model.txt", mode: Modes.General() with { Enrichment = _keywords with { Model = "other@main@scripted" } }));

        calls.Should().Be(1, "the second document's chunk was in the cache");
        afterPrompt.Should().Be(2, "a prompt of the dataset's own is another key");
        model.Requests.Should().HaveCount(3, "another model is another key");
        ListOf(await LastChunkAsync(stages)).Should().Equal("solar", "wind");
    }

    private static async Task<Chunk> LastChunkAsync(StageHarness stages)
    {
        var handoff = stages.Seen.Last();
        return ChunkerNodeFactory.ReadChunks(await new StageResultStore(stages.Blobs).ReadAsync(BlobKey.Parse(handoff.Chunks!), handoff.ChunksHash, TestContext.Current.CancellationToken)).Single();
    }

    private static IReadOnlyList<string> ListOf(Chunk chunk) => PrismRag.Plugins.Enrichment.ListEnricher.Texts(chunk.Fields["keywords"]);
}

[Trait("Category", "Unit")]
public sealed class EmbeddedFieldTests
{
    private static Chunk Chunk(object? questions = null, object? summary = null)
    {
        var chunk = new Chunk { Id = "c", Kind = ChunkKind.Text, Ordinal = 0, Text = "The office opens at eight." };
        if (questions is not null)
        {
            chunk.Fields["questions"] = questions;
        }

        if (summary is not null)
        {
            chunk.Fields["summary"] = summary;
        }

        return chunk;
    }

    [Fact]
    public void Questions_only__embed_the_question_text__and_combined_fields_are_joined()
    {
        var chunk = Chunk(new List<string> { "When does it open?", "Is it open early?" }, "About opening hours.");

        ChunkEmbedder.TextOf(chunk, ["questions"]).Should().Be("When does it open?\nIs it open early?");
        ChunkEmbedder.TextOf(chunk, ["text", "summary"]).Should().Be("The office opens at eight.\nAbout opening hours.");
        ChunkEmbedder.TextOf(Chunk(JsonSerializer.SerializeToElement(new[] { "Read back?" })), ["questions"]).Should().Be("Read back?");
        ChunkEmbedder.LacksFields(chunk, ["questions"]).Should().BeFalse();
    }

    [Fact]
    public void A_missing_field__falls_back_to_the_text__and_is_said_to_lack_it()
    {
        var chunk = Chunk();

        ChunkEmbedder.TextOf(chunk, ["questions", "summary"]).Should().Be("The office opens at eight.");
        ChunkEmbedder.LacksFields(chunk, ["questions", "summary"]).Should().BeTrue();
        ChunkEmbedder.LacksFields(chunk, ["text", "questions"]).Should().BeFalse("the text is one of the fields");
        ChunkEmbedder.LacksFields(chunk, []).Should().BeFalse();
    }
}

/// <summary>
/// The done-when of WP-5.9: a dataset that turns on auto-questions and the contextual summary, and parses its documents
/// again, has enriched chunks that search finds by their questions, and the cost of the calls is recorded.
/// </summary>
[Trait("Category", "Integration")]
public sealed class EnrichmentEndToEndTests
{
    [Fact]
    public async Task Turning_on_questions_and_summary_and_parsing_again__enriches_the_chunks_and_records_the_cost()
    {
        await using var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true, extra: new Dictionary<string, string?>
        {
            ["PrismRag:Plugins:Load:Enabled:7"] = "enrichment.builtin",
        }, plugins: [typeof(PrismRag.Plugins.Enrichment.EnrichmentPlugin).Assembly]);
        using var owner = await host.OwnerAsync();
        var (created, instance) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "echo", apiKey = ScriptedModelProvider.ValidKey, settings = new Dictionary<string, string> { ["mode"] = "echo" } });
        created.Should().Be(HttpStatusCode.Created, instance.ToString());
        var document = (await host.UploadFilesAsync(owner, [("hours.txt", System.Text.Encoding.UTF8.GetBytes("The office opens at eight and closes at six."))])).Single().Value;
        (await host.SettledAsync(owner))[document].GetProperty("status").GetString().Should().Be("succeeded");
        (await host.RecordsAsync(document)).Should().OnlyContain(record => !record.Fields.ContainsKey("questions"));

        using (var read = await owner.Http.GetAsync(new Uri($"api/v1/datasets/{host.Dataset}", UriKind.Relative), TestContext.Current.CancellationToken))
        {
            using var patch = new HttpRequestMessage(HttpMethod.Patch, new Uri($"api/v1/datasets/{host.Dataset}", UriKind.Relative)) { Content = System.Net.Http.Json.JsonContent.Create(new { enrichment = new { questions = 2, summary = true, model = $"{ScriptedModelProvider.ChatModel}@echo@{ScriptedModelProvider.ProviderId}" } }) };
            patch.Headers.IfMatch.Add(read.Headers.ETag!);
            using var patched = await owner.Http.SendAsync(patch, TestContext.Current.CancellationToken);
            patched.StatusCode.Should().Be(HttpStatusCode.OK, await patched.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        var (parsed, runs) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{host.Dataset}/documents:parse", new { documentIds = new[] { document } });
        parsed.Should().Be(HttpStatusCode.Accepted, runs.ToString());
        await Eventually.BecomesTrueAsync(async () => (await host.RecordsAsync(document)).Any(record => record.Generation == 2), "the document is parsed again", TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);
        (await host.SettledAsync(owner))[document].GetProperty("status").GetString().Should().Be("succeeded");
        var records = (await host.RecordsAsync(document)).Where(record => record.Generation == 2).ToList();

        // The echoing model answers with its prompt, whose example the enricher reads as the questions it asked for.
        var (_, history) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{host.Dataset}/ingestion-runs");
        records.Should().NotBeEmpty().And.OnlyContain(record => record.Fields.ContainsKey("questions") && record.Fields.ContainsKey("summary"), $"the runs were {history}");
        var (searched, hits) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/retrieval", new { question = "Second question", datasets = new[] { host.Dataset } });
        searched.Should().Be(HttpStatusCode.OK, hits.ToString());
        hits.TryGetProperty("chunks", out var found).Should().BeTrue(hits.ToString());
        found.EnumerateArray().Should().NotBeEmpty("the questions are searched");
        var last = default(JsonElement);
        var recorded = false;
        for (var attempt = 0; attempt < 60 && !recorded; attempt++)
        {
            (_, last) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/workspaces/{host.Team}/usage?feature=ingestion.enrichment.questions");
            recorded = last.ValueKind == JsonValueKind.Object && last.TryGetProperty("lines", out var lines) && lines.GetArrayLength() > 0;
            if (!recorded)
            {
                await Task.Delay(500, TestContext.Current.CancellationToken);
            }
        }

        recorded.Should().BeTrue($"the cost of the questions is recorded: {last}");
    }
}
