using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Indexing;
using PrismRag.Ingestion.Infrastructure;
using PrismRag.Knowledge.Contracts;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Tests;

/// <summary>Counts words as tokens, for the truncation cases.</summary>
internal sealed class WordCounter : ITokenCounter, ITokenCounterProvider
{
    public string Name => "words";

    public bool IsApproximate => false;

    public int Count(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    public int Count(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages) => messages.Sum(message => Count(message.Text));

    public string Truncate(string text, int maxTokens) => string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(maxTokens));

    public IReadOnlyList<Range> Split(string text, int maxTokens) => [Range.All];

    public ITokenCounter For(ModelDescriptor model) => this;
}

[Trait("Category", "Unit")]
public sealed class ChunkEmbedderTests
{
    private static readonly DocumentIndexContext _document = new(DocumentId.New(), WorkspaceId.New(), DatasetId.New(), "annual-report.pdf", true, 2, "en", "embed@main@scripted", 16, 0);

    private static Chunk Chunk(int ordinal, string text) => new() { Id = $"c{ordinal}", Kind = ChunkKind.Text, Ordinal = ordinal, Text = text, TokenCount = 2 };

    private static IndexerSettings Settings(double weight = 0.1, params string[] fields) => new(weight, fields.Length == 0 ? ["text"] : fields);

