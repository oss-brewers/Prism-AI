using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.AI.Canvas;
using PrismRag.Conformance;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Pipeline;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

namespace PrismRag.Ingestion.Tests;

/// <summary>
/// A parser of <c>txt</c> files that counts its parses: one paragraph per line, two progress reports, and a failure
/// when the content says <c>TRANSIENT</c> (one that may pass) or <c>PERMANENT</c>.
/// </summary>
internal sealed class CountingParser : IDocumentParser
{
    private int _parses;

    public int Parses => _parses;

    public ParserDescriptor Descriptor { get; } = new() { Id = "test.text", DisplayName = "Test text", Version = "1.0", Formats = ["txt"] };

    public bool CanParse(SourceFileInfo file, ParserOptions options) => file.Extension == "txt";

    public async Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _parses);
        using var reader = new StreamReader(request.Content);
        var text = await reader.ReadToEndAsync(cancellationToken);
        if (text.Contains("TRANSIENT", StringComparison.Ordinal))
        {
            throw new TransientPortException("The parser is busy.");
        }

        if (text.Contains("PERMANENT", StringComparison.Ordinal))
        {
            throw new InvalidDataException("The file is damaged.");
        }

        progress.Report(new StageProgress("parse", 0.5, "Half the pages"));
        progress.Report(new StageProgress("parse", 1, "Every page"));
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return new ParsedDocument
        {
            Info = new DocumentInfo { SourceFormat = "txt", ParserId = Descriptor.Id, ParserVersion = Descriptor.Version, PageCount = 1 },
            Blocks = [.. lines.Select((line, index) => (Block)new ParagraphBlock(line) { Order = index })],
            Warnings = [new StageWarning("parse.test", "A warning of the parser.")],
        };
    }
}

/// <summary>A chunker that counts its runs: one chunk per paragraph, the first warned of <c>chunk.test</c>.</summary>
internal sealed class CountingChunker(string id = "token") : IChunker
{
    private int _runs;

    public int Runs => _runs;

    private int _failuresLeft;

    public ChunkerDescriptor Descriptor { get; } = new() { Id = id, DisplayName = id };

    /// <summary>Fails the next runs for a reason that may pass, as a worker lost in the middle would.</summary>
    public void FailNext(int runs = 1) => _failuresLeft = runs;

    public async IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _runs);
        await Task.Yield();
        if (Interlocked.Decrement(ref _failuresLeft) >= 0)
        {
            throw new TransientPortException("The chunker was stopped.");
        }

        foreach (var (block, index) in document.Blocks.OfType<ParagraphBlock>().Select((block, index) => (block, index)))
        {
            var chunk = new Chunk { Id = $"c{index}", Kind = ChunkKind.Text, Ordinal = index, Text = block.Text, TokenCount = block.Text.Length };
            if (index == 0)
            {
                chunk.Fields["warnings"] = new List<string> { "chunk.test" };
            }

            yield return chunk;
        }
    }
}

/// <summary>The last node of a test pipeline in place of the indexer: it keeps the hand-off it finds.</summary>
internal sealed class ProbeIndexerFactory(ConcurrentQueue<StageHandoff> seen) : IWorkflowNodeFactory
{
    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = PipelineNodeTypes.Indexer,
        DisplayName = "Probe",
        Category = NodeCategory.Ingestion,
        ConfigSchema = PipelineNodeSchemas.Indexer,
    };

    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => ValidationOutcome.Valid;

    public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => new Probe(context.ExecutorId, node.Id, seen);

    private sealed class Probe(string executorId, string nodeId, ConcurrentQueue<StageHandoff> seen) : NodeExecutor(executorId, nodeId)
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var context = execution.Context;
            seen.Enqueue(await StageHandoff.ReadAsync(context, cancellationToken));
            return NodeResult.Default;
        }
    }
}

/// <summary>The stage runner's probe in place of the indexer (C1.4): it keeps the hand-off it is given.</summary>
internal sealed class ProbeIndexStage(ConcurrentQueue<StageHandoff> seen) : PrismRag.Ingestion.Stages.IIngestionStage
{
    public string NodeType => PipelineNodeTypes.Indexer;

    public ValueTask<PrismRag.Ingestion.Stages.StageOutcome> RunAsync(PrismRag.Ingestion.Stages.StageExecution execution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        seen.Enqueue(execution.RequiredHandoff);
        return ValueTask.FromResult(new PrismRag.Ingestion.Stages.StageOutcome(execution.RequiredHandoff));
    }
}

