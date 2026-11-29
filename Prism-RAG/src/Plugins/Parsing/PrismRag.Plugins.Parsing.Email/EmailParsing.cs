using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Storage;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Plugins.Parsing.Web;
using PrismRag.SharedKernel;

namespace PrismRag.Plugins.Parsing.Email;

/// <summary>A file attached to a message, or a message attached to it.</summary>
/// <param name="FileName">The name of the attachment; the parser for it is chosen by its extension.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="Content">Its bytes; empty for an attached message.</param>
/// <param name="IsInline">True for an image the body shows, which is kept as an image rather than parsed.</param>
/// <param name="Message">The attached message, when it is one.</param>
public sealed record EmailAttachment(string FileName, string MediaType, ReadOnlyMemory<byte> Content, bool IsInline = false, EmailMessage? Message = null);

/// <summary>A message, as both email formats read it.</summary>
public sealed record EmailMessage
{
    /// <summary>The subject.</summary>
    public string? Subject { get; init; }

    /// <summary>The sender.</summary>
    public string? From { get; init; }

    /// <summary>The recipients.</summary>
    public string? To { get; init; }

    /// <summary>The copied recipients.</summary>
    public string? Cc { get; init; }

    /// <summary>When it was sent.</summary>
    public DateTimeOffset? Date { get; init; }

    /// <summary>The HTML body, which is preferred.</summary>
    public string? HtmlBody { get; init; }

    /// <summary>The plain-text body.</summary>
    public string? TextBody { get; init; }

    /// <summary>The attachments, inline images included, in the order of the message.</summary>
    public IReadOnlyList<EmailAttachment> Attachments { get; init; } = [];
}

/// <summary>
/// What the email parsers share (design document 05, section 7; FR-PARSE-025): the subject as the heading; the sender, the
/// recipients, the copied recipients and the date as one paragraph of metadata; the HTML body through the HTML parser, or else
/// the plain one; inline images as images; and each attachment under a heading of its own, parsed by the first in-process
/// parser of its format. An attachment whose parser asks for isolation, or of a format no parser reads, is skipped with a
/// warning, as is anything below <see cref="MaximumDepth"/> messages within messages.
/// </summary>
/// <param name="services">Where the parsers of the attachments are found, when a message is parsed.</param>
/// <param name="blobs">Where the inline images go.</param>
public abstract class EmailParserBase(IServiceProvider services, IBlobStore blobs) : IDocumentParser
{
    /// <summary>The largest file the parser reads.</summary>
    public const long MaximumBytes = 128L * 1024 * 1024;

    /// <summary>How deep attachments are followed: an attachment of an attachment of an attachment, and no further.</summary>
    public const int MaximumDepth = 3;

    /// <summary>The code of the warning for an attachment that was not parsed.</summary>
    public const string AttachmentSkipped = "parse.attachment-skipped";

    private const string Stage = "parse";

    // How deep the message being parsed lies within others, across the parsers an attachment goes through.
    private static readonly AsyncLocal<int> _depth = new();