    [Fact]
    public async Task Texts_in_the_cache__make_no_model_call__and_misses_are_asked_in_order_and_stored()
    {
        var models = new FakeModels();
        var cache = new MemoryEmbeddingCache();
        var embedder = new ChunkEmbedder(models, cache);

        var first = await embedder.BeginAsync(_document, Settings(), 2, TestContext.Current.CancellationToken);
        await first.EmbedAsync([Chunk(0, "beta")], TestContext.Current.CancellationToken);
        models.Calls.Clear();
        var second = await embedder.BeginAsync(_document, Settings(), 2, TestContext.Current.CancellationToken);
        var embedded = await second.EmbedAsync([Chunk(0, "alpha"), Chunk(1, "beta"), Chunk(2, "gamma"), Chunk(3, "delta"), Chunk(4, "alpha")], TestContext.Current.CancellationToken);
        var again = await second.EmbedAsync([Chunk(0, "alpha"), Chunk(1, "beta")], TestContext.Current.CancellationToken);

        models.Calls.Select(call => call.ToList()).Should().BeEquivalentTo([new List<string> { "alpha", "gamma" }, ["delta"]], options => options.WithStrictOrdering(), "the title and beta are cached, the rest are asked in their order, two at a time, each once");
        embedded.Vectors.Should().HaveCount(5);
        embedded.ModelCalls.Should().Be(2);
        again.ModelCalls.Should().Be(0);
        cache.Count.Should().Be(5, "the title and four texts");
        models.Uses.Should().AllSatisfy(use => use.Should().BeEquivalentTo(new ModelUse(ChunkEmbedder.Feature, _document.Dataset.ToString()) { Lane = ModelLane.Background }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.1)]
    [InlineData(1)]
    public async Task The_title_vector__is_blended_in_by_the_file_name_weight__and_the_result_has_unit_length(double weight)
    {
        var models = new FakeModels();
        var session = await new ChunkEmbedder(models, new MemoryEmbeddingCache()).BeginAsync(_document, Settings(weight), 8, TestContext.Current.CancellationToken);

        var vector = (await session.EmbedAsync([Chunk(0, "quarterly revenue grew")], TestContext.Current.CancellationToken)).Vectors.Single();
        var text = models.Generator.Embed("quarterly revenue grew");
        var title = models.Generator.Embed("annual-report");
        var expected = ChunkEmbedder.Normalize([.. text.Select((value, i) => (float)(((1 - weight) * value) + (weight * title[i])))]);

        vector.Should().Equal(expected, (left, right) => Math.Abs(left - right) < 1e-5);
        Math.Sqrt(vector.Sum(value => (double)value * value)).Should().BeApproximately(1, 1e-5);
        if (weight == 0)
        {
            vector.Should().Equal(ChunkEmbedder.Normalize([.. text]), (left, right) => Math.Abs(left - right) < 1e-5);
        }
        else if (weight == 1)
        {
            vector.Should().Equal(ChunkEmbedder.Normalize([.. title]), (left, right) => Math.Abs(left - right) < 1e-5);
        }
    }

    [Fact]
    public async Task A_model_that_is_gone__or_answers_too_few_vectors__fails_for_good__and_a_field_of_another_kind_is_not_embedded()
    {
        var gone = () => new ChunkEmbedder(new FakeModels { Unavailable = true }, new MemoryEmbeddingCache()).BeginAsync(_document, Settings(), 8, TestContext.Current.CancellationToken);
        var short_ = () => new ChunkEmbedder(new FakeModels { DropsOne = true }, new MemoryEmbeddingCache()).BeginAsync(_document, Settings(), 8, TestContext.Current.CancellationToken);
        var chunk = Chunk(0, "plain");
        chunk.Fields["summary"] = 42;
        chunk.Fields["questions"] = new[] { "Why?" }.AsEnumerable();

        await gone.Should().ThrowAsync<PrismRag.Abstractions.Errors.PermanentPortException>().WithMessage("*cannot be used: The instance main was deleted.*");
        await short_.Should().ThrowAsync<PrismRag.Abstractions.Errors.PermanentPortException>().WithMessage("*answered 0 vectors for 1 texts*");
        ChunkEmbedder.TextOf(chunk, ["summary", "questions"]).Should().Be("Why?");
    }

    [Fact]
    public async Task Text_longer_than_the_model_reads__is_cut_to_its_limit_and_counted()
    {
        var models = new FakeModels(contextWindow: 3);
        var session = await new ChunkEmbedder(models, new MemoryEmbeddingCache(), new WordCounter()).BeginAsync(_document, Settings(), 8, TestContext.Current.CancellationToken);

        var embedded = await session.EmbedAsync([Chunk(0, "one two three four five"), Chunk(1, "short text")], TestContext.Current.CancellationToken);

        embedded.Truncated.Should().Be(1);
        models.Calls.Last().Should().Equal("one two three", "short text");
    }

    [Fact]
    public void The_embedded_text__follows_the_fields_the_settings_name()
    {
        var chunk = Chunk(0, "shown text") with { IndexText = "indexed text" };
        chunk.Fields["questions"] = new List<string> { "What grew?", "By how much?" };
        chunk.Fields["summary"] = "Revenue grew.";

        ChunkEmbedder.TextOf(chunk, ["text"]).Should().Be("indexed text");
        ChunkEmbedder.TextOf(chunk, ["questions"]).Should().Be("What grew?\nBy how much?");
        ChunkEmbedder.TextOf(chunk, ["text", "summary"]).Should().Be("indexed text\nRevenue grew.");
        ChunkEmbedder.TextOf(Chunk(1, "plain"), ["summary", "keywords"]).Should().Be("plain", "a chunk without the fields is embedded by its text");
        ChunkEmbedder.TextOf(Chunk(2, "plain"), []).Should().Be("plain");
        var json = Chunk(3, "x");
        json.Fields["questions"] = System.Text.Json.JsonSerializer.SerializeToElement(new[] { "Q1", "Q2" });
        json.Fields["summary"] = System.Text.Json.JsonSerializer.SerializeToElement("S");
        ChunkEmbedder.TextOf(json, ["questions", "summary"]).Should().Be("Q1\nQ2\nS", "fields read back from a stage result are JSON");
    }

    [Fact]
    public async Task A_model_that_cannot_be_used__or_answers_the_wrong_width__fails_for_good()
    {
        var unparsable = () => new ChunkEmbedder(new FakeModels(), new MemoryEmbeddingCache()).BeginAsync(_document with { EmbeddingModel = "not a model" }, Settings(), 8, TestContext.Current.CancellationToken);
        var narrow = () => new ChunkEmbedder(new FakeModels(dimensions: 8), new MemoryEmbeddingCache()).BeginAsync(_document, Settings(), 8, TestContext.Current.CancellationToken);

        await unparsable.Should().ThrowAsync<PrismRag.Abstractions.Errors.PermanentPortException>().WithMessage("*not a model reference*");
        await narrow.Should().ThrowAsync<PrismRag.Abstractions.Errors.PermanentPortException>().WithMessage("*8 dimensions where the dataset's has 16*");
        ChunkEmbedder.TitleOf(".hidden").Should().Be(".hidden");
        ChunkEmbedder.Normalize([0f, 0f]).Should().Equal(0f, 0f);
    }
}

[Trait("Category", "Unit")]
public sealed class IndexRecordMapperTests
{
    // As the pipeline writes and reads the chunker's stage result.
    private static readonly System.Text.Json.JsonSerializerOptions _web = new(System.Text.Json.JsonSerializerDefaults.Web);