/// <summary>The harness with the module's own stages, the counting parser and chunker, and a probe in place of the indexer.</summary>
internal sealed class StageHarness : IAsyncDisposable
{
    private StageHarness(IngestionHarness harness, CountingParser parser, CountingChunker chunker, ConcurrentQueue<StageHandoff> seen)
    {
        Harness = harness;
        Parser = parser;
        Chunker = chunker;
        Seen = seen;
    }

    public IngestionHarness Harness { get; }

    public CountingParser Parser { get; }

    public CountingChunker Chunker { get; }

    public ConcurrentQueue<StageHandoff> Seen { get; }

    public IBlobStore Blobs => Harness.Provider.GetRequiredService<IBlobStore>();

    /// <summary>The harness; with <paramref name="realIndexer"/> the module's Indexer runs on the in-memory search index instead of the probe.</summary>
    public static async Task<StageHarness> CreateAsync(bool realIndexer = false, IReadOnlyDictionary<string, string?>? settings = null, Action<IServiceCollection>? configure = null)
    {
        var parser = new CountingParser();
        var chunker = new CountingChunker();
        var seen = new ConcurrentQueue<StageHandoff>();
        var harness = await IngestionHarness.CreateAsync(settings, realStages: true, configure: services =>
        {
            services.AddSingleton<IDocumentParser>(parser);
            services.AddSingleton<IChunker>(chunker);
            services.AddSingleton<IChunker>(new CountingChunker("one"));
            if (!realIndexer)
            {
                var indexer = services.Single(descriptor => descriptor.ImplementationType == typeof(IndexerNodeFactory));
                services.Remove(indexer);
                services.AddSingleton<IWorkflowNodeFactory>(new ProbeIndexerFactory(seen));
                services.AddSingleton<PrismRag.Ingestion.Stages.IIngestionStage>(new ProbeIndexStage(seen));
            }

            configure?.Invoke(services);
        });
        return new StageHarness(harness, parser, chunker, seen);
    }

    /// <summary>The records of a document in the search index, of every generation.</summary>
    public async Task<List<PrismRag.Abstractions.Search.IndexRecord>> RecordsAsync(DocumentId document)
    {
        var search = Harness.Provider.GetRequiredService<PrismRag.Abstractions.Search.ISearchIndexProvider>();
        var index = search.GetIndex(PrismRag.Abstractions.Search.CollectionName.Chunks(Harness.Documents.EmbeddingDimensions));
        var records = new List<PrismRag.Abstractions.Search.IndexRecord>();
        var request = new PrismRag.Abstractions.Search.ScanRequest(new PrismRag.Abstractions.Search.IndexScope(Harness.Workspace, Harness.Dataset))
        {
            Filter = PrismRag.Abstractions.Search.Filter.Eq(PrismRag.Abstractions.Search.IndexFields.DocumentId, document.ToString()),
            Fields = PrismRag.Abstractions.Search.FieldSelection.All,
            IncludeUnavailable = true,
        };
        using (PrismRag.Infrastructure.Tenancy.WorkspaceScope.Begin(Harness.Workspace))
        {
            await foreach (var record in index.ScanAsync(request, TestContext.Current.CancellationToken))
            {
                records.Add(record);
            }
        }

        return records;
    }

    /// <summary>Stores content as a document's and answers the document.</summary>
    public async Task<IngestibleDocument> DocumentAsync(string content, string name = "report.txt", string template = "general", ParsingMode? mode = null)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var key = BlobKey.ContentAddressed(Harness.Workspace, PrismRag.SharedKernel.ContentHash.OfString(content));
        await Blobs.PutAsync(key, new MemoryStream(bytes), null, TestContext.Current.CancellationToken);
        var document = Harness.Documents.Add(Harness.Dataset, template, name, "text/plain", hash, bytes.Length, key.ToString());
        return mode is null ? document : Harness.Documents.Add(document with { ParsingMode = mode with { Template = template } });
    }

    /// <summary>Starts a run of a document and runs its job.</summary>
    public async Task<(Guid Run, JobOutcome Outcome)> IngestAsync(IngestibleDocument document, int attempt = 1, string trigger = IngestionTriggers.Manual)
    {
        var started = await Harness.InAsync(services => services.GetRequiredService<IIngestionService>().StartAsync(Harness.Dataset, new IngestionDocumentsRequest([document.Id]), trigger, TestContext.Current.CancellationToken));
        var run = started.Value.Single().Id;
        return (run, await Harness.HandleAsync(run, attempt));
    }

    /// <summary>The host events of a run's workflow run.</summary>
    public async Task<List<HostEvent>> HostEventsAsync(Guid run)
    {
        var workflowRun = (await Harness.RunAsync(run)).WorkflowRunId!.Value;
        var host = Harness.Provider.GetRequiredService<IWorkflowHost>();
        var events = new List<HostEvent>();
        await foreach (var hostEvent in host.ObserveAsync(workflowRun, Harness.Workspace, 0, TestContext.Current.CancellationToken))
        {
            events.Add(hostEvent);
        }

        return events;
    }

    public ValueTask DisposeAsync() => Harness.DisposeAsync();
}

