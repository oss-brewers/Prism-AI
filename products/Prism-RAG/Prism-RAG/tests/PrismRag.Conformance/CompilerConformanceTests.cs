using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conformance;

/// <summary>The fixture of <c>TCK-COMPILER</c>.</summary>
public abstract class CompilerFixture : ConformanceFixture
{
    /// <summary>The compiler under test.</summary>
    public abstract IKnowledgeCompiler Compiler { get; }

    /// <summary>The settings the kit compiles with; none unless the fixture gives some.</summary>
    public virtual JsonElement? Settings => null;

    /// <summary>The chat model the compiler is handed, such as a scripted one; none unless the fixture gives one.</summary>
    public virtual IChatClient? ChatModel => null;

    /// <summary>The embedding model the compiler is handed, such as hash embeddings; none unless the fixture gives one.</summary>
    public virtual IEmbeddingGenerator<string, Embedding<float>>? EmbeddingModel => null;

    /// <summary>The documents the kit compiles, each with its chunks. The kit's own unless a fixture has better ones.</summary>
    public virtual IReadOnlyList<CompilerSampleDocument> Documents { get; } = CompilerSamples.Documents;
}

/// <summary>A document of the compiler kit, with its chunks.</summary>
/// <param name="Document">The document.</param>
/// <param name="Chunks">Its chunks, in reading order.</param>
public sealed record CompilerSampleDocument(DocumentId Document, IReadOnlyList<Chunk> Chunks);

/// <summary>The documents the compiler kit uses unless a fixture gives others.</summary>
public static class CompilerSamples
{
    /// <summary>Two documents of a few chunks each, under headings.</summary>
    public static IReadOnlyList<CompilerSampleDocument> Documents { get; } =
    [
        Of(
            "Solar energy",
            "Solar panels turn sunlight into electricity. The panels are made of silicon cells.",
            "Batteries store the energy of the day for the night. A battery lasts about ten years.",
            "The grid takes what the house does not use, and pays for it."),
        Of(
            "Wind energy",
            "Wind turbines turn the wind into electricity. A turbine has three blades.",
            "Offshore farms stand in the sea, where the wind is stronger."),
    ];

    private static CompilerSampleDocument Of(string heading, params string[] texts)
    {
        var document = DocumentId.New();
        var chunks = texts.Select((text, ordinal) => new Chunk
        {
            Id = Chunk.ComputeId(document, ChunkKind.Text, ordinal, text),
            Kind = ChunkKind.Text,
            Ordinal = ordinal,
            Text = text,
            HeadingPath = [heading],
            Pages = [ordinal + 1],
            TokenCount = text.Split(' ').Length,
            Fields = new Dictionary<string, object?>(StringComparer.Ordinal) { ["document_id"] = document.ToString() },
        }).ToList();
        return new CompilerSampleDocument(document, chunks);
    }
}