    [Fact]
    public void Every_field__is_mapped__with_the_documents_availability_and_its_datasets_priority()
    {
        var document = new DocumentIndexContext(DocumentId.New(), WorkspaceId.New(), DatasetId.New(), "guide.docx", false, 7, "de", "m@i@p", 4, 1);
        var chunk = new Chunk
        {
            Id = "chunk-1",
            Kind = ChunkKind.Table,
            Ordinal = 3,
            Text = "| a | b |",
            ParentId = "chunk-0",
            HeadingPath = ["Intro", "Costs"],
            Pages = [2, 3],
            Positions = [new Position(1, new BoundingBox(1, 2, 3, 4))],
            ImageId = "img-1",
            TokenCount = 5,
        };
        chunk.Fields[PrismRag.Abstractions.Search.IndexFields.Keywords] = new[] { "cost" };
        var now = new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);

        var record = IndexRecordMapper.Map(chunk, [1f, 0f, 0f, 0f], document, 2, now);

        record.Id.Should().Be(IndexRecordMapper.RecordId("chunk-1", 2)).And.NotBe(IndexRecordMapper.RecordId("chunk-1", 1), "the records of two generations never share an id");
        (record.Workspace, record.Dataset, record.Document, record.Generation).Should().Be((document.Workspace, document.Dataset, (DocumentId?)document.Document, 2));
        record.Vector.ToArray().Should().Equal(1f, 0f, 0f, 0f);
        record.Fields.Should().Contain(new Dictionary<string, object?>
        {
            ["kind"] = "table",
            ["ordinal"] = 3,
            ["text"] = "| a | b |",
            ["title"] = "guide",
            ["priority"] = 7.0,
            ["available"] = false,
            ["token_count"] = 5,
            ["lang"] = "de",
            ["is_manual"] = false,
            ["updated_at"] = now,
            ["image_ref"] = "img-1",
            ["parent_id"] = IndexRecordMapper.RecordId("chunk-0", 2),
        });
        ((int[])record.Fields["pages"]!).Should().Equal(2, 3);
        ((string[])record.Fields["heading_path"]!).Should().Equal("Intro", "Costs");
        ((System.Text.Json.JsonElement)record.Fields["positions"]!).GetArrayLength().Should().Be(1);
        record.Fields["keywords"].Should().BeEquivalentTo(new[] { "cost" });

        foreach (var (kind, name) in new[] { (ChunkKind.Text, "text"), (ChunkKind.Figure, "figure"), (ChunkKind.Child, "child"), (ChunkKind.QuestionAnswer, "qa"), (ChunkKind.Record, "record"), (ChunkKind.Slide, "slide"), (ChunkKind.Whole, "whole") })
        {
            IndexRecordMapper.Map(chunk with { Kind = kind, ParentId = null, Positions = [], ImageId = null }, [0f, 0f, 0f, 1f], document, 1, now).Fields["kind"].Should().Be(name);
        }
    }

    [Fact]
    public void A_records_metadata__is_a_field_of_its_record__and_a_chunks_priority__is_a_share_of_the_datasets()
    {
        var document = new DocumentIndexContext(DocumentId.New(), WorkspaceId.New(), DatasetId.New(), "prices.csv", true, 4, "en", "m@i@p", 4, 1);
        var chunk = System.Text.Json.JsonSerializer.Deserialize<Chunk>("""{"id":"r1","kind":5,"ordinal":0,"text":"Name: Lamp","fields":{"metadata":{"Price":24.5},"priority":0.25}}""", _web)!;

        var record = IndexRecordMapper.Map(chunk, [1f, 0f, 0f, 0f], document, 1, DateTimeOffset.UnixEpoch);
        chunk.Fields["priority"] = 0.5;
        var given = IndexRecordMapper.Map(chunk, [1f, 0f, 0f, 0f], document, 1, DateTimeOffset.UnixEpoch);
        chunk.Fields["priority"] = 7.0;
        var ignored = IndexRecordMapper.Map(chunk, [1f, 0f, 0f, 0f], document, 1, DateTimeOffset.UnixEpoch);

        ((System.Text.Json.JsonElement)record.Fields["metadata"]!).GetProperty("Price").GetDouble().Should().Be(24.5);
        record.Fields["priority"].Should().Be(4.0, "the record keeps its dataset's priority");
        record.Fields["priority_share"].Should().Be(0.25);
        given.Fields["priority_share"].Should().Be(0.5);
        ignored.Fields.Should().NotContainKey("priority_share", "a share outside 0 to 1 is not one");
    }

