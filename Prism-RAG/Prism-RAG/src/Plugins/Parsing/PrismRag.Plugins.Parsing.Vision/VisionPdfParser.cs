using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Plugins.Parsing.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;

namespace PrismRag.Plugins.Parsing.Vision;

/// <summary>
/// PDF through a vision model (design document 05, section 6.1; FR-PARSE-013): each page is rendered in the parser host
/// (<see cref="ParseRequest.Pages"/>), sent to the vision chat model (<see cref="ParseRequest.Models"/>, the setting
/// <c>model</c> or the workspace's default vision model) with a prompt to transcribe it as Markdown, and the Markdown read
/// into blocks as the Markdown parser reads a file, each placed on its page. At most <c>concurrency</c> pages are with the
/// model at once, a group of pages rendered and sent together; the gateway's background lane waits out its rate limit. A page the model refuses or fails is skipped with
/// a warning, and the rest are read.
/// </summary>
public sealed class VisionPdfParser : IDocumentParser
{
    /// <summary>The prompt a page is transcribed with, unless the setting <c>prompt</c> gives another.</summary>
    public const string DefaultPrompt =
        "Transcribe this page of a document as Markdown. Keep its headings as headings, its lists as lists and its tables as Markdown tables, in reading order. Leave out running headers, footers and page numbers. Describe a picture in one sentence in italics. Answer with the Markdown alone.";

    /// <summary>The code of the warning for a page that was not read.</summary>
    public const string PageSkipped = "parse.page-skipped";

    /// <summary>The largest file the parser reads.</summary>
    public const long MaximumBytes = 256L * 1024 * 1024;

    private const string Stage = "parse";

    // Answers that are a model's refusal rather than a transcription.
    private static readonly string[] _refusals = ["I can't", "I cannot", "I'm sorry", "I am unable", "I'm unable"];

    /// <inheritdoc />
    public ParserDescriptor Descriptor { get; } = new()
    {
        Id = "vision.pdf",
        DisplayName = "PDF (vision model)",
        Version = "1.0",
        Formats = ["pdf"],
        ProducesPositions = true,
        RequiredModels = ModelCapabilities.Vision,
        OptionsSchema = JsonSchemaDocument.Parse("""
            {"type":"object","properties":{
              "model":{"type":"string","description":"The vision model, as model@instance@provider; the workspace's default vision model when not set"},
              "prompt":{"type":"string"},
              "dpi":{"type":"integer","minimum":72,"maximum":300,"default":150},
              "concurrency":{"type":"integer","minimum":1,"maximum":16,"default":2}
            }}
            """),
    };

    /// <inheritdoc />
    public bool CanParse(SourceFileInfo file, ParserOptions options)
    {
        ArgumentNullException.ThrowIfNull(file);
        return string.Equals(file.Extension, "pdf", StringComparison.OrdinalIgnoreCase) && file.Length <= MaximumBytes;
    }

