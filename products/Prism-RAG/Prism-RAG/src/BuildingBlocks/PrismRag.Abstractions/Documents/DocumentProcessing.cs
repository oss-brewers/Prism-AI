using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Models;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Documents;

/// <summary>Where a parser runs.</summary>
public enum IsolationMode
{
    /// <summary>In the worker process. For managed parsers of trusted formats.</summary>
    InProcess = 0,

    /// <summary>In the supervised parser host, which keeps native code out of the worker.</summary>
    ParserHost = 1,

    /// <summary>In a remote service.</summary>
    Remote = 2,
}

/// <summary>What a parser is and which files it reads.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ParserDescriptor
{
    /// <summary>The id of the parser, for example <c>pdf.layout</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The name shown to users.</summary>
    public required string DisplayName { get; init; }

    /// <summary>The version of the parser. A change of version makes cached results stale.</summary>
    public required string Version { get; init; }

    /// <summary>The formats it reads, as lower-case file extensions without the dot.</summary>
    public required IReadOnlyList<string> Formats { get; init; }

    /// <summary>Where it runs.</summary>
    public IsolationMode Isolation { get; init; } = IsolationMode.InProcess;

    /// <summary>The models it calls through <see cref="ParseRequest.Models"/>, such as vision or speech-to-text; none for most parsers.</summary>
    public ModelCapabilities RequiredModels { get; init; }

    /// <summary>True when its blocks carry positions.</summary>
    public bool ProducesPositions { get; init; }

    /// <summary>The schema of its settings.</summary>
    public JsonSchemaDocument OptionsSchema { get; init; } = JsonSchemaDocument.Empty;
}

/// <summary>What is known about a file before it is parsed.</summary>
/// <param name="FileName">The file name.</param>
/// <param name="Extension">The lower-case extension without the dot.</param>
/// <param name="Length">The length in bytes.</param>
/// <param name="MediaType">The media type the platform detected.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SourceFileInfo(string FileName, string Extension, long Length, string? MediaType = null)
{
    /// <summary>The SHA-256 of the content.</summary>
    public ContentHash? Hash { get; init; }
}

/// <summary>How a file is parsed.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ParserOptions
{
    /// <summary>The settings of the parser, as its schema describes them.</summary>
    public JsonElement? Settings { get; init; }

    /// <summary>The language to expect, when it is known.</summary>
    public string? Language { get; init; }

    /// <summary>The most pages to read, or null for all.</summary>
    public int? MaximumPages { get; init; }

    /// <summary>False to keep running headers and footers as blocks.</summary>
    public bool RemoveHeadersAndFooters { get; init; } = true;
}

/// <summary>A file to parse.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ParseRequest
{
    /// <summary>The workspace the document belongs to.</summary>
    public required WorkspaceId Workspace { get; init; }

    /// <summary>The document, so that the parser can store images under it.</summary>
    public required DocumentId Document { get; init; }

    /// <summary>What is known about the file.</summary>
    public required SourceFileInfo File { get; init; }

    /// <summary>The content. The caller disposes it.</summary>
    public required Stream Content { get; init; }

    /// <summary>How to parse it.</summary>
    public ParserOptions Options { get; init; } = new();

    /// <summary>The models the parser may call, given by the parser stage in the worker; null in the parser host, which reaches no model.</summary>
    public IParserModels? Models { get; init; }

    /// <summary>
    /// The pages of the file as images, rendered where native code may run, given by the parser stage in the worker for a
    /// format a page renderer reads; null otherwise.
    /// </summary>
    public IPageImages? Pages { get; init; }
}

/// <summary>The pages of the file being parsed, as images: rendered in the parser host when the renderer asks for it.</summary>
public interface IPageImages
{
    /// <summary>Renders pages, counted from zero, at a resolution; pages past the end are left out.</summary>
    /// <exception cref="Errors.PermanentPortException">The file cannot be rendered.</exception>
    Task<IReadOnlyList<PageImage>> RenderAsync(IReadOnlyList<int> pageIndexes, int dpi, CancellationToken cancellationToken);
}

