using Microsoft.Extensions.DataIngestion;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Storage;
using PrismRag.Plugins.Parsing.MarkItDown;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(MarkItDownPlugin))]

namespace PrismRag.Plugins.Parsing.MarkItDown;

/// <summary>
/// The MarkItDown reader of <c>Microsoft.Extensions.DataIngestion</c> as a parser: through the <c>markitdown</c> program
/// (<c>ExecutablePath</c>) or a MarkItDown MCP server (<c>McpEndpoint</c>); without either it is listed as unavailable.
/// </summary>
public sealed class MarkItDownPlugin() : PrismRagPluginBase(PluginId, "MarkItDown reader", PortId.DocumentParser)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "parsing.markitdown";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(MarkItDownOptions);

    /// <inheritdoc />
    protected override PluginStability Stability => PluginStability.Preview;

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddDocumentParser<MarkItDownParser>();
    }
}

/// <summary>
/// MarkItDown as a parser: the reader of the program or of the MCP server the settings name (the server when both are);
/// with neither it is listed as unavailable, and reads nothing.
/// </summary>
public sealed class MarkItDownParser(MarkItDownOptions options, IBlobStore blobs) : IDocumentParser, IParserAvailability
{
    private readonly IngestionReaderAdapter _adapter = new(Reader(options), blobs, options.Formats);

    /// <inheritdoc />
    public ParserDescriptor Descriptor => _adapter.Descriptor;

    /// <inheritdoc />
    public ParserAvailability Availability => Configured(options)
        ? ParserAvailability.Available
        : new ParserAvailability(false, "Neither the program nor a server is configured: set ExecutablePath or McpEndpoint in the settings of the plugin.");

    /// <inheritdoc />
    public bool CanParse(SourceFileInfo file, ParserOptions options) => Availability.IsAvailable && _adapter.CanParse(file, options);

    /// <inheritdoc />
    public Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken) =>
        Availability.IsAvailable
            ? _adapter.ParseAsync(request, progress, cancellationToken)
            : throw new PermanentPortException(Availability.Reason!);

    private static bool Configured(MarkItDownOptions options) => options.McpEndpoint is not null || !string.IsNullOrWhiteSpace(options.ExecutablePath);

    private static IngestionDocumentReader Reader(MarkItDownOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.McpEndpoint is { } endpoint ? new MarkItDownMcpReader(endpoint, null)
            : string.IsNullOrWhiteSpace(options.ExecutablePath) ? new Unconfigured()
            : new MarkItDownReader(new FileInfo(options.ExecutablePath), options.ExtractImages);
    }

    // Stands in for the reader until one is configured; the parser never calls it.
    private sealed class Unconfigured : IngestionDocumentReader
    {
        public override Task<IngestionDocument> ReadAsync(Stream source, string identifier, string mediaType, CancellationToken cancellationToken = default) =>
            throw new PermanentPortException("MarkItDown is not configured.");
    }
}