/// <summary>
/// <c>TCK-COMPILER</c> (design document 05, section 13): what every knowledge compiler must do. Its artifacts are
/// structurally valid (a key, unique within the run, and a title); each names the chunks it was made from, all of which
/// were in scope; compiling the same chunks again writes the same artifacts; and when a document goes, or loses chunks,
/// no artifact left after the next compilation cites what is gone.
/// </summary>
/// <typeparam name="TFixture">The fixture that creates the compiler.</typeparam>
public abstract class CompilerConformanceTests<TFixture>(TFixture fixture) : ConformanceTests<TFixture>(fixture)
    where TFixture : CompilerFixture
{
    private static readonly WorkspaceId _workspace = WorkspaceId.New();

    private static readonly DatasetId _dataset = DatasetId.New();

    private bool DatasetScope => Fixture.Compiler.Descriptor.Scope == CompilationScope.Dataset;

    [Fact]
    public async Task Structure__every_artifact_has_a_key_unique_in_the_run_and_a_title()
    {
        foreach (var context in await CompileAllAsync())
        {
            context.Written.Should().NotBeEmpty("the kit's chunks are enough to compile something");
            context.Written.Should().OnlyContain(artifact => artifact.Key.Length > 0 && artifact.Title.Length > 0);
            context.Written.Select(artifact => artifact.Key).Should().OnlyHaveUniqueItems();
        }
    }

    [Fact]
    public async Task Edges__join_artifacts_the_compilation_wrote()
    {
        foreach (var context in await CompileAllAsync())
        {
            var keys = context.Written.Select(artifact => artifact.Key).ToHashSet(StringComparer.Ordinal);
            context.Edges.Should().OnlyContain(edge => keys.Contains(edge.From) && keys.Contains(edge.To) && edge.Relation.Length > 0, "an edge joins two artifacts by their keys");
        }
    }

    [Fact]
    public async Task Sources__every_artifact_cites_chunks_that_were_in_scope()
    {
        foreach (var context in await CompileAllAsync())
        {
            var inScope = context.Chunks.Select(chunk => chunk.Id).ToHashSet(StringComparer.Ordinal);
            context.Written.Should().OnlyContain(artifact => artifact.SourceChunkIds.Count > 0, "an artifact can be cited and refreshed only through its sources");
            context.Written.SelectMany(artifact => artifact.SourceChunkIds).Should().OnlyContain(id => inScope.Contains(id));
        }
    }

    [Fact]
    public async Task Idempotence__compiling_the_same_chunks_again_writes_the_same_artifacts()
    {
        var first = await CompileAllAsync();
        var second = await CompileAllAsync();

        second.Select(Fingerprint).Should().Equal(first.Select(Fingerprint));
    }

    [Fact]
    public async Task Removal__no_artifact_left_cites_what_went()
    {
        var documents = Fixture.Documents;
        documents.Should().HaveCountGreaterThan(1, "the removal case takes one document of several away");
        var gone = documents[^1];
        var kept = documents.Take(documents.Count - 1).ToList();
        IReadOnlyDictionary<string, CompiledArtifact> left;
        if (DatasetScope)
        {
            // The dataset's set is what the compilations wrote, less what they removed.
            var first = await CompileAsync(null, documents, new CompilationPlan([.. documents.Select(document => document.Document)], []));
            var set = first.Written.ToDictionary(artifact => artifact.Key, StringComparer.Ordinal);
            var second = await CompileAsync(null, kept, new CompilationPlan([], [gone.Document]), [.. set.Values]);
            foreach (var key in second.Deleted)
            {
                set.Remove(key);
            }

            foreach (var artifact in second.Written)
            {
                set[artifact.Key] = artifact;
            }

            left = set;
        }
        else
        {
            // A document's set is replaced by its latest compilation; here the document lost its last chunk.
            var document = documents[0];
            var shorter = document with { Chunks = [.. document.Chunks.Take(document.Chunks.Count - 1)] };
            await CompileAsync(document.Document, [document], null);
            var second = await CompileAsync(document.Document, [shorter], null);
            left = second.Written.ToDictionary(artifact => artifact.Key, StringComparer.Ordinal);
            gone = new CompilerSampleDocument(document.Document, [document.Chunks[^1]]);
        }

        var removed = gone.Chunks.Select(chunk => chunk.Id).ToHashSet(StringComparer.Ordinal);
        left.Values.SelectMany(artifact => artifact.SourceChunkIds).Should().NotContain(id => removed.Contains(id));
    }

    // Each document on its own for a document-scope compiler; the whole dataset at once for a dataset-scope one.
    private async Task<IReadOnlyList<KitCompilationContext>> CompileAllAsync()
    {
        var documents = Fixture.Documents;
        if (DatasetScope)
        {
            return [await CompileAsync(null, documents, new CompilationPlan([.. documents.Select(document => document.Document)], []))];
        }

        var contexts = new List<KitCompilationContext>();
        foreach (var document in documents)
        {
            contexts.Add(await CompileAsync(document.Document, [document], null));
        }

        return contexts;
    }

    private async Task<KitCompilationContext> CompileAsync(DocumentId? document, IReadOnlyList<CompilerSampleDocument> scope, CompilationPlan? plan, IReadOnlyList<CompiledArtifact>? stored = null)
    {
        var context = new KitCompilationContext(_workspace, _dataset, document, Fixture.Settings, Fixture.ChatModel, [.. scope.SelectMany(sample => sample.Chunks)], plan) { Embeddings = Fixture.EmbeddingModel, Stored = stored ?? [] };
        var outcome = await Fixture.Compiler.CompileAsync(context, Cancellation);
        outcome.Should().NotBeNull();
        return context;
    }

    private static string Fingerprint(KitCompilationContext context) =>
        string.Join('\n', context.Written.OrderBy(artifact => artifact.Key, StringComparer.Ordinal)
            .Select(artifact => $"{artifact.Key}|{artifact.Title}|{artifact.Body}|{string.Join(',', artifact.SourceChunkIds)}"));
}

