using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Stages;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Ingestion.Tests;

/// <summary>Runs one stage alone, from the hand-off or the input it is given, and tells how it ended.</summary>
internal sealed class SingleNode
{
    private readonly ServiceProvider _services;

    public SingleNode(params IChunker[] chunkers)
    {
        var services = new ServiceCollection()
            .AddSingleton<IBlobStore>(Blobs)
            .AddSingleton<IDocumentParser>(new CountingParser())
            .AddSingleton<IDocumentLifecycle>(Documents);
        foreach (var chunker in chunkers.Length == 0 ? [new CountingChunker()] : chunkers)
        {
            services.AddSingleton(chunker);
        }

        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        Document = Documents.Add(DatasetId.New(), "general", "edge.txt", "text/plain", new string('c', 64), 9, BlobKey.ContentAddressed(Workspace, PrismRag.SharedKernel.ContentHash.OfString("edge text")).ToString());
    }

    public WorkspaceId Workspace { get; } = WorkspaceId.New();

    public InMemoryBlobStore Blobs { get; } = new();

    public FakeDocuments Documents { get; } = new();

    public IngestibleDocument Document { get; }

    public StageHandoff Handoff() => new()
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

    public async Task<StageHandoff> ParsedAsync(int paragraphs)
    {
        var parsed = new ParsedDocument
        {
            Info = new DocumentInfo { SourceFormat = "txt", ParserId = "test.text" },
            Blocks = [.. Enumerable.Range(0, paragraphs).Select(index => (Block)new ParagraphBlock($"paragraph {index}") { Order = index })],
        };
        var key = StageResultStore.Location(Workspace, Document.Id, "parse", "edge", ParseStage.ResultName);
        var hash = await new StageResultStore(Blobs).WriteAsync(key, ParsedDocumentSerializer.SerializeToUtf8Bytes(parsed), TestContext.Current.CancellationToken);
        return Handoff() with { Parsed = key.ToString(), ParsedHash = hash };
    }

    /// <summary>Runs the stage; answers the failure of the stage, if it failed, and the hand-off it left, if it went on.</summary>
    public async Task<(string? Failure, StageHandoff? Left)> RunAsync(IIngestionStage stage, object config, StageSeed seed, bool inWorkspace = true)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(seed);
        var execution = new StageExecution("node", stage.NodeType, JsonSerializer.SerializeToElement(config), _services) { Handoff = seed.Handoff, Input = seed.Input };
        using (inWorkspace ? WorkspaceScope.Begin(Workspace) : null)
        {
            try
            {
                return (null, (await stage.RunAsync(execution, TestContext.Current.CancellationToken)).Handoff);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return (exception.Message, null);
            }
        }
    }

    public static StageSeed State(StageHandoff handoff) => new(handoff, default);

    public static StageSeed Input(object input) => new(null, JsonSerializer.SerializeToElement(input));
}

/// <summary>What a stage run alone starts from: the hand-off of a stage before it, or the run's input.</summary>
internal sealed record StageSeed(StageHandoff? Handoff, JsonElement Input)
{
    public static StageSeed Nothing { get; } = new(null, default);
}

[Trait("Category", "Unit")]
public sealed class PipelineNodeEdgeTests
{
    private static readonly StageSeed _nothing = StageSeed.Nothing;

    [Fact]
    public async Task Begin__fails_a_run_that_names_no_document_or_one_that_is_gone__and_takes_the_first_generation_when_none_is_named()
    {
        var node = new SingleNode();

        var (unnamed, _) = await node.RunAsync(new BeginStage(), new { }, SingleNode.Input(new { other = 1 }));
        var (missing, _) = await node.RunAsync(new BeginStage(), new { }, _nothing);
        var (gone, _) = await node.RunAsync(new BeginStage(), new { }, SingleNode.Input(new { document = DocumentId.New().ToString() }));
        var (_, left) = await node.RunAsync(new BeginStage(), new { }, SingleNode.Input(new { document = node.Document.Id.ToString() }));

        unnamed.Should().Be("The run names no document to ingest.");
        missing.Should().Be("The run names no document to ingest.");
        gone.Should().EndWith("does not exist any more.");
        left!.Generation.Should().Be(1);
        left.ConfigHash.Should().BeEmpty();
        left.Source.Should().Be(node.Document.StorageKey);
    }