[Trait("Category", "Unit")]
public sealed class StageResultStoreTests
{
    private static readonly WorkspaceId _workspace = WorkspaceId.New();

    private static readonly DocumentId _document = DocumentId.New();

    [Fact]
    public async Task A_result__round_trips_compressed__with_the_hash_of_its_content()
    {
        var blobs = new InMemoryBlobStore();
        var store = new StageResultStore(blobs);
        var key = StageResultStore.Location(_workspace, _document, "parse", StageResultStore.Key("a", "b"), "parsed.json");
        var content = Encoding.UTF8.GetBytes(new string('x', 10_000));

        var hash = await store.WriteAsync(key, content, TestContext.Current.CancellationToken);
        var read = await store.ReadAsync(key, hash, TestContext.Current.CancellationToken);

        read.Should().Equal(content);
        hash.Should().Be(Convert.ToHexStringLower(SHA256.HashData(content)));
        (await store.ExistsAsync(key, TestContext.Current.CancellationToken)).Should().BeTrue();
        (await blobs.HeadAsync(key, TestContext.Current.CancellationToken))!.Length.Should().BeLessThan(content.Length, "the result is compressed");
        key.ToString().Should().Be($"ws/{_workspace}/doc/{_document}/stage/parse/{StageResultStore.Key("a", "b")}/parsed.json");
    }