    private static readonly Dictionary<string, string> _imageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = "png",
        ["image/jpeg"] = "jpg",
        ["image/jpg"] = "jpg",
        ["image/gif"] = "gif",
        ["image/bmp"] = "bmp",
        ["image/webp"] = "webp",
        ["image/svg+xml"] = "svg",
    };

    /// <inheritdoc />
    public abstract ParserDescriptor Descriptor { get; }

    /// <inheritdoc />
    public bool CanParse(SourceFileInfo file, ParserOptions options)
    {
        ArgumentNullException.ThrowIfNull(file);
        return Descriptor.Formats.Contains(file.Extension, StringComparer.OrdinalIgnoreCase) && file.Length <= MaximumBytes;
    }

    /// <inheritdoc />
    public async Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        cancellationToken.ThrowIfCancellationRequested();
        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            await request.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            bytes = buffer.ToArray();
        }

        progress.Report(new StageProgress(Stage, 0.1, "Read"));
        var message = Read(bytes);
        var context = new Context(request, new DocumentBuilder(), [], [], cancellationToken);
        await MessageAsync(message, 1, context).ConfigureAwait(false);
        progress.Report(new StageProgress(Stage, 1, "Parsed"));
        return new ParsedDocument
        {
            Info = new DocumentInfo
            {
                SourceFormat = request.File.Extension,
                ParserId = Descriptor.Id,
                ParserVersion = Descriptor.Version,
                Title = string.IsNullOrWhiteSpace(message.Subject) ? null : message.Subject.Trim(),
                Author = string.IsNullOrWhiteSpace(message.From) ? null : message.From,
            },
            Blocks = context.Builder.Blocks,
            Images = context.Images,
            Warnings = context.Warnings,
        };
    }

    /// <summary>The paragraph of metadata: one line per header the message has.</summary>
    public static string Headers(EmailMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var text = new StringBuilder();
        void Line(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                text.Append(name).Append(": ").Append(value.Trim()).Append('\n');
            }
        }

        Line("From", message.From);
        Line("To", message.To);
        Line("Cc", message.Cc);
        Line("Date", message.Date?.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        return text.ToString().TrimEnd('\n');
    }

    /// <summary>Reads a message from its bytes.</summary>
    /// <exception cref="Abstractions.Errors.PermanentPortException">The bytes are not a message that can be read.</exception>
    protected abstract EmailMessage Read(byte[] content);

    private static string Extension(string fileName) => string.Concat(Path.GetExtension(fileName).TrimStart('.').Select(char.ToLowerInvariant));

    private static string ImageExtension(string mediaType) => _imageExtensions.GetValueOrDefault(mediaType.Trim(), "bin");

    private async Task MessageAsync(EmailMessage message, int level, Context context)
    {
        var builder = context.Builder;
        builder.Heading(level, string.IsNullOrWhiteSpace(message.Subject) ? "(no subject)" : message.Subject.Trim());
        builder.Paragraph(Headers(message));
        if (!string.IsNullOrWhiteSpace(message.HtmlBody))
        {
            await HtmlAsync(message.HtmlBody, context).ConfigureAwait(false);
        }
        else if (!string.IsNullOrWhiteSpace(message.TextBody))
        {
            foreach (var paragraph in message.TextBody.ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
            {
                builder.Paragraph(paragraph);
            }
        }

        foreach (var attachment in message.Attachments)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (attachment.IsInline && attachment.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                await ImageAsync(attachment, context).ConfigureAwait(false);
                continue;
            }

            builder.Heading(Math.Min(level + 1, 6), "Attachment: " + attachment.FileName);
            if (attachment.Message is { } attached)
            {
                if (_depth.Value + 1 >= MaximumDepth)
                {
                    context.Warnings.Add(new StageWarning(AttachmentSkipped, $"The attached message {attachment.FileName} lies deeper than {MaximumDepth} levels and was not read."));
                    continue;
                }

                _depth.Value++;
                try
                {
                    await MessageAsync(attached, Math.Min(level + 1, 6), context).ConfigureAwait(false);
                }
                finally
                {
                    _depth.Value--;
                }

                continue;
            }

            await AttachmentAsync(attachment, context).ConfigureAwait(false);
        }
    }

    private async Task AttachmentAsync(EmailAttachment attachment, Context context)
    {
        if (_depth.Value + 1 >= MaximumDepth)
        {
            context.Warnings.Add(new StageWarning(AttachmentSkipped, $"The attachment {attachment.FileName} lies deeper than {MaximumDepth} levels and was not read."));
            return;
        }

        var extension = Extension(attachment.FileName);
        var file = new SourceFileInfo(attachment.FileName, extension, attachment.Content.Length, attachment.MediaType);
        var options = new ParserOptions();
        var parsers = services.GetServices<IDocumentParser>().Where(parser => parser.Descriptor.Formats.Contains(extension, StringComparer.OrdinalIgnoreCase) && parser.CanParse(file, options)).ToList();
        var parser = parsers.FirstOrDefault(parser => parser.Descriptor.Isolation == IsolationMode.InProcess);
        if (parser is null)
        {
            context.Warnings.Add(new StageWarning(
                AttachmentSkipped,
                parsers.Count > 0
                    ? $"The attachment {attachment.FileName} needs a parser that runs in isolation, which is not used for attachments; it was not read."
                    : $"No parser reads the attachment {attachment.FileName}; it was not read."));
            return;
        }

        ParsedDocument parsed;
        _depth.Value++;
        try
        {
            using var content = new MemoryStream(attachment.Content.ToArray(), writable: false);
            parsed = await parser.ParseAsync(
                context.Request with { File = file, Content = content, Options = options },
                new Progress<StageProgress>(_ => { }),
                context.CancellationToken).ConfigureAwait(false);
        }
        catch (Abstractions.Errors.PermanentPortException exception)
        {
            context.Warnings.Add(new StageWarning(AttachmentSkipped, $"The attachment {attachment.FileName} cannot be read: {exception.Message}"));
            return;
        }
        finally
        {
            _depth.Value--;
        }

        Append(parsed, string.Create(CultureInfo.InvariantCulture, $"att{++context.Attachments}-"), context);
    }

    private static async Task HtmlAsync(string html, Context context)
    {
        var parser = new HtmlParser();
        var bytes = Encoding.UTF8.GetBytes(html);
        using var content = new MemoryStream(bytes, writable: false);
        var parsed = await parser.ParseAsync(
            context.Request with
            {
                File = new SourceFileInfo("body.html", "html", bytes.Length, "text/html"),
                Content = content,
                Options = new ParserOptions { Settings = JsonDocument.Parse("""{"removeBoilerplate":false}""").RootElement },
            },
            new Progress<StageProgress>(_ => { }),
            context.CancellationToken).ConfigureAwait(false);
        Append(parsed, prefix: null, context);
    }

    private async Task ImageAsync(EmailAttachment attachment, Context context)
    {
        var bytes = attachment.Content.ToArray();
        var id = string.Create(CultureInfo.InvariantCulture, $"img-{context.Images.Count + 1}");
        var key = BlobKey.DocumentImage(context.Request.Workspace, context.Request.Document, ContentHash.OfBytes(bytes).ToHex(), ImageExtension(attachment.MediaType));
        using (var content = new MemoryStream(bytes, writable: false))
        {
            await blobs.PutAsync(key, content, new BlobPutOptions { ContentType = attachment.MediaType }, context.CancellationToken).ConfigureAwait(false);
        }

        context.Images.Add(new ImageAsset(id, key, attachment.MediaType, 0, 0));
        context.Builder.Add(order => new FigureBlock(id, attachment.FileName) { Order = order });
    }

    // The blocks and images of a parsed part, numbered on from those before; an attachment's images keep their own ids
    // under a prefix, so that two attachments cannot share one.
    private static void Append(ParsedDocument parsed, string? prefix, Context context)
    {
        foreach (var block in parsed.Blocks)
        {
            var moved = prefix is not null && block is FigureBlock figure ? figure with { ImageId = prefix + figure.ImageId } : block;
            context.Builder.Add(order => moved with { Order = order, Position = null });
        }

        context.Images.AddRange(parsed.Images.Select(image => prefix is null ? image : image with { Id = prefix + image.Id }));
        context.Warnings.AddRange(parsed.Warnings);
    }

    private sealed record Context(ParseRequest Request, DocumentBuilder Builder, List<ImageAsset> Images, List<StageWarning> Warnings, CancellationToken CancellationToken)
    {
        public int Attachments { get; set; }
    }
}