    [Fact]
    public void The_rows__are_the_record_fields_of_the_record_chunks__by_their_row_index()
    {
        var read = System.Text.Json.JsonSerializer.Deserialize<Chunk>("""{"id":"r1","kind":5,"ordinal":3,"text":"Name: Lamp","fields":{"record":{"Name":"Lamp","Price":24.5},"rowIndex":7}}""", _web)!;
        var made = new Chunk { Id = "r2", Kind = ChunkKind.Record, Ordinal = 4, Text = "Name: Desk" };
        made.Fields["record"] = new Dictionary<string, object?> { ["Name"] = "Desk", ["Price"] = null };
        var text = new Chunk { Id = "t", Kind = ChunkKind.Text, Ordinal = 5, Text = "Not a row." };
        var bare = new Chunk { Id = "r3", Kind = ChunkKind.Record, Ordinal = 6, Text = "No record." };

        var rows = IndexRecordMapper.Rows([read, made, text, bare]);

        rows.Select(row => row.RowIndex).Should().Equal(7, 4);
        rows[0].Fields["Price"].GetDouble().Should().Be(24.5);
        rows[1].Fields["Name"].GetString().Should().Be("Desk");
        rows[1].Fields["Price"].ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
    }

    [Theory]
    [InlineData("""{"searchable":false}""", false)]
    [InlineData("""{"searchable":true}""", true)]
    [InlineData("""{}""", true)]
    public void A_parent_of_child_chunks__is_not_available_to_search__as_read_back_from_its_stage_result(string fields, bool available)
    {
        var document = new DocumentIndexContext(DocumentId.New(), WorkspaceId.New(), DatasetId.New(), "guide.docx", true, 1, "en", "m@i@p", 4, 1);
        var chunk = System.Text.Json.JsonSerializer.Deserialize<Chunk>($$"""{"id":"chunk-1","kind":0,"ordinal":0,"text":"Parent.","fields":{{fields}}}""", _web)!;

        IndexRecordMapper.Map(chunk, [1f, 0f, 0f, 0f], document, 1, DateTimeOffset.UnixEpoch).Fields["available"].Should().Be(available);
        chunk.Fields["searchable"] = false;
        IndexRecordMapper.Map(chunk, [1f, 0f, 0f, 0f], document, 1, DateTimeOffset.UnixEpoch).Fields["available"].Should().Be(false);
    }
}

[Trait("Category", "Component")]
public sealed class EmbeddingCacheTests
{
    [Fact]
    public async Task A_batch_read__answers_the_hits__a_put_is_idempotent__and_eviction_removes_vectors_by_age()
    {
        await using var harness = await IngestionHarness.CreateAsync();
        var vectors = new Dictionary<string, float[]> { ["h1"] = [1f, 2f], ["h2"] = [3f, 4f] };

        var (found, again) = await harness.InAsync(async services =>
        {
            var cache = services.GetRequiredService<IEmbeddingCache>();
            await cache.PutAsync("model#2", vectors, null, TestContext.Current.CancellationToken);
            await cache.PutAsync("model#2", new Dictionary<string, float[]> { ["h1"] = [9f, 9f], ["h3"] = [5f, 6f] }, null, TestContext.Current.CancellationToken);
            return (await cache.GetAsync("model#2", ["h1", "h2", "h4"], TestContext.Current.CancellationToken), await cache.GetAsync("other#2", ["h1"], TestContext.Current.CancellationToken));
        });

        found.Keys.Should().BeEquivalentTo("h1", "h2");
        found["h1"].Should().Equal([1f, 2f], "a vector stored once is kept");
        again.Should().BeEmpty("another model has its own vectors");

        await harness.InAsync(async services =>
        {
            var context = services.GetRequiredService<IngestionDbContext>();
            await context.Set<EmbeddingCacheEntry>().Where(entry => entry.TextHash == "h2").ExecuteUpdateAsync(set => set.SetProperty(entry => entry.CreatedAt, TimeProvider.System.GetUtcNow().AddDays(-91)), TestContext.Current.CancellationToken);
            return 0;
        });
        var evicted = await harness.Provider.GetRequiredService<EmbeddingCacheEvictionJob>().EvictAsync(TestContext.Current.CancellationToken);
        var left = await harness.InAsync(services => services.GetRequiredService<IEmbeddingCache>().GetAsync("model#2", ["h1", "h2", "h3"], TestContext.Current.CancellationToken));

        evicted.Should().Be(1);
        left.Keys.Should().BeEquivalentTo("h1", "h3");
    }

