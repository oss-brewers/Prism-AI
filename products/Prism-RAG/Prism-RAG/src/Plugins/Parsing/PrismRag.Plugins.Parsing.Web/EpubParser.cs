using System.Globalization;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Plugins.Parsing.Text;
using VersOne.Epub;

namespace PrismRag.Plugins.Parsing.Web;

/// <summary>
/// E-books (EPUB 2 and 3) through VersOne.Epub (design document 05, section 7; FR-PARSE-024): the content documents in
/// spine order, each through the HTML parser with its boilerplate kept, since a chapter is all content; the book's table
/// of contents becomes the outline, each entry pointing at the first block of the document it links to.
/// </summary>
public sealed class EpubParser : IDocumentParser
{
    /// <summary>The largest file the parser reads.</summary>
    public const long MaximumBytes = 256L * 1024 * 1024;

    private const string Stage = "parse";

    private static readonly JsonElement _keepEverything = JsonDocument.Parse("""{"removeBoilerplate":false}""").RootElement.Clone();

    private readonly HtmlParser _html = new();

    /// <inheritdoc />
    public ParserDescriptor Descriptor { get; } = new()
    {
        Id = "web.epub",
        DisplayName = "EPUB",
        Version = "1.0",
        Formats = ["epub"],
    };

    /// <inheritdoc />
    public bool CanParse(SourceFileInfo file, ParserOptions options)
    {
        ArgumentNullException.ThrowIfNull(file);
        return string.Equals(file.Extension, "epub", StringComparison.OrdinalIgnoreCase) && file.Length <= MaximumBytes;
    }

    /// <inheritdoc />
    public async Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        cancellationToken.ThrowIfCancellationRequested();
        using var buffer = new MemoryStream();
        await request.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        buffer.Position = 0;
        EpubBook book;
        try
        {
            book = await EpubReader.ReadBookAsync(buffer).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new PermanentPortException($"The file is not an EPUB book that can be read: {exception.Message}", exception);
        }

        progress.Report(new StageProgress(Stage, 0.1, "Read"));
        var builder = new DocumentBuilder();
        var starts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var chapters = book.ReadingOrder;
        for (var index = 0; index < chapters.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chapter = chapters[index];
            starts.TryAdd(chapter.Key, builder.Next);
            starts.TryAdd(chapter.FilePath, builder.Next);
            var bytes = Encoding.UTF8.GetBytes(chapter.Content ?? string.Empty);
            using var content = new MemoryStream(bytes, writable: false);
            var parsed = await _html.ParseAsync(
                request with
                {
                    File = new SourceFileInfo(chapter.Key, "html", bytes.Length, "application/xhtml+xml"),
                    Content = content,
                    Options = new ParserOptions { Settings = _keepEverything },
                },
                new Progress<StageProgress>(_ => { }),
                cancellationToken).ConfigureAwait(false);
            foreach (var block in parsed.Blocks)
            {
                builder.Add(order => block with { Order = order });
            }

            progress.Report(new StageProgress(Stage, 0.1 + (0.9 * (index + 1) / chapters.Count), string.Create(CultureInfo.InvariantCulture, $"Chapter {index + 1} of {chapters.Count}")));
        }

        var outline = new List<OutlineEntry>();
        Outline(book.Navigation ?? [], 1, starts, outline);
        progress.Report(new StageProgress(Stage, 1, "Parsed"));
        return new ParsedDocument
        {
            Info = new DocumentInfo
            {
                SourceFormat = "epub",
                ParserId = Descriptor.Id,
                ParserVersion = Descriptor.Version,
                Title = string.IsNullOrWhiteSpace(book.Title) ? null : book.Title.Trim(),
                Author = string.IsNullOrWhiteSpace(book.Author) ? null : book.Author.Trim(),
            },
            Blocks = builder.Blocks,
            Outline = outline,
        };
    }

    private static void Outline(IEnumerable<EpubNavigationItem> items, int level, Dictionary<string, int> starts, List<OutlineEntry> outline)
    {
        foreach (var item in items)
        {
            int? order = item.Link?.ContentFilePath is { } path && starts.TryGetValue(path, out var start) ? start : null;
            if (!string.IsNullOrWhiteSpace(item.Title))
            {
                outline.Add(new OutlineEntry(level, item.Title.Trim(), BlockOrder: order));
            }

            Outline(item.NestedItems, level + 1, starts, outline);
        }
    }
}