/// <summary>What a page renderer is and which files it renders.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record PageRendererDescriptor
{
    /// <summary>The id of the renderer, for example <c>pdf.pages</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The formats it renders, as lower-case file extensions without the dot.</summary>
    public required IReadOnlyList<string> Formats { get; init; }

    /// <summary>Where it runs; one that loads native code asks for the parser host.</summary>
    public IsolationMode Isolation { get; init; } = IsolationMode.InProcess;
}

/// <summary>Pages of a file to render.</summary>
/// <param name="File">What is known about the file.</param>
/// <param name="Content">The content. The caller disposes it.</param>
/// <param name="PageIndexes">The pages, counted from zero.</param>
/// <param name="Dpi">The resolution.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record PageRenderRequest(SourceFileInfo File, Stream Content, IReadOnlyList<int> PageIndexes, int Dpi);

/// <summary>Renders pages of a document as PNG images, for the parsers that read pages as pictures (WP-5.6). A plugin registers one as a service.</summary>
public interface IPageRenderer
{
    /// <summary>What the renderer is.</summary>
    PageRendererDescriptor Descriptor { get; }

    /// <summary>Renders the pages asked for; pages past the end are left out.</summary>
    /// <exception cref="Errors.PermanentPortException">The file cannot be rendered.</exception>
    Task<IReadOnlyList<PageImage>> RenderAsync(PageRenderRequest request, CancellationToken cancellationToken);
}

/// <summary>Whether a parser can be used now, and why not when it cannot (FR-PARSE-014).</summary>
/// <param name="IsAvailable">True when it can.</param>
/// <param name="Reason">Why it cannot, for the catalogue.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ParserAvailability(bool IsAvailable, string? Reason = null)
{
    /// <summary>Available.</summary>
    public static ParserAvailability Available { get; } = new(true);
}

/// <summary>A parser that can tell whether it can be used, such as one whose service must be configured first.</summary>
public interface IParserAvailability
{
    /// <summary>Whether it can be used now.</summary>
    ParserAvailability Availability { get; }
}

/// <summary>
/// The models a parser may call (design document 05, section 7), resolved in the workspace of the document by the model
/// gateway: a plugin cannot reach the gateway itself, so the parser stage hands it this.
/// </summary>
public interface IParserModels
{
    /// <summary>A transcriber for the speech-to-text model named (<c>model@instance@provider</c>), or for the workspace's default when none is.</summary>
    /// <exception cref="Errors.PermanentPortException">The model cannot be resolved or cannot transcribe.</exception>
    Task<ISpeechToText> GetSpeechToTextAsync(string? model, CancellationToken cancellationToken);

    /// <summary>A chat client for the vision model named (<c>model@instance@provider</c>), or for the workspace's default vision model when none is.</summary>
    /// <exception cref="Errors.PermanentPortException">The model cannot be resolved or cannot see images.</exception>
    Task<IChatClient> GetVisionChatClientAsync(string? model, CancellationToken cancellationToken);
}

/// <summary>What a thumbnail renderer is and which files it renders.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ThumbnailRendererDescriptor
{
    /// <summary>The id of the renderer, for example <c>pdf.thumbnail</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The formats it renders, as lower-case file extensions without the dot.</summary>
    public required IReadOnlyList<string> Formats { get; init; }

    /// <summary>Where it runs; one that loads native code asks for the parser host.</summary>
    public IsolationMode Isolation { get; init; } = IsolationMode.InProcess;
}

/// <summary>A file to make a thumbnail of.</summary>
/// <param name="File">What is known about the file.</param>
/// <param name="Content">The content. The caller disposes it.</param>
/// <param name="MaximumEdge">The longest side of the thumbnail, in pixels.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ThumbnailRequest(SourceFileInfo File, Stream Content, int MaximumEdge = 256);

/// <summary>A thumbnail: an encoded image and its size.</summary>
/// <param name="Data">The encoded image.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="Width">Its width in pixels.</param>
/// <param name="Height">Its height in pixels.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record Thumbnail(ReadOnlyMemory<byte> Data, string MediaType, int Width, int Height);