    [Fact]
    public async Task Two_writers_of_the_same_vectors__store_each_once()
    {
        await using var harness = await IngestionHarness.CreateAsync();
        var vectors = Enumerable.Range(0, 20).ToDictionary(index => $"h{index}", index => new[] { (float)index });

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => harness.InAsync(async services =>
        {
            await services.GetRequiredService<IEmbeddingCache>().PutAsync("model#1", vectors, null, TestContext.Current.CancellationToken);
            return 0;
        })));
        var count = await harness.InAsync(services => services.GetRequiredService<IngestionDbContext>().Set<EmbeddingCacheEntry>().CountAsync(TestContext.Current.CancellationToken));

        count.Should().Be(20);
    }
}

[Trait("Category", "Component")]
public sealed class IndexerStageTests
{
    [Fact]
    public async Task A_document__is_indexed_as_its_generation__activated_with_its_counts__and_a_reingest_retires_the_old_records()
    {
        await using var stages = await StageHarness.CreateAsync(realIndexer: true);
        var document = await stages.DocumentAsync("first line\nsecond line\nthird line\n");

        var (first, outcome) = await stages.IngestAsync(document);
        var records = await stages.RecordsAsync(document.Id);

        outcome.Should().Be(JobOutcome.Completed);
        (await stages.Harness.RunAsync(first)).Status.Should().Be(IngestionRunStatus.Succeeded);
        records.Should().HaveCount(3).And.OnlyContain(record => record.Generation == 1);
        records.Select(record => record.Fields["text"]).Should().BeEquivalentTo(["first line", "second line", "third line"]);
        stages.Harness.Documents.Activations.Should().ContainSingle().Which.Should().Be((document.Id, 1, new DocumentStats(1, 3, 31)));
        stages.Harness.Documents.Completed.Should().ContainSingle();
        stages.Harness.Models.Calls.Should().NotBeEmpty();

        var (second, _) = await stages.IngestAsync(document);
        var after = await stages.RecordsAsync(document.Id);

        (await stages.Harness.RunAsync(second)).TargetGeneration.Should().Be(2);
        after.Should().HaveCount(3).And.OnlyContain(record => record.Generation == 2, "the records of generation 1 are removed once 2 is active");
        stages.Harness.Documents.Active[document.Id].Should().Be(2);
    }

    [Fact]
    public async Task A_parent_and_its_children__are_indexed__the_children_searched_and_the_parent_kept_for_display()
    {
        await using var stages = await StageHarness.CreateAsync(realIndexer: true, configure: services => services.Insert(0, ServiceDescriptor.Singleton<IChunker>(new ParentChildChunker())));
        var document = await stages.DocumentAsync("alpha\nbeta\n");

        var (_, outcome) = await stages.IngestAsync(document);
        var records = (await stages.RecordsAsync(document.Id)).ToDictionary(record => (string)record.Fields["text"]!);

        outcome.Should().Be(JobOutcome.Completed);
        records.Keys.Should().BeEquivalentTo(["alpha\nbeta", "alpha", "beta"]);
        records["alpha\nbeta"].Fields["available"].Should().Be(false, "a parent is read by id when a child is found, never searched itself");
        records["alpha\nbeta"].Fields["kind"].Should().Be("text");
        foreach (var child in new[] { records["alpha"], records["beta"] })
        {
            child.Fields["available"].Should().Be(true);
            child.Fields["kind"].Should().Be("child");
            child.Fields["parent_id"].Should().Be(records["alpha\nbeta"].Id);
        }
    }