    /// <inheritdoc />
    public async Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        cancellationToken.ThrowIfCancellationRequested();
        var models = request.Models ?? throw new PermanentPortException("The vision parser asks a vision model, which the parser stage gives the parser; none was given.");
        var pages = request.Pages ?? throw new PermanentPortException("The vision parser reads rendered pages, which the parser stage gives the parser; none were given.");
        var settings = request.Options.Settings is { ValueKind: JsonValueKind.Object } given ? given : default;
        string? Text(string name) => settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        int Number(string name, int fallback) => settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : fallback;
        var prompt = Text("prompt") ?? DefaultPrompt;
        var dpi = Math.Clamp(Number("dpi", 150), 72, 300);
        var concurrency = Math.Clamp(Number("concurrency", 2), 1, 16);

        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            await request.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            bytes = buffer.ToArray();
        }

        var sizes = PageSizes(bytes);
        var wanted = Enumerable.Range(0, Math.Min(sizes.Count, request.Options.MaximumPages ?? int.MaxValue)).ToList();
        progress.Report(new StageProgress(Stage, 0.05, string.Create(CultureInfo.InvariantCulture, $"{wanted.Count} pages")));
        var client = await models.GetVisionChatClientAsync(Text("model"), cancellationToken).ConfigureAwait(false);
        var markdown = new string?[wanted.Count];
        var warnings = new List<StageWarning>();
        var done = 0;

        // A group of pages at a time: rendered together, then sent to the model together, at most `concurrency` at once.
        foreach (var group in wanted.Chunk(concurrency))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var images = await pages.RenderAsync(group, dpi, cancellationToken).ConfigureAwait(false);
            var answers = await Task.WhenAll(images.Select(image => TranscribeAsync(client, prompt, image, cancellationToken))).ConfigureAwait(false);
            for (var index = 0; index < images.Count; index++)
            {
                markdown[images[index].PageIndex] = answers[index].Markdown;
                if (answers[index].Warning is { } warning)
                {
                    warnings.Add(warning);
                }
            }

            done += group.Length;
            progress.Report(new StageProgress(Stage, 0.05 + (0.9 * done / wanted.Count), string.Create(CultureInfo.InvariantCulture, $"Page {done} of {wanted.Count}")));
        }

        var builder = new DocumentBuilder();
        var reader = new MarkdownParser();
        for (var page = 0; page < wanted.Count; page++)
        {
            if (markdown[page] is not { Length: > 0 } text)
            {
                continue;
            }

            var encoded = Encoding.UTF8.GetBytes(text);
            using var content = new MemoryStream(encoded, writable: false);
            var parsed = await reader.ParseAsync(request with { File = request.File with { Extension = "md", Length = encoded.Length }, Content = content }, new Progress<StageProgress>(_ => { }), cancellationToken).ConfigureAwait(false);
            var position = new Position(page, new BoundingBox(0, 0, sizes[page].Width, sizes[page].Height));
            foreach (var block in parsed.Blocks)
            {
                builder.Add(order => block with { Order = order, Position = position });
            }
        }

        progress.Report(new StageProgress(Stage, 1, "Parsed"));
        return new ParsedDocument
        {
            Info = new DocumentInfo { SourceFormat = "pdf", ParserId = Descriptor.Id, ParserVersion = Descriptor.Version, PageCount = sizes.Count },
            Blocks = builder.Blocks,
            Warnings = [.. warnings.OrderBy(warning => warning.PageIndex)],
        };
    }

    /// <summary>True when an answer is a refusal rather than a transcription.</summary>
    public static bool IsRefusal(string? answer) =>
        string.IsNullOrWhiteSpace(answer) || _refusals.Any(refusal => answer.TrimStart().StartsWith(refusal, StringComparison.OrdinalIgnoreCase));

    /// <summary>The Markdown of an answer, without the fence a model may wrap it in.</summary>
    public static string Unfence(string answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var text = answer.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var first = text.IndexOf('\n', StringComparison.Ordinal);
            var last = text.LastIndexOf("```", StringComparison.Ordinal);
            if (first > 0 && last > first)
            {
                return text[(first + 1)..last].Trim();
            }
        }

        return text;
    }

    private static List<(double Width, double Height)> PageSizes(byte[] bytes)
    {
        try
        {
            using var document = PdfDocument.Open(bytes);
            return [.. document.GetPages().Select(page => (page.Width, page.Height))];
        }
        catch (PdfDocumentEncryptedException exception)
        {
            throw new PermanentPortException("The PDF is protected by a password, so its pages cannot be rendered.", exception);
        }
        catch (Exception exception) when (exception is PdfDocumentFormatException or InvalidOperationException or ArgumentException)
        {
            throw new PermanentPortException($"The file is not a PDF that can be read: {exception.Message}", exception);
        }
    }

    private static async Task<(string? Markdown, StageWarning? Warning)> TranscribeAsync(IChatClient client, string prompt, PageImage page, CancellationToken cancellationToken)
    {
        try
        {
            var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, [new TextContent(prompt), new DataContent(page.Data, page.MediaType)])], cancellationToken: cancellationToken).ConfigureAwait(false);
            return IsRefusal(response.Text)
                ? (null, new StageWarning(PageSkipped, string.Create(CultureInfo.InvariantCulture, $"The vision model did not transcribe page {page.PageIndex + 1}: {response.Text?.Trim()}"), page.PageIndex))
                : (Unfence(response.Text!), null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return (null, new StageWarning(PageSkipped, string.Create(CultureInfo.InvariantCulture, $"The vision model failed on page {page.PageIndex + 1}: {exception.Message}"), page.PageIndex));
        }
    }
}