/// <summary>
/// Makes the thumbnail of a document: its first page or slide, or the image itself made small (FR-PARSE-032). A plugin
/// registers one as a service beside its parsers; a format no renderer reads gets a placeholder.
/// </summary>
public interface IThumbnailRenderer
{
    /// <summary>What the renderer is.</summary>
    ThumbnailRendererDescriptor Descriptor { get; }

    /// <summary>Renders the thumbnail, or returns null when the file has nothing to show.</summary>
    /// <exception cref="Errors.PermanentPortException">The file cannot be read.</exception>
    Task<Thumbnail?> RenderAsync(ThumbnailRequest request, CancellationToken cancellationToken);
}

/// <summary>Reads files of some formats into the parsed document model.</summary>
public interface IDocumentParser
{
    /// <summary>What the parser is.</summary>
    ParserDescriptor Descriptor { get; }

    /// <summary>True when the parser can read the file with these options.</summary>
    bool CanParse(SourceFileInfo file, ParserOptions options);

    /// <summary>Parses a file.</summary>
    Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken);
}

/// <summary>What a layout analyser is.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record LayoutAnalyzerDescriptor
{
    /// <summary>The id of the analyser.</summary>
    public required string Id { get; init; }

    /// <summary>The name shown to users.</summary>
    public required string DisplayName { get; init; }

    /// <summary>The model pack it loads, when it loads one.</summary>
    public string? ModelPack { get; init; }

    /// <summary>The kinds of region it tells apart.</summary>
    public IReadOnlyList<LayoutRegionKind> RegionKinds { get; init; } = [];
}

/// <summary>How a page is analysed.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record LayoutOptions
{
    /// <summary>The languages to expect.</summary>
    public IReadOnlyList<string> Languages { get; init; } = [];

    /// <summary>False to skip the recognition of table structure.</summary>
    public bool RecogniseTables { get; init; } = true;

    /// <summary>False to skip the recognition of text in regions.</summary>
    public bool RecogniseText { get; init; } = true;
}

/// <summary>A rendered page.</summary>
/// <param name="PageIndex">The page, counted from zero.</param>
/// <param name="Data">The encoded image.</param>
/// <param name="MediaType">The media type of the image.</param>
/// <param name="Width">The width in pixels.</param>
/// <param name="Height">The height in pixels.</param>
/// <param name="Dpi">The resolution it was rendered at.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record PageImage(int PageIndex, ReadOnlyMemory<byte> Data, string MediaType, int Width, int Height, int Dpi);

/// <summary>What a region of a page holds.</summary>
public enum LayoutRegionKind
{
    /// <summary>Body text.</summary>
    Text = 0,

    /// <summary>A title or heading.</summary>
    Title = 1,

    /// <summary>A list item.</summary>
    ListItem = 2,

    /// <summary>A table.</summary>
    Table = 3,

    /// <summary>A figure.</summary>
    Figure = 4,

    /// <summary>A formula.</summary>
    Formula = 5,

    /// <summary>A caption.</summary>
    Caption = 6,

    /// <summary>A running header.</summary>
    Header = 7,

    /// <summary>A running footer.</summary>
    Footer = 8,

    /// <summary>Source code.</summary>
    Code = 9,
}

/// <summary>A region a layout analyser found on a page.</summary>
/// <param name="Kind">What it holds.</param>
/// <param name="Box">Where it is, in page points.</param>
/// <param name="Confidence">How sure the model is, from 0 to 1.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record LayoutRegion(LayoutRegionKind Kind, BoundingBox Box, double Confidence)
{
    /// <summary>The place of the region in reading order, when the analyser orders regions.</summary>
    public int? ReadingOrder { get; init; }

    /// <summary>The text recognised in the region.</summary>
    public string? Text { get; init; }

    /// <summary>The cells of a table region, when the structure was recognised.</summary>
    public IReadOnlyList<TableCell> Cells { get; init; } = [];
}