    [Fact]
    public async Task The_rows_of_a_table_document__go_to_its_datasets_relational_projection()
    {
        await using var stages = await StageHarness.CreateAsync(realIndexer: true, configure: services => services.Insert(0, ServiceDescriptor.Singleton<IChunker>(new RowChunker())));
        var document = await stages.DocumentAsync("Lamp\nDesk\n");

        var (_, outcome) = await stages.IngestAsync(document);

        outcome.Should().Be(JobOutcome.Completed);
        var rows = stages.Harness.Documents.Rows[(document.Id, 1)];
        rows.Select(row => (row.RowIndex, row.Fields["Name"].GetString())).Should().Equal((0, "Lamp"), (1, "Desk"));
    }

    // A chunker in place of the token chunker that makes a record of each paragraph, as the Table template does.
    private sealed class RowChunker : IChunker
    {
        public ChunkerDescriptor Descriptor { get; } = new() { Id = "token", DisplayName = "Rows" };

        public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken) =>
            document.Blocks.OfType<ParagraphBlock>().Select((block, index) =>
            {
                var chunk = new Chunk { Id = $"row-{index}", Kind = ChunkKind.Record, Ordinal = index, Text = $"Name: {block.Text}", TokenCount = 2 };
                chunk.Fields["record"] = new Dictionary<string, object?> { ["Name"] = block.Text };
                chunk.Fields["rowIndex"] = index;
                return chunk;
            }).ToAsyncEnumerable();
    }

    // A chunker in place of the token chunker that makes one parent of the paragraphs and a child of each, as the child splitter does.
    private sealed class ParentChildChunker : IChunker
    {
        public ChunkerDescriptor Descriptor { get; } = new() { Id = "token", DisplayName = "Parent and children" };

        public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken)
        {
            var texts = document.Blocks.OfType<ParagraphBlock>().Select(block => block.Text).ToList();
            var parent = new Chunk { Id = "parent", Kind = ChunkKind.Text, Ordinal = 0, Text = string.Join('\n', texts), TokenCount = 2 };
            parent.Fields["searchable"] = false;
            return new[] { parent }.Concat(texts.Select((text, index) => new Chunk { Id = $"child-{index}", Kind = ChunkKind.Child, Ordinal = index + 1, Text = text, ParentId = "parent", TokenCount = 1 })).ToAsyncEnumerable();
        }
    }

    [Fact]
    public async Task Unchanged_content_and_settings__ingested_again__make_no_embedding_calls()
    {
        await using var stages = await StageHarness.CreateAsync(realIndexer: true);
        var document = await stages.DocumentAsync("alpha\nbeta\n");

        await stages.IngestAsync(document);
        stages.Harness.Models.Calls.Clear();
        await stages.IngestAsync(document);

        stages.Harness.Models.Calls.Should().BeEmpty("every text and the title are in the embedding cache");
        stages.Parser.Parses.Should().Be(1);
    }

    [Fact]
    public async Task An_index_that_fails_before_its_activation__removes_its_partial_generation_and_leaves_the_active_one()
    {
        await using var stages = await StageHarness.CreateAsync(realIndexer: true);
        var document = await stages.DocumentAsync("kept line\n");
        await stages.IngestAsync(document);

        // The dataset's vectors are wider than the model's from now on: the embedding fails for good.
        stages.Harness.Documents.EmbeddingDimensions = 32;
        var (failed, _) = await stages.IngestAsync(document);
        var run = await stages.Harness.RunAsync(failed);

        run.Status.Should().Be(IngestionRunStatus.Failed);
        run.Stage.Should().Be("index");
        stages.Harness.Documents.Abandoned.Should().ContainSingle().Which.Should().Be((document.Id, 2));
        stages.Harness.Documents.Active[document.Id].Should().Be(1, "the active generation is left as it was");
        stages.Harness.Documents.EmbeddingDimensions = 16;
        (await stages.RecordsAsync(document.Id)).Should().ContainSingle().Which.Generation.Should().Be(1);
    }
}