    [Fact]
    public async Task A_stage__without_the_hand_off_of_Begin__or_outside_a_workspace__fails()
    {
        var node = new SingleNode();

        var (noHandoff, _) = await node.RunAsync(new ParseStage(), new { }, _nothing);
        var (parserOutside, _) = await node.RunAsync(new ParseStage(), new { }, SingleNode.State(node.Handoff()), inWorkspace: false);
        var (chunkerOutside, _) = await node.RunAsync(new ChunkStage(IngestionStageTypes.TokenChunker, "token"), new { }, SingleNode.State(await node.ParsedAsync(1)), inWorkspace: false);

        noHandoff.Should().Contain("a pipeline starts with Begin");
        parserOutside.Should().Be("A pipeline runs in a workspace scope.");
        chunkerOutside.Should().Be("A pipeline runs in a workspace scope.");
    }

    [Fact]
    public async Task The_parser__takes_its_settings_from_the_node()
    {
        var node = new SingleNode();
        await node.Blobs.PutAsync(BlobKey.Parse(node.Document.StorageKey), new MemoryStream("one\ntwo\n"u8.ToArray()), null, TestContext.Current.CancellationToken);

        var (failure, left) = await node.RunAsync(new ParseStage(), new { parserId = "test.text", maximumPages = 2, removeHeadersAndFooters = false }, SingleNode.State(node.Handoff()));

        failure.Should().BeNull();
        left!.Counters.Blocks.Should().Be(2);
        left.Warnings.Select(warning => warning.Code).Should().Equal("parse.test");
    }

    [Fact]
    public async Task The_chunker__after_no_parser__or_named_but_missing__fails__and_counts_the_warnings_of_several_chunks()
    {
        var node = new SingleNode(new CountingChunker(), new WarningChunker());

        var (unparsed, _) = await node.RunAsync(new ChunkStage(IngestionStageTypes.TokenChunker, "token"), new { }, SingleNode.State(node.Handoff()));
        var (unknown, _) = await node.RunAsync(new ChunkStage(IngestionStageTypes.TokenChunker, "token"), new { chunker = "title" }, SingleNode.State(await node.ParsedAsync(1)));
        var (failure, left) = await node.RunAsync(new ChunkStage(IngestionStageTypes.TokenChunker, "token"), new { chunker = "warned", chunkSize = 128 }, SingleNode.State(await node.ParsedAsync(3)));

        unparsed.Should().Be("The chunker comes after the parser, which left no parsed document.");
        unknown.Should().Be("There is no chunker 'title'.");
        failure.Should().BeNull();
        left!.Warnings.Should().ContainSingle().Which.Message.Should().Be("3 chunks warned of chunk.many.");
    }

    [Fact]
    public async Task The_indexer__without_chunks__fails()
    {
        var node = new SingleNode();

        var (failure, _) = await node.RunAsync(new IndexStage(), new { }, SingleNode.State(node.Handoff()));

        failure.Should().Be("The indexer comes after a chunker, which left no chunks.");
        var (gone, _) = await node.RunAsync(new IndexStage(), new { }, SingleNode.State(node.Handoff() with { Document = DocumentId.New(), Chunks = "ws/x/chunks" }));
        gone.Should().EndWith("does not exist any more.");
        IndexStage.SettingsOf(JsonSerializer.SerializeToElement(new { filenameWeight = 0.3, embeddedFields = new object[] { "summary", 1 } })).Should().BeEquivalentTo(new IndexerSettings(0.3, ["summary"]));
        IndexStage.SettingsOf(default).Should().BeEquivalentTo(new IndexerSettings(0.1, ["text"]));
    }

    [Fact]
    public async Task A_stage_result_shorter_than_its_hash__is_damaged()
    {
        var blobs = new InMemoryBlobStore();
        var key = StageResultStore.Location(WorkspaceId.New(), DocumentId.New(), "parse", "short", "parsed.json");
        using (var compressed = new MemoryStream())
        {
            await using (var brotli = new System.IO.Compression.BrotliStream(compressed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            {
                await brotli.WriteAsync(Encoding.UTF8.GetBytes("short"), TestContext.Current.CancellationToken);
            }

            compressed.Position = 0;
            await blobs.PutAsync(key, compressed, null, TestContext.Current.CancellationToken);
        }

        var read = () => new StageResultStore(blobs).ReadAsync(key, null, TestContext.Current.CancellationToken);

        await read.Should().ThrowAsync<StageResultException>().WithMessage("*is damaged.");
    }

    // Warns every chunk of the same code.
    private sealed class WarningChunker : IChunker
    {
        public ChunkerDescriptor Descriptor { get; } = new() { Id = "warned", DisplayName = "Warned" };

        public async IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            foreach (var (block, index) in document.Blocks.OfType<ParagraphBlock>().Select((block, index) => (block, index)))
            {
                var chunk = new Chunk { Id = $"w{index}", Kind = ChunkKind.Text, Ordinal = index, Text = block.Text, TokenCount = 2 };
                chunk.Fields["warnings"] = new List<string> { "chunk.many" };
                yield return chunk;
            }
        }
    }
}