/// <summary>A line of text an analyser read on a page.</summary>
/// <param name="Box">Where it is, in page points.</param>
/// <param name="Text">What it says.</param>
/// <param name="Confidence">How sure the recogniser is, from 0 to 1.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record LayoutLine(BoundingBox Box, string Text, double Confidence);

/// <summary>What a layout analyser found on one page.</summary>
/// <param name="PageIndex">The page, counted from zero.</param>
/// <param name="Regions">The regions.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record PageLayout(int PageIndex, IReadOnlyList<LayoutRegion> Regions)
{
    /// <summary>The text lines it read, top to bottom, when it was asked to read text; empty otherwise.</summary>
    public IReadOnlyList<LayoutLine> Lines { get; init; } = [];
}

/// <summary>Finds regions, text lines and table structure on a page image. This is where a layout model pack plugs in.</summary>
public interface ILayoutAnalyzer
{
    /// <summary>What the analyser is.</summary>
    LayoutAnalyzerDescriptor Descriptor { get; }

    /// <summary>Analyses one page.</summary>
    Task<PageLayout> AnalyzeAsync(PageImage page, LayoutOptions options, CancellationToken cancellationToken);
}

/// <summary>What a chunk is made from, which decides how it is shown and searched.</summary>
public enum ChunkKind
{
    /// <summary>Running text.</summary>
    Text = 0,

    /// <summary>A table.</summary>
    Table = 1,

    /// <summary>A figure.</summary>
    Figure = 2,

    /// <summary>A small part of a parent chunk, searched in its place.</summary>
    Child = 3,

    /// <summary>A question with its answer.</summary>
    QuestionAnswer = 4,

    /// <summary>One row or object.</summary>
    Record = 5,

    /// <summary>One slide.</summary>
    Slide = 6,

    /// <summary>The whole document.</summary>
    Whole = 7,

    /// <summary>A summary a compiler wrote over chunks (design document 05, section 13.3).</summary>
    Summary = 8,

    /// <summary>A node of a compiled tree, with its summary.</summary>
    TreeNode = 9,

    /// <summary>An atomic statement a compiler drew from a chunk, with its verbatim quote.</summary>
    Claim = 10,
}

/// <summary>A piece of a document that is embedded, searched and cited.</summary>
public sealed record Chunk
{
    /// <summary>The deterministic id. See <see cref="ComputeId"/>.</summary>
    public required string Id { get; init; }

    /// <summary>What the chunk is made from.</summary>
    public required ChunkKind Kind { get; init; }

    /// <summary>The place of the chunk in the document.</summary>
    public required int Ordinal { get; init; }

    /// <summary>What is shown and cited.</summary>
    public required string Text { get; init; }

    /// <summary>What is embedded and searched, when that differs from what is shown.</summary>
    public string? IndexText { get; init; }

    /// <summary>The parent chunk of a child.</summary>
    public string? ParentId { get; init; }

    /// <summary>The headings above the chunk, outermost first.</summary>
    public IReadOnlyList<string> HeadingPath { get; init; } = [];

    /// <summary>Where the chunk is in the document.</summary>
    public IReadOnlyList<Position> Positions { get; init; } = [];

    /// <summary>The numbers of the pages it lies on.</summary>
    public IReadOnlyList<int> Pages { get; init; } = [];

    /// <summary>The id of the image of the chunk, when it has one.</summary>
    public string? ImageId { get; init; }

    /// <summary>The number of tokens of the text.</summary>
    public int TokenCount { get; init; }

    /// <summary>What enrichers add: keywords, questions, tags, a summary, metadata, record fields.</summary>
    public Dictionary<string, object?> Fields { get; init; } = [];

    /// <summary>
    /// The id of a chunk: the first 26 characters of the Base32 form of the SHA-256 of the document id, the
    /// kind, the ordinal and the SHA-256 of the text. The same input always gives the same id, so indexing a
    /// document again replaces its records, and any change to the input gives another id.
    /// </summary>
    public static string ComputeId(DocumentId document, ChunkKind kind, int ordinal, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (document.IsEmpty)
        {
            throw new ArgumentException("A chunk id needs a document.", nameof(document));
        }

        var textHash = ContentHash.OfString(text).ToHex();
        var input = string.Create(CultureInfo.InvariantCulture, $"{document}|{WireName(kind)}|{ordinal}|{textHash}");
        return ContentHash.OfString(input).ToShortString();
    }