/// <summary>
/// A run stopped in a stage and tried again (exit criterion 2 of Phase 3): it completes, the stages that finished before
/// are found again by their stage results rather than run again, and the index holds each chunk once.
/// </summary>
[Trait("Category", "Component")]
public sealed class IngestionResumeAfterStageTests
{
    [Fact]
    public async Task A_run_stopped_in_the_chunker__is_tried_again_without_parsing_again()
    {
        await using var stages = await StageHarness.CreateAsync(realIndexer: true);
        var document = await stages.DocumentAsync("one\ntwo\n");
        stages.Chunker.FailNext();

        var (run, first) = await stages.IngestAsync(document);
        var second = await stages.Harness.HandleAsync(run, attempt: 2);

        first.Should().BeOfType<RetryJobOutcome>();
        second.Should().Be(JobOutcome.Completed);
        (await stages.Harness.RunAsync(run)).Status.Should().Be(IngestionRunStatus.Succeeded);
        stages.Parser.Parses.Should().Be(1, "the parsed document of the first attempt is used");
        (await stages.RecordsAsync(document.Id)).Should().HaveCount(2);
    }

    [Fact]
    public async Task A_run_stopped_in_the_indexer__is_tried_again_without_parsing_or_chunking_again__and_holds_each_chunk_once()
    {
        await using var stages = await StageHarness.CreateAsync(realIndexer: true);
        var document = await stages.DocumentAsync("one\ntwo\nthree\n");
        stages.Harness.Models.FailuresLeft.Value = 1;

        var (run, first) = await stages.IngestAsync(document);
        var second = await stages.Harness.HandleAsync(run, attempt: 2);
        var records = await stages.RecordsAsync(document.Id);

        first.Should().BeOfType<RetryJobOutcome>();
        second.Should().Be(JobOutcome.Completed);
        stages.Harness.Documents.Abandoned.Should().ContainSingle("the partial generation of the stopped attempt is given up");
        stages.Parser.Parses.Should().Be(1);
        stages.Chunker.Runs.Should().Be(1, "the chunks of the first attempt are used");
        records.Should().HaveCount(3);
        records.Select(record => record.Id).Should().OnlyHaveUniqueItems();
        stages.Harness.Documents.Active[document.Id].Should().Be(1);
    }
}

[Trait("Category", "Unit")]
public sealed class GenerationSwitcherTests
{
    [Fact]
    public async Task Retiring__waits_its_guard__removes_the_other_generations_records__and_the_stage_results_only_they_used()
    {
        var documents = new FakeDocuments();
        var stored = documents.Add(DatasetId.New(), "general");
        var context = await documents.IndexContextAsync(stored.Id, TestContext.Current.CancellationToken) ?? throw new InvalidOperationException();
        var blobs = new PrismRag.Testing.Plugins.InMemoryBlobStore();
        var search = new PrismRag.Testing.Plugins.InMemorySearchIndexProvider();
        var switcher = new GenerationSwitcher(documents, search, blobs, TimeProvider.System, new IndexingOptions { GuardDelay = TimeSpan.FromMilliseconds(20) });
        var old = PrismRag.Abstractions.Storage.BlobKey.StageResult(context.Workspace, stored.Id, "chunk", "old", "chunks.jsonl");
        var kept = PrismRag.Abstractions.Storage.BlobKey.StageResult(context.Workspace, stored.Id, "parse", "same", "parsed.json");
        foreach (var key in new[] { old, kept })
        {
            await blobs.PutAsync(key, new MemoryStream([1, 2, 3]), null, TestContext.Current.CancellationToken);
        }

        documents.StageResults[(stored.Id, 1)] = [old.ToString(), kept.ToString(), "not a blob key"];
        var index = await switcher.IndexAsync(context, TestContext.Current.CancellationToken);
        await index.UpsertAsync([Record(context, 1), Record(context, 2)], TestContext.Current.CancellationToken);
        (await switcher.ActivateAsync(context, 2, new DocumentStats(1, 1, 1), [kept.ToString()], TestContext.Current.CancellationToken)).Should().BeTrue();
        var started = TimeProvider.System.GetTimestamp();

        await switcher.RetireAsync(index, context, 2, TestContext.Current.CancellationToken);

        TimeProvider.System.GetElapsedTime(started).Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(35), "the guard is waited before and after the removal");
        (await blobs.HeadAsync(old, TestContext.Current.CancellationToken)).Should().BeNull();
        (await blobs.HeadAsync(kept, TestContext.Current.CancellationToken)).Should().NotBeNull("the active generation still uses it");
        var left = new List<PrismRag.Abstractions.Search.IndexRecord>();
        await foreach (var record in index.ScanAsync(new PrismRag.Abstractions.Search.ScanRequest(new PrismRag.Abstractions.Search.IndexScope(context.Workspace, context.Dataset)) { IncludeUnavailable = true }, TestContext.Current.CancellationToken))
        {
            left.Add(record);
        }