/// <summary>The context the compiler kit hands a compiler: the chunks in memory, what it writes and removes kept, and a cache in memory.</summary>
public sealed class KitCompilationContext(
    WorkspaceId workspace,
    DatasetId dataset,
    DocumentId? document,
    JsonElement? settings,
    IChatClient? chatModel,
    IReadOnlyList<Chunk> chunks,
    CompilationPlan? plan) : CompilationContext
{
    private readonly Dictionary<string, string> _cache = new(StringComparer.Ordinal);

    private readonly List<CompiledArtifact> _written = [];

    private readonly List<CompiledEdge> _edges = [];

    /// <summary>The chunks in scope.</summary>
    public IReadOnlyList<Chunk> Chunks { get; } = chunks;

    /// <summary>What the compiler wrote, a later write of a key replacing an earlier one.</summary>
    public IReadOnlyList<CompiledArtifact> Written => _written;

    /// <summary>The edges the compiler wrote.</summary>
    public IReadOnlyList<CompiledEdge> Edges => _edges;

    /// <summary>The artifacts of the kind as earlier compilations stored them, which the compiler may read back.</summary>
    public IReadOnlyList<CompiledArtifact> Stored { get; init; } = [];

    /// <summary>The keys the compiler removed.</summary>
    public HashSet<string> Deleted { get; } = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public override WorkspaceId Workspace => workspace;

    /// <inheritdoc />
    public override DatasetId Dataset => dataset;

    /// <inheritdoc />
    public override DocumentId? Document => document;

    /// <inheritdoc />
    public override JsonElement? Settings => settings;

    /// <inheritdoc />
    public override IChatClient? ChatModel => chatModel;

    /// <summary>The embedding model handed to the compiler.</summary>
    public IEmbeddingGenerator<string, Embedding<float>>? Embeddings { get; init; }

    /// <inheritdoc />
    public override IEmbeddingGenerator<string, Embedding<float>>? EmbeddingModel => Embeddings;

    /// <summary>The extraction handed to the compiler; none by default, and the compiler then asks its own prompts.</summary>
    public ICompilerExtraction? Extractions { get; init; }

    /// <inheritdoc />
    public override ICompilerExtraction? Extraction => Extractions;

    /// <inheritdoc />
    public override IProgress<StageProgress> Progress { get; } = new Progress<StageProgress>();

    /// <inheritdoc />
    public override CompilationPlan? Plan => plan;

    /// <inheritdoc />
    public override IAsyncEnumerable<Chunk> ReadChunksAsync(CancellationToken cancellationToken) => StreamAsync(Chunks, cancellationToken);

    /// <inheritdoc />
    public override Task WriteArtifactAsync(CompiledArtifact artifact, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        _written.RemoveAll(written => string.Equals(written.Key, artifact.Key, StringComparison.Ordinal));
        _written.Add(artifact);
        Deleted.Remove(artifact.Key);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task DeleteArtifactAsync(string key, CancellationToken cancellationToken)
    {
        Deleted.Add(key);
        _written.RemoveAll(written => string.Equals(written.Key, key, StringComparison.Ordinal));
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override IAsyncEnumerable<CompiledArtifact> ReadArtifactsAsync(CancellationToken cancellationToken) => Stored.ToAsyncEnumerable();

    /// <inheritdoc />
    public override Task WriteEdgeAsync(CompiledEdge edge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(edge);
        _edges.Add(edge);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override ValueTask<string?> GetCachedAsync(ContentHash key, CancellationToken cancellationToken) =>
        ValueTask.FromResult(_cache.GetValueOrDefault(key.ToHex()));

    /// <inheritdoc />
    public override ValueTask SetCachedAsync(ContentHash key, string value, CancellationToken cancellationToken)
    {
        _cache[key.ToHex()] = value;
        return ValueTask.CompletedTask;
    }

    private static async IAsyncEnumerable<Chunk> StreamAsync(IReadOnlyList<Chunk> chunks, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var chunk in chunks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return chunk;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }
}