    // The names are part of the id, so they never change, whatever the enumeration members are called.
    private static string WireName(ChunkKind kind) => kind switch
    {
        ChunkKind.Text => "text",
        ChunkKind.Table => "table",
        ChunkKind.Figure => "figure",
        ChunkKind.Child => "child",
        ChunkKind.QuestionAnswer => "qa",
        ChunkKind.Record => "record",
        ChunkKind.Slide => "slide",
        ChunkKind.Whole => "whole",
        ChunkKind.Summary => "summary",
        ChunkKind.TreeNode => "tree_node",
        ChunkKind.Claim => "claim",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "The chunk kind is not known."),
    };
}

/// <summary>What a chunker is.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ChunkerDescriptor
{
    /// <summary>The id of the chunker, for example <c>token</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The name shown to users.</summary>
    public required string DisplayName { get; init; }

    /// <summary>The schema of its settings.</summary>
    public JsonSchemaDocument OptionsSchema { get; init; } = JsonSchemaDocument.Empty;

    /// <summary>The block types it accepts, by their JSON <c>type</c>. Empty means all.</summary>
    public IReadOnlyList<string> AcceptedBlockTypes { get; init; } = [];
}

/// <summary>How a document is chunked.</summary>
/// <param name="Document">The document, which chunk ids are derived from.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ChunkerOptions(DocumentId Document)
{
    /// <summary>The settings of the chunker, as its schema describes them.</summary>
    public JsonElement? Settings { get; init; }

    /// <summary>Counts tokens the way the embedding model of the dataset does. Null means the chunker estimates.</summary>
    public Func<string, int>? CountTokens { get; init; }

    /// <summary>The most tokens the embedding model of the dataset takes, or null when it is not known.</summary>
    public int? EmbeddingInputLimit { get; init; }
}

/// <summary>Cuts a parsed document into chunks.</summary>
public interface IChunker
{
    /// <summary>What the chunker is.</summary>
    ChunkerDescriptor Descriptor { get; }

    /// <summary>Yields the chunks of a document in reading order.</summary>
    IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken);
}