        left.Should().ContainSingle().Which.Generation.Should().Be(2);
    }

    private static PrismRag.Abstractions.Search.IndexRecord Record(DocumentIndexContext context, int generation) =>
        IndexRecordMapper.Map(new Chunk { Id = "c", Kind = ChunkKind.Text, Ordinal = 0, Text = "t" }, new float[context.EmbeddingDimensions], context, generation, TimeProvider.System.GetUtcNow());
}

[Trait("Category", "Component")]
public sealed class IndexerEdgeTests
{
    [Fact]
    public async Task Text_cut_to_the_models_limit__is_warned_of__and_a_generation_that_cannot_be_activated__fails_the_run_and_is_given_up()
    {
        await using var stages = await StageHarness.CreateAsync(realIndexer: true, configure: services => services.AddSingleton<ITokenCounterProvider>(new WordCounter()));
        stages.Harness.Models.ContextWindow = 2;
        var document = await stages.DocumentAsync("one two three four\n");

        var (run, outcome) = await stages.IngestAsync(document);

        outcome.Should().Be(JobOutcome.Completed);
        (await stages.Harness.RunAsync(run)).Status.Should().Be(IngestionRunStatus.Succeeded);
        stages.Harness.Models.Calls.SelectMany(call => call).Should().Contain("one two");

        stages.Harness.Documents.RefusesActivation = true;
        var (refused, _) = await stages.IngestAsync(document);
        var failed = await stages.Harness.RunAsync(refused);

        failed.Status.Should().Be(IngestionRunStatus.Failed);
        failed.Error.Should().Contain("cannot be activated");
        stages.Harness.Documents.Abandoned.Should().ContainSingle();
    }

    [Fact]
    public async Task The_eviction_job__evicts_at_its_interval_on_the_scheduler__and_not_elsewhere()
    {
        await using var harness = await IngestionHarness.CreateAsync();
        await harness.InAsync(async services =>
        {
            await services.GetRequiredService<IEmbeddingCache>().PutAsync("m#1", new Dictionary<string, float[]> { ["old"] = [1f] }, null, TestContext.Current.CancellationToken);
            return await services.GetRequiredService<IngestionDbContext>().Set<EmbeddingCacheEntry>().ExecuteUpdateAsync(set => set.SetProperty(entry => entry.CreatedAt, TimeProvider.System.GetUtcNow().AddDays(-100)), TestContext.Current.CancellationToken);
        });
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(TimeProvider.System.GetUtcNow());
        var options = new EmbeddingCacheOptions { Interval = TimeSpan.FromMinutes(5) };
        var scheduler = new PrismRag.Infrastructure.Hosting.RoleGate(PrismRag.Infrastructure.Hosting.HostRoleOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [PrismRag.Infrastructure.Hosting.HostRoleOptions.Setting] = "scheduler" }).Build(), PrismRag.Infrastructure.Hosting.HostKind.Worker));
        using var elsewhere = new EmbeddingCacheEvictionJob(harness.Provider.GetRequiredService<IServiceScopeFactory>(), harness.Provider.GetRequiredService<PrismRag.Infrastructure.Tenancy.SystemScope>(), options, clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<EmbeddingCacheEvictionJob>.Instance);
        using var here = new EmbeddingCacheEvictionJob(harness.Provider.GetRequiredService<IServiceScopeFactory>(), harness.Provider.GetRequiredService<PrismRag.Infrastructure.Tenancy.SystemScope>(), options, clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<EmbeddingCacheEvictionJob>.Instance, scheduler);

        await elsewhere.StartAsync(TestContext.Current.CancellationToken);
        await elsewhere.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await here.StartAsync(TestContext.Current.CancellationToken);
        await PrismRag.Testing.Infrastructure.Eventually.BecomesTrueAsync(
            async () =>
            {
                clock.Advance(options.Interval);
                return await IngestionServer.CountAsync(harness.Database, "SELECT count(*) FROM embedding_cache") == 0;
            },
            "a pass evicts the old vector",
            cancellationToken: TestContext.Current.CancellationToken);
        await here.StopAsync(TestContext.Current.CancellationToken);
    }
}