    [Fact]
    public async Task A_result_that_changed__or_is_not_the_one_expected__or_is_missing__is_refused()
    {
        var blobs = new InMemoryBlobStore();
        var store = new StageResultStore(blobs);
        var key = StageResultStore.Location(_workspace, _document, "chunk", StageResultStore.Key("c"), "chunks.jsonl");
        await store.WriteAsync(key, "original"u8.ToArray(), TestContext.Current.CancellationToken);

        var wrongHash = () => store.ReadAsync(key, new string('0', 64), TestContext.Current.CancellationToken);
        await wrongHash.Should().ThrowAsync<StageResultException>().WithMessage("*not the one that was written*");

        using (var damaged = new MemoryStream())
        {
            await using (var brotli = new System.IO.Compression.BrotliStream(damaged, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            {
                await brotli.WriteAsync(SHA256.HashData("original"u8.ToArray()), TestContext.Current.CancellationToken);
                await brotli.WriteAsync("tampered"u8.ToArray(), TestContext.Current.CancellationToken);
            }

            damaged.Position = 0;
            await blobs.PutAsync(key, damaged, null, TestContext.Current.CancellationToken);
        }

        var tampered = () => store.ReadAsync(key, null, TestContext.Current.CancellationToken);
        var missing = () => store.ReadAsync(StageResultStore.Location(_workspace, _document, "chunk", "none", "chunks.jsonl"), null, TestContext.Current.CancellationToken);
        await tampered.Should().ThrowAsync<StageResultException>();
        await missing.Should().ThrowAsync<StageResultException>().WithMessage("*cannot be read*");
        StageResultStore.Key("a", null).Should().Be(StageResultStore.Key("a", string.Empty)).And.HaveLength(64);
        StageResultStore.Key("a", "b").Should().NotBe(StageResultStore.Key("ab"), "the parts are kept apart");
    }
}

[Trait("Category", "Unit")]
public sealed class BuiltInPipelineResolverTests
{
    [Fact]
    public void The_datasets_settings__fill_the_nodes_of_its_pipeline()
    {
        var mode = new ParsingMode("general", null, new ParserSettings("1-3"), new ChunkerSettings(256, 20, ["\n", "##"]), new IndexerSettings(0.3, ["title", "keywords"]));

        var canvas = BuiltInPipelineResolver.Resolve(EffectiveConfiguration.From(mode))!;
        var parser = canvas.Nodes.Single(node => node.Type == PipelineNodeTypes.Parser).Config;
        var chunker = canvas.Nodes.Single(node => node.Type == PipelineNodeTypes.TokenChunker).Config;
        var indexer = canvas.Nodes.Single(node => node.Type == PipelineNodeTypes.Indexer).Config;

        parser.GetProperty("pageRanges").GetString().Should().Be("1-3");
        chunker.GetProperty("chunker").GetString().Should().Be("token");
        chunker.GetProperty("chunkSize").GetInt32().Should().Be(256);
        chunker.GetProperty("overlapPercent").GetInt32().Should().Be(20);
        chunker.GetProperty("delimiters").GetString().Should().Be("\n`##`");
        indexer.GetProperty("filenameWeight").GetDouble().Should().Be(0.3);
        indexer.GetProperty("embeddedFields").EnumerateArray().Select(field => field.GetString()).Should().Equal("title", "keywords");
        canvas.Nodes.Single(node => node.Type == PipelineNodeTypes.Begin).Config.ValueKind.Should().NotBe(JsonValueKind.Undefined);
    }

    [Fact]
    public void The_image_vision_and_speech_settings__reach_the_parser_node_and_unset_ones_stay_out()
    {
        var mode = Modes.General() with { Parser = new ParserSettings(Ocr: false, Vision: new VisionSettings(true, "gpt-4o@main@openai", "Describe it.", Tables: true), SpeechModel: "whisper@main@openai") };
        var bare = Modes.General() with { Parser = new ParserSettings(Vision: new VisionSettings(true)) };

        var parser = BuiltInPipelineResolver.Resolve(EffectiveConfiguration.From(mode))!.Nodes.Single(node => node.Type == PipelineNodeTypes.Parser).Config;
        var vision = BuiltInPipelineResolver.Resolve(EffectiveConfiguration.From(bare))!.Nodes.Single(node => node.Type == PipelineNodeTypes.Parser).Config.GetProperty("vision");

        parser.GetProperty("ocr").GetBoolean().Should().BeFalse();
        BuiltInPipelineResolver.Resolve(EffectiveConfiguration.From(Modes.General() with { Parser = new ParserSettings(ParserId: "vision.pdf") }))!.Nodes.Single(node => node.Type == PipelineNodeTypes.Parser).Config.GetProperty("parserId").GetString().Should().Be("vision.pdf");
        parser.GetProperty("speechModel").GetString().Should().Be("whisper@main@openai");
        parser.GetProperty("vision").GetProperty("model").GetString().Should().Be("gpt-4o@main@openai");
        parser.GetProperty("vision").GetProperty("prompt").GetString().Should().Be("Describe it.");
        parser.GetProperty("vision").GetProperty("tables").GetBoolean().Should().BeTrue();
        vision.GetProperty("enabled").GetBoolean().Should().BeTrue();
        vision.TryGetProperty("model", out _).Should().BeFalse();
        vision.TryGetProperty("prompt", out _).Should().BeFalse();
    }

    [Fact]
    public void The_one_template__keeps_each_document_whole__and_a_template_without_a_pipeline__has_none()
    {
        var one = BuiltInPipelineResolver.Resolve(EffectiveConfiguration.From(Modes.General() with { Template = "one" }))!;

        one.Nodes.Single(node => node.Type == PipelineNodeTypes.TokenChunker).Config.GetProperty("chunker").GetString().Should().Be("one");
        BuiltInPipelineResolver.Resolve(EffectiveConfiguration.From(Modes.General() with { Template = "unknown" })).Should().BeNull();
        BuiltInPipelineResolver.Resolve(EffectiveConfiguration.From(Modes.General() with { Parser = new ParserSettings() }))!
            .Nodes.Single(node => node.Type == PipelineNodeTypes.Parser).Config.EnumerateObject().Should().BeEmpty();
    }
}

[Trait("Category", "Unit")]
public sealed class BuiltInPipelinesTests
{
    [Theory]
    [InlineData("general", "token")]
    [InlineData("qa", "qa")]
    [InlineData("manual", "manual")]
    [InlineData("table", "table")]
    [InlineData("paper", "paper")]
    [InlineData("book", "book")]
    [InlineData("laws", "laws")]
    [InlineData("presentation", "presentation")]
    [InlineData("picture", "picture")]
    [InlineData("audio", "audio")]
    [InlineData("email", "email")]
    public void Each_template__has_its_chunker__with_the_datasets_size_children_and_column_roles(string template, string chunker)
    {
        var mode = Modes.General() with { Template = template, Chunker = new ChunkerSettings(256, 10, ["\n"], "。", new Dictionary<string, string> { ["Price"] = "metadata" }) };

        var canvas = BuiltInPipelineResolver.Resolve(EffectiveConfiguration.From(mode))!;
        var config = canvas.Nodes.Single(node => node.Type == PipelineNodeTypes.TokenChunker).Config;
        var catalog = new NodeCatalog([new BeginNodeFactory(), new ParserNodeFactory(), new ChunkerNodeFactory(), new TransformerNodeFactory(), new IndexerNodeFactory()]);

        config.GetProperty("chunker").GetString().Should().Be(chunker);
        config.GetProperty("chunkSize").GetInt32().Should().Be(256);
        config.GetProperty("childDelimiters").GetString().Should().Be("。");
        config.GetProperty("columnRoles").GetProperty("Price").GetString().Should().Be("metadata");
        new CanvasValidator(catalog).Validate(canvas).Where(issue => issue.Severity == IssueSeverity.Error).Should().BeEmpty("the node's schema takes every setting the resolver writes");
        BuiltInPipelineResolver.Templates.Should().HaveCount(12).And.Contain(template);
    }

    [Fact]
    public void The_transformer__gets_the_enrichments_the_dataset_turns_on__with_its_prompts_model_and_requirement()
    {
        var enrichment = new EnrichmentSettings(Keywords: 4, Questions: 0, Summary: true, MetadataFields: [new MetadataFieldDefinition("department", "text", "Who wrote it", ["Finance"])], BuiltInMetadata: ["file_name"], Prompts: new Dictionary<string, string> { ["keywords"] = "K {{ chunks }}", ["documentSummary"] = "D {{ text }}" }, Model: "chat@main@scripted", Required: true);

        var config = BuiltInPipelineResolver.Resolve(EffectiveConfiguration.From(Modes.General() with { Enrichment = enrichment }))!.Nodes.Single(node => node.Type == PipelineNodeTypes.Transformer).Config;
        var none = BuiltInPipelineResolver.Resolve(EffectiveConfiguration.From(Modes.General() with { Enrichment = new EnrichmentSettings(Model: "chat@main@scripted") }))!.Nodes.Single(node => node.Type == PipelineNodeTypes.Transformer).Config;

        TransformerNodeFactory.Enabled(config).Select(entry => entry.Id).Should().Equal("keywords", "summary", "metadata");
        config.GetProperty("keywords").GetProperty("count").GetInt32().Should().Be(4);
        config.GetProperty("keywords").GetProperty("prompt").GetString().Should().Be("K {{ chunks }}");
        config.GetProperty("summary").GetProperty("documentPrompt").GetString().Should().Be("D {{ text }}");
        config.GetProperty("summary").TryGetProperty("prompt", out _).Should().BeFalse();
        config.GetProperty("metadata").GetProperty("fields")[0].GetProperty("values")[0].GetString().Should().Be("Finance");
        config.GetProperty("metadata").GetProperty("builtIn")[0].GetString().Should().Be("file_name");
        config.GetProperty("model").GetString().Should().Be("chat@main@scripted");
        config.GetProperty("required").GetBoolean().Should().BeTrue();
        none.EnumerateObject().Should().BeEmpty("a dataset that turns nothing on gives the transformer nothing to do");
        BuiltInPipelineResolver.Resolve(EffectiveConfiguration.From(Modes.General()))!.Nodes.Single(node => node.Type == PipelineNodeTypes.Transformer).Config.EnumerateObject().Should().BeEmpty();
    }

    [Fact]
    public void The_transformer__tags_from_the_tag_set_the_dataset_names__after_the_questions()
    {
        var source = DatasetId.New();
        var enrichment = new EnrichmentSettings(Keywords: 2, Summary: true, Prompts: new Dictionary<string, string> { ["tags"] = "T {{ tags }}" }, AutoTags: new AutoTagSettings(source, 4));

        var canvas = BuiltInPipelineResolver.Resolve(EffectiveConfiguration.From(Modes.General() with { Enrichment = enrichment }))!;
        var config = canvas.Nodes.Single(node => node.Type == PipelineNodeTypes.Transformer).Config;

        TransformerNodeFactory.Enabled(config).Select(entry => entry.Id).Should().Equal("keywords", "tags", "summary");
        config.GetProperty("tags").GetProperty("tagSet").GetString().Should().Be(source.Value.ToString());
        config.GetProperty("tags").GetProperty("count").GetInt32().Should().Be(4);
        config.GetProperty("tags").GetProperty("prompt").GetString().Should().Be("T {{ tags }}");
        var catalog = new NodeCatalog([new BeginNodeFactory(), new ParserNodeFactory(), new ChunkerNodeFactory(), new TransformerNodeFactory(), new IndexerNodeFactory()]);
        new CanvasValidator(catalog).Validate(canvas).Where(issue => issue.Severity == IssueSeverity.Error).Should().BeEmpty("the node's schema takes the tags");
    }

    [Fact]
    public void A_dataset_without_children_or_roles__leaves_them_out()
    {
        var config = BuiltInPipelineResolver.Resolve(EffectiveConfiguration.From(Modes.General() with { Template = "table" }))!.Nodes.Single(node => node.Type == PipelineNodeTypes.TokenChunker).Config;

        config.TryGetProperty("childDelimiters", out _).Should().BeFalse();
        config.TryGetProperty("columnRoles", out _).Should().BeFalse();
    }
}

[Trait("Category", "Unit")]
public sealed class BuiltInPipelinesGoldenTests
{
    public static TheoryData<string> Templates => [.. BuiltInPipelineResolver.Templates];

    [Theory]
    [MemberData(nameof(Templates))]
    public void Each_built_in_pipeline__validates_and_compiles_with_the_modules_nodes__in_the_graph_of_its_golden_file(string template)
    {
        var catalog = new NodeCatalog([new BeginNodeFactory(), new ParserNodeFactory(), new ChunkerNodeFactory(), new TransformerNodeFactory(), new IndexerNodeFactory()]);
        var canvas = BuiltInPipelineResolver.Resolve(EffectiveConfiguration.From(Modes.General() with { Template = template }))!;

        var issues = new CanvasValidator(catalog).Validate(canvas);
        var compiled = new CanvasCompiler(catalog).CompileForRun(canvas, WorkspaceId.New(), new ServiceCollection().BuildServiceProvider());
        var mermaid = compiled.Workflow.ToMermaidString().ReplaceLineEndings("\n");
        var golden = Path.Combine(AppContext.BaseDirectory, "Golden", $"{template}.mmd");
        if (Environment.GetEnvironmentVariable("PRISM_RAG_UPDATE_GOLDEN") == "1")
        {
            var source = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Golden", $"{template}.mmd");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            File.WriteAllText(source, mermaid);
        }

        issues.Where(issue => issue.Severity == IssueSeverity.Error).Should().BeEmpty();
        File.Exists(golden).Should().BeTrue($"the golden file of '{template}' exists; set PRISM_RAG_UPDATE_GOLDEN=1 to write it");
        mermaid.Should().Be(File.ReadAllText(golden).ReplaceLineEndings("\n"));
    }
}

[Trait("Category", "Component")]
public sealed class ParserStageExecutorTests
{
    private static int TemporaryFiles() => Directory.GetFiles(Path.GetTempPath(), "prismrag-parse-*").Length;

    [Fact]
    public async Task A_document__is_parsed_and_its_result_stored__with_progress__and_its_temporary_file_removed()
    {
        // The parser's progress events are the workflow run's; the stage runner keeps no run event log (C1.4).
        await using var stages = await StageHarness.CreateAsync(settings: Engines.Of(PrismRag.Ingestion.Stages.IngestionEngineOptions.Workflow));
        var document = await stages.DocumentAsync("first line\nsecond line\n");
        var before = TemporaryFiles();

        var (run, outcome) = await stages.IngestAsync(document);
        var handoff = stages.Seen.Single();
        var parsed = ParsedDocumentSerializer.Deserialize(Encoding.UTF8.GetString(await new StageResultStore(stages.Blobs).ReadAsync(BlobKey.Parse(handoff.Parsed!), handoff.ParsedHash, TestContext.Current.CancellationToken)));
        var events = await stages.HostEventsAsync(run);

        outcome.Should().Be(JobOutcome.Completed);
        (await stages.Harness.RunAsync(run)).Status.Should().Be(IngestionRunStatus.Succeeded);
        parsed.Blocks.Should().HaveCount(2);
        handoff.Counters.Should().Be(new StageCounters(Pages: 1, Blocks: 2, Chunks: 2, Tokens: 21));
        handoff.Generation.Should().Be(1);
        stages.Harness.Documents.Generations.Should().ContainSingle().Which.Should().Be((document.Id, 1));
        events.Where(hostEvent => hostEvent.Kind == HostEventKinds.Custom && hostEvent.Payload.GetProperty("type").GetString()!.EndsWith(nameof(StageProgressEvent), StringComparison.Ordinal)).Should().HaveCount(2);
        // The folder is the machine's: a parse of another test may hold a file of its own there for a moment.
        await Eventually.BecomesTrueAsync(() => TemporaryFiles() <= before, "the temporary copy of the source is removed", TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_second_run_of_the_same_content_and_settings__reuses_the_parsed_and_chunked_results()
    {
        await using var stages = await StageHarness.CreateAsync();
        var document = await stages.DocumentAsync("only line\n");

        await stages.IngestAsync(document);
        var (run, outcome) = await stages.IngestAsync(document);

        outcome.Should().Be(JobOutcome.Completed);
        (await stages.Harness.RunAsync(run)).TargetGeneration.Should().Be(1, "the fake documents keep their active generation");
        stages.Parser.Parses.Should().Be(1, "the parser is not run again for the same content, parser and settings");
        stages.Chunker.Runs.Should().Be(1);
        stages.Seen.Select(handoff => handoff.Parsed).Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task A_parser_failure__is_retried_when_it_may_pass__and_fails_the_run_otherwise__and_leaves_no_temporary_file()
    {
        await using var stages = await StageHarness.CreateAsync();
        var transient = await stages.DocumentAsync("TRANSIENT\n", "busy.txt");
        var permanent = await stages.DocumentAsync("PERMANENT\n", "damaged.txt");
        var unknown = await stages.DocumentAsync("anything", "picture.bmp");
        var before = TemporaryFiles();

        var (_, retried) = await stages.IngestAsync(transient);
        var (failedRun, failed) = await stages.IngestAsync(permanent);
        var (unknownRun, _) = await stages.IngestAsync(unknown);

        retried.Should().BeOfType<RetryJobOutcome>();
        failed.Should().Be(JobOutcome.Completed);
        var run = await stages.Harness.RunAsync(failedRun);
        run.Status.Should().Be(IngestionRunStatus.Failed);
        run.Stage.Should().Be("parse");
        run.Error.Should().Contain("The file is damaged.");
        (await stages.Harness.RunAsync(unknownRun)).Error.Should().Contain("No parser reads files of the format 'bmp'");
        // The folder is the machine's: a parse of another test may hold a file of its own there for a moment.
        await Eventually.BecomesTrueAsync(() => TemporaryFiles() <= before, "the temporary copy of the source is removed", TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }
}

[Trait("Category", "Component")]
public sealed class ChunkerStageExecutorTests
{
    [Fact]
    public async Task The_chunks__are_written_as_json_lines_with_their_counts__and_the_warnings_go_on_in_the_hand_off()
    {
        await using var stages = await StageHarness.CreateAsync();
        var document = await stages.DocumentAsync("alpha\nbeta\ngamma\n");

        await stages.IngestAsync(document);
        var handoff = stages.Seen.Single();
        var chunks = ChunkerNodeFactory.ReadChunks(await new StageResultStore(stages.Blobs).ReadAsync(BlobKey.Parse(handoff.Chunks!), handoff.ChunksHash, TestContext.Current.CancellationToken)).ToList();

        chunks.Select(chunk => chunk.Text).Should().Equal("alpha", "beta", "gamma");
        handoff.Counters.Chunks.Should().Be(3);
        handoff.Warnings.Select(warning => warning.Code).Should().Equal("parse.test", "chunk.test");
        handoff.Warnings[1].Message.Should().Be("1 chunk warned of chunk.test.");
    }

    [Fact]
    public async Task The_one_template__uses_the_chunker_that_keeps_the_document_whole()
    {
        await using var stages = await StageHarness.CreateAsync();
        var document = await stages.DocumentAsync("alpha\nbeta\n", template: "one");

        var (_, outcome) = await stages.IngestAsync(document);

        outcome.Should().Be(JobOutcome.Completed);
        stages.Chunker.Runs.Should().Be(0, "the one template asks for the chunker 'one'");
    }
}

/// <summary>What the node fixtures share: a workspace, the counting parser and chunker, the fake documents and a blob store.</summary>
public abstract class PipelineNodeFixture : NodeFactoryFixture
{
    private readonly ServiceProvider _services;

    protected PipelineNodeFixture()
    {
        Blobs = new InMemoryBlobStore();
        _services = new ServiceCollection()
            .AddSingleton<IBlobStore>(Blobs)
            .AddSingleton<IDocumentParser>(new CountingParser())
            .AddSingleton<IChunker>(new CountingChunker())
            .AddSingleton<IDocumentLifecycle>(Documents)
            .AddSingleton<PrismRag.Abstractions.Search.ISearchIndexProvider>(new PrismRag.Testing.Plugins.InMemorySearchIndexProvider())
            .AddIndexing(new FakeModels())
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        Document = Documents.Add(DatasetId.New(), "general", "node.txt", "text/plain", new string('b', 64), 9, BlobKey.ContentAddressed(Workspace, PrismRag.SharedKernel.ContentHash.OfString("node text")).ToString());
    }

    public WorkspaceId Workspace { get; } = WorkspaceId.New();

    internal FakeDocuments Documents { get; } = new();

    internal IngestibleDocument Document { get; }

    internal InMemoryBlobStore Blobs { get; }

    public override IServiceProvider Services => _services;

    public override JsonElement? InvalidConfig => JsonSerializer.SerializeToElement(new { unknownSetting = 1 });

    public override async Task<T> InScopeAsync<T>(Func<Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        using (WorkspaceScope.Begin(Workspace))
        {
            return await work();
        }
    }

    internal StageHandoff Handoff() => new()
    {
        Document = Document.Id,
        Generation = 1,
        ConfigHash = "hash",
        Source = Document.StorageKey,
        FileName = Document.Name,
        MediaType = Document.MediaType,
        SizeBytes = Document.SizeBytes,
        ContentHash = Document.Sha256,
    };

    internal static (string, string) HandoffKey => (StageHandoff.StateScope, StageHandoff.StateKey);

    public override async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}

public sealed class BeginNodeFixture : PipelineNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new BeginNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { });

    public override IReadOnlyDictionary<(string Scope, string Key), JsonElement> InitialState =>
        new Dictionary<(string Scope, string Key), JsonElement>
        {
            [(RunInputExecutor.StateScope, RunInputExecutor.StateKey)] = JsonSerializer.SerializeToElement(new { document = Document.Id.ToString(), generation = 1, configHash = "hash" }),
        };
}

public sealed class ParserNodeFixture : PipelineNodeFixture
{
    public ParserNodeFixture() => Blobs.PutAsync(BlobKey.Parse(Document.StorageKey), new MemoryStream("node text"u8.ToArray()), null, CancellationToken.None).GetAwaiter().GetResult();

    public override IWorkflowNodeFactory Factory { get; } = new ParserNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { pageRanges = "1-2", removeHeadersAndFooters = true });

    public override IReadOnlyDictionary<(string Scope, string Key), JsonElement> InitialState =>
        new Dictionary<(string Scope, string Key), JsonElement> { [HandoffKey] = JsonSerializer.SerializeToElement(Handoff() with { FileName = "node.txt" }, JsonSerializerOptions.Web) };
}

public sealed class ChunkerNodeFixture : PipelineNodeFixture
{
    private readonly StageHandoff _handoff;

    public ChunkerNodeFixture()
    {
        var parsed = new ParsedDocument { Info = new DocumentInfo { SourceFormat = "txt", ParserId = "test.text" }, Blocks = [new ParagraphBlock("node text") { Order = 0 }] };
        var key = StageResultStore.Location(Workspace, Document.Id, "parse", "fixture", ParserNodeFactory.ResultName);
        var hash = new StageResultStore(Blobs).WriteAsync(key, ParsedDocumentSerializer.SerializeToUtf8Bytes(parsed), CancellationToken.None).GetAwaiter().GetResult();
        _handoff = Handoff() with { Parsed = key.ToString(), ParsedHash = hash };
    }

    public override IWorkflowNodeFactory Factory { get; } = new ChunkerNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { chunker = "token", chunkSize = 128 });

    public override IReadOnlyDictionary<(string Scope, string Key), JsonElement> InitialState =>
        new Dictionary<(string Scope, string Key), JsonElement> { [HandoffKey] = JsonSerializer.SerializeToElement(_handoff, JsonSerializerOptions.Web) };
}

public sealed class IndexerNodeFixture : PipelineNodeFixture
{
    private readonly StageHandoff _handoff;

    public IndexerNodeFixture()
    {
        var chunk = new Chunk { Id = "c0", Kind = ChunkKind.Text, Ordinal = 0, Text = "node text", TokenCount = 2 };
        var key = StageResultStore.Location(Workspace, Document.Id, "chunk", "fixture", ChunkerNodeFactory.ResultName);
        var hash = new StageResultStore(Blobs).WriteAsync(key, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(chunk, JsonSerializerOptions.Web) + "\n"), CancellationToken.None).GetAwaiter().GetResult();
        _handoff = Handoff() with { Chunks = key.ToString(), ChunksHash = hash };
    }

    public override IWorkflowNodeFactory Factory { get; } = new IndexerNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { filenameWeight = 0.1 });

    public override IReadOnlyDictionary<(string Scope, string Key), JsonElement> InitialState =>
        new Dictionary<(string Scope, string Key), JsonElement> { [HandoffKey] = JsonSerializer.SerializeToElement(_handoff, JsonSerializerOptions.Web) };
}

[Trait("Category", "Conformance")]
public sealed class BeginNodeConformance(BeginNodeFixture fixture) : NodeFactoryConformanceTests<BeginNodeFixture>(fixture), IClassFixture<BeginNodeFixture>;

[Trait("Category", "Conformance")]
public sealed class ParserNodeConformance(ParserNodeFixture fixture) : NodeFactoryConformanceTests<ParserNodeFixture>(fixture), IClassFixture<ParserNodeFixture>;

[Trait("Category", "Conformance")]
public sealed class ChunkerNodeConformance(ChunkerNodeFixture fixture) : NodeFactoryConformanceTests<ChunkerNodeFixture>(fixture), IClassFixture<ChunkerNodeFixture>;

[Trait("Category", "Conformance")]
public sealed class IndexerNodeConformance(IndexerNodeFixture fixture) : NodeFactoryConformanceTests<IndexerNodeFixture>(fixture), IClassFixture<IndexerNodeFixture>;