/// <summary>What an enricher is.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record EnricherDescriptor
{
    /// <summary>The id of the enricher, for example <c>keywords</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The name shown to users.</summary>
    public required string DisplayName { get; init; }

    /// <summary>The chunk fields it writes.</summary>
    public required IReadOnlyList<string> ProducesFields { get; init; }

    /// <summary>
    /// The built-in skills its prompts come from, by the name of the prompt (C4.6): <c>prompt</c> to <c>builtin/keywords</c>,
    /// for instance. The enrich stage builds each skill's prompt and gives it to the enricher as instructions.
    /// </summary>
    public IReadOnlyDictionary<string, string> Skills { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>What the model it is given must be able to do.</summary>
    public ModelCapabilities RequiredCapabilities { get; init; } = ModelCapabilities.None;

    /// <summary>The schema of its settings.</summary>
    public JsonSchemaDocument OptionsSchema { get; init; } = JsonSchemaDocument.Empty;

    /// <summary>
    /// True for an enricher that reads the whole document at once, such as a summary or the document's metadata: it is
    /// given every chunk in one call and batches its own model calls. False for one given the chunks in batches.
    /// </summary>
    public bool WholeDocument { get; init; }
}

/// <summary>
/// What the platform hands an enricher: the document it works on, the models that were resolved for it, a
/// cache keyed by content, a place to report progress and one to warn of what it could not do. An enricher never
/// reaches a store itself.
/// </summary>
public abstract class EnrichmentContext
{
    /// <summary>The workspace.</summary>
    public abstract WorkspaceId Workspace { get; }

    /// <summary>The dataset.</summary>
    public abstract DatasetId Dataset { get; }

    /// <summary>The document.</summary>
    public abstract DocumentId Document { get; }

    /// <summary>The document's file name.</summary>
    public abstract string DocumentName { get; }

    /// <summary>When the document was last changed.</summary>
    public abstract DateTimeOffset DocumentUpdatedAt { get; }

    /// <summary>Records what the enricher could not do; the chunks go on without the field.</summary>
    public abstract void Warn(StageWarning warning);

    /// <summary>The settings of the enricher, as its schema describes them.</summary>
    public abstract JsonElement? Settings { get; }

    /// <summary>The chat model resolved for the enricher, when it asked for one.</summary>
    public abstract IChatClient? ChatModel { get; }

    /// <summary>Where to report progress.</summary>
    public abstract IProgress<StageProgress> Progress { get; }

    /// <summary>Reads what was cached under a key, or null. The key is normally the hash of the chunk text and the settings.</summary>
    public abstract ValueTask<string?> GetCachedAsync(ContentHash key, CancellationToken cancellationToken);

    /// <summary>Caches a value under a key, so that unchanged content is not sent to a model twice.</summary>
    public abstract ValueTask SetCachedAsync(ContentHash key, string value, CancellationToken cancellationToken);

    /// <summary>
    /// The instructions of the skills the enricher works by (L06, section 5; C4.6), by the name of the prompt each takes the
    /// place of, such as <c>prompt</c> or <c>documentPrompt</c>. A dataset's own prompt comes before them; the enricher's own
    /// text after them, for a run with no skill library.
    /// </summary>
    public virtual IReadOnlyDictionary<string, string> Instructions { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>Adds fields to chunks: keywords, questions, tags, summaries.</summary>
public interface IChunkEnricher
{
    /// <summary>What the enricher is.</summary>
    EnricherDescriptor Descriptor { get; }

    /// <summary>Enriches a batch of chunks in place, by writing to their fields.</summary>
    Task EnrichAsync(EnrichmentContext context, IReadOnlyList<Chunk> batch, CancellationToken cancellationToken);
}

/// <summary>What a compiler works over.</summary>
public enum CompilationScope
{
    /// <summary>One document at a time.</summary>
    Document = 0,

    /// <summary>A whole dataset.</summary>
    Dataset = 1,
}

/// <summary>What a knowledge compiler is.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CompilerDescriptor
{
    /// <summary>The id of the compiler.</summary>
    public required string Id { get; init; }

    /// <summary>The name shown to users.</summary>
    public required string DisplayName { get; init; }

    /// <summary>The kind of artifact it writes, for example <c>summary</c> or <c>wiki</c>.</summary>
    public required string ArtifactKind { get; init; }

    /// <summary>What it works over.</summary>
    public CompilationScope Scope { get; init; } = CompilationScope.Document;

    /// <summary>The schema of its settings.</summary>
    public JsonSchemaDocument OptionsSchema { get; init; } = JsonSchemaDocument.Empty;
}

/// <summary>A relation between two artifacts a compiler wrote, such as one entity's to another.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CompiledEdge
{
    /// <summary>The key of the artifact the relation goes from.</summary>
    public required string From { get; init; }

    /// <summary>The key of the artifact the relation goes to.</summary>
    public required string To { get; init; }

    /// <summary>What the relation is, for example <c>works_for</c>.</summary>
    public required string Relation { get; init; }

    /// <summary>How strong it is: how often it was found, for example.</summary>
    public double Weight { get; init; } = 1;

    /// <summary>The chunks it was found in.</summary>
    public IReadOnlyList<string> SourceChunkIds { get; init; } = [];
}

/// <summary>Something a compiler made from chunks: a summary, a wiki page, a claim.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CompiledArtifact
{
    /// <summary>A key that is stable across runs, so that compiling again replaces the artifact.</summary>
    public required string Key { get; init; }

    /// <summary>The title.</summary>
    public required string Title { get; init; }

    /// <summary>The body.</summary>
    public required string Body { get; init; }

    /// <summary>The chunks it was made from, so that it can be cited and refreshed when they change.</summary>
    public IReadOnlyList<string> SourceChunkIds { get; init; } = [];

    /// <summary>Further fields.</summary>
    public IReadOnlyDictionary<string, string> Fields { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// True for a stored artifact a person edited, as <see cref="CompilationContext.ReadArtifactsAsync"/> gives it: the
    /// store keeps the edit unless a regeneration was asked for, so a compiler need not write it again. Ignored on writing.
    /// </summary>
    public bool Manual { get; init; }
}

/// <summary>
/// What the platform hands a compiler: what to compile, the model resolved for it, a reader for chunks, a
/// writer for artifacts and a cache keyed by content. A compiler never reaches a store itself.
/// </summary>
public abstract class CompilationContext
{
    /// <summary>
    /// Runs an extraction template over chunks for the compiler (L06, section 1; C4.8): the graph compiler's map step runs
    /// <c>builtin/entities-and-relations</c>, the timeline compiler <c>builtin/timeline-events</c>. Null where the host gives
    /// no extraction service, and the compiler then asks its own prompt.
    /// </summary>
    public virtual ICompilerExtraction? Extraction => null;

    /// <summary>The workspace.</summary>
    public abstract WorkspaceId Workspace { get; }

    /// <summary>The dataset.</summary>
    public abstract DatasetId Dataset { get; }

    /// <summary>The document, or null when the compiler works over the whole dataset.</summary>
    public abstract DocumentId? Document { get; }

    /// <summary>The settings of the compiler, as its schema describes them.</summary>
    public abstract JsonElement? Settings { get; }

    /// <summary>The chat model resolved for the compiler, when it asked for one.</summary>
    public abstract IChatClient? ChatModel { get; }

    /// <summary>
    /// The dataset's embedding model, for a compiler that groups or de-duplicates by meaning; null when the dataset's
    /// model cannot be reached.
    /// </summary>
    public virtual IEmbeddingGenerator<string, Embedding<float>>? EmbeddingModel => null;

    /// <summary>Where to report progress.</summary>
    public abstract IProgress<StageProgress> Progress { get; }

    /// <summary>Reads the chunks in scope, in reading order.</summary>
    public abstract IAsyncEnumerable<Chunk> ReadChunksAsync(CancellationToken cancellationToken);

    /// <summary>Writes an artifact, replacing the one with the same key.</summary>
    public abstract Task WriteArtifactAsync(CompiledArtifact artifact, CancellationToken cancellationToken);

    /// <summary>
    /// What a dataset-scope compilation is asked to take in (design document 05, section 13.1): the documents added or
    /// changed, whose chunks <see cref="ReadChunksAsync"/> reads, and those removed, whose contributions go; null for a
    /// document-scope compilation.
    /// </summary>
    public virtual CompilationPlan? Plan => null;

    /// <summary>Removes the artifact with the key, if there is one; a manual one is kept unless a regeneration was asked for.</summary>
    public virtual Task DeleteArtifactAsync(string key, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// The artifacts of this compilation's kind as they are stored: the dataset's at the dataset scope, the document's at the
    /// document scope. A compiler that merges, such as the graph, reads what earlier compilations wrote.
    /// </summary>
    public virtual IAsyncEnumerable<CompiledArtifact> ReadArtifactsAsync(CancellationToken cancellationToken) => AsyncEnumerable.Empty<CompiledArtifact>();

    /// <summary>
    /// Stages an edge between two artifacts of this compilation, by their keys. The edges a compilation writes replace
    /// those of its kind, so a compiler that writes edges writes all of them.
    /// </summary>
    public virtual Task WriteEdgeAsync(CompiledEdge edge, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Reads what was cached under a key, or null.</summary>
    public abstract ValueTask<string?> GetCachedAsync(ContentHash key, CancellationToken cancellationToken);

    /// <summary>Caches a value under a key.</summary>
    public abstract ValueTask SetCachedAsync(ContentHash key, string value, CancellationToken cancellationToken);
}

/// <summary>The documents a dataset-scope compilation takes in.</summary>
/// <param name="Changed">The documents added or changed since the last compilation.</param>
/// <param name="Removed">The documents removed since.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CompilationPlan(IReadOnlyList<DocumentId> Changed, IReadOnlyList<DocumentId> Removed)
{
    /// <summary>True when a regeneration was asked for: manual artifacts are replaced too.</summary>
    public bool Regenerate { get; init; }
}

/// <summary>What a compilation did.</summary>
/// <param name="ArtifactsWritten">Artifacts that were created or replaced.</param>
/// <param name="ArtifactsUnchanged">Artifacts that were already up to date.</param>
/// <param name="Warnings">What could not be done fully.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CompilationOutcome(int ArtifactsWritten, int ArtifactsUnchanged = 0, IReadOnlyList<StageWarning>? Warnings = null);

/// <summary>Compiles chunks into knowledge artifacts.</summary>
public interface IKnowledgeCompiler
{
    /// <summary>What the compiler is.</summary>
    CompilerDescriptor Descriptor { get; }

    /// <summary>Compiles what the context puts in scope.</summary>
    Task<CompilationOutcome> CompileAsync(CompilationContext context, CancellationToken cancellationToken);
}

/// <summary>What a text analyser is.</summary>
/// <param name="Id">The id of the analyser.</param>
/// <param name="Languages">The languages it analyses, as ISO 639 codes. Empty means any.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record AnalyzerDescriptor(string Id, IReadOnlyList<string> Languages);

/// <summary>What text is analysed for.</summary>
public enum AnalysisMode
{
    /// <summary>For the index: every token of the text.</summary>
    Index = 0,

    /// <summary>For a query: tokens with weights, without stop words.</summary>
    Query = 1,

    /// <summary>Fine-grained: compound tokens are split further, which raises recall.</summary>
    Fine = 2,
}

/// <summary>A token an analyser produced.</summary>
/// <param name="Text">The normalised token.</param>
/// <param name="Start">Where it starts in the text that was analysed.</param>
/// <param name="Length">How many characters of that text it covers.</param>
/// <param name="Weight">How much it counts, where 1 is normal.</param>
public readonly record struct AnalyzedToken(string Text, int Start, int Length, double Weight = 1.0);

/// <summary>Turns text into tokens, for a store that does not analyse language itself and for query analysis.</summary>
public interface ITextAnalyzer
{
    /// <summary>What the analyser is.</summary>
    AnalyzerDescriptor Descriptor { get; }

    /// <summary>Analyses text.</summary>
    IReadOnlyList<AnalyzedToken> Analyze(ReadOnlySpan<char> text, AnalysisMode mode);

    /// <summary>
    /// The analyser bound to a language, for an analyser that serves several: its stop words and stemming. An
    /// analyser of one language returns itself.
    /// </summary>
    /// <param name="language">An ISO 639 code such as <c>de</c> or <c>pt-BR</c>; <c>auto</c> or null to detect the language of each text.</param>
    ITextAnalyzer ForLanguage(string? language) => this;
}

/// <summary>Runs an extraction template over chunks, for a compiler (C4.8).</summary>
public interface ICompilerExtraction
{
    /// <summary>The items the template gives for the chunks, or null when it cannot run.</summary>
    /// <param name="template">The extraction template's reference.</param>
    /// <param name="chunks">The chunks, in order.</param>
    /// <param name="placeholders">The values of the skill's placeholders, such as <c>entities</c>.</param>
    /// <param name="ontology">An ontology template's reference to classify by, such as the graph compiler's <c>ontology</c> option; null for the template's own.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    Task<IReadOnlyList<CompilerExtractionItem>?> ExtractAsync(string template, IReadOnlyList<Chunk> chunks, IReadOnlyDictionary<string, string> placeholders, string? ontology, CancellationToken cancellationToken);
}

/// <summary>An item an extraction gave a compiler, with the chunks it came from.</summary>
/// <param name="Value">The item.</param>
/// <param name="Sources">The identifiers of the chunks.</param>
public sealed record CompilerExtractionItem(JsonElement Value, IReadOnlyList<string> Sources);
