using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.ParserHosting;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>The settings of URL import (FR-ING-001).</summary>
internal sealed class UrlImportOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Knowledge:UrlImport";

    /// <summary>How long a fetch may take, from the request to the last byte.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The most redirects a fetch follows; each lands on an address the guard checks.</summary>
    public int MaxRedirects { get; set; } = 5;

    /// <summary>Whether private addresses may be fetched; off, as an import must not reach the deployment's own network.</summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Hosts that may be fetched although they resolve to a private address.</summary>
    public IList<string> AllowedHosts { get; } = [];
}

/// <summary>
/// Imports a URL as a file (FR-ING-001): fetched through the SSRF-guarded client (design document 07, threat T4), every
/// connection, redirects included, to an address the guard allows; the response within the upload limits of size and
/// type, stored content-addressed like an upload, kept as a file, and linked to the datasets named.
/// </summary>
internal sealed class UrlImporter(KnowledgeDbContext context, IHttpClientFactory clients, ContentStore store, FileManager files, IKnowledgeContext workspace, IOptions<UploadOptions> uploads, IOptions<UrlImportOptions> options, TimeProvider timeProvider)
{
    /// <summary>The longest URL.</summary>
    public const int MaximumUrlLength = 2048;

    /// <summary>The name of the guarded client.</summary>
    public const string ClientName = "knowledge.url-import";

    private static Error Refused(string message) => Error.Unprocessable(FileErrorCodes.ImportRefused, message);

    private static Error Failed(string message) => Error.DependencyFailed(FileErrorCodes.ImportFailed, message);

    public async Task<Result<ImportUrlResponse>> ImportAsync(ImportUrlRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Url is not { IsAbsoluteUri: true } url || url.OriginalString.Length > MaximumUrlLength || url.Scheme is not ("http" or "https") || url.UserInfo.Length > 0)
        {
            return new ValidationError([new("url", "Give an http or https URL of at most 2,048 characters, without a user name or password.")], FileErrorCodes.Invalid);
        }

        if (request.FolderId is { } folderId && !await context.Folders.AnyAsync(folder => folder.Id == folderId, cancellationToken).ConfigureAwait(false))
        {
            return FileManager.FolderNotFound;
        }

        var limits = uploads.Value;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Value.Timeout);
        var written = new List<BlobKey>();
        try
        {
            using var response = await clients.CreateClient(ClientName).GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return Failed($"{url.Host} answered {(int)response.StatusCode} {response.ReasonPhrase}.");
            }

            if (response.Content.Headers.ContentLength is > 0 and var length && length > limits.MaxFileBytes)
            {
                return Error.PayloadTooLarge(DocumentErrorCodes.TooLarge, $"The URL's content has {length} bytes, more than the {limits.MaxFileBytes} the deployment accepts.");
            }

            var name = NameOf(response, url);
            var content = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using (content.ConfigureAwait(false))
            {
                var ids = new IdFactory(timeProvider);
                var stored = await store.StoreAsync(workspace.Current!.Value, new UploadedFile(name, content), limits, ids, written, null, "import", timeout.Token).ConfigureAwait(false);
                if (stored.IsFailure)
                {
                    return stored.Error.Code == DocumentErrorCodes.TypeNotAllowed ? Refused($"The URL's content, {response.Content.Headers.ContentType?.MediaType ?? "of no type"}, is not a type of file the deployment accepts.") : stored.Error;
                }

                var file = await files.KeepAsync(request.FolderId, stored.Value, name, "url", url.ToString(), cancellationToken).ConfigureAwait(false);
                if (file.IsFailure)
                {
                    return file.Error;
                }

                var failures = new List<ItemFailure>();
                var documents = request.DatasetIds is { Count: > 0 } datasets ? await files.LinkAsync([file.Value], datasets, request.AutoParse, failures, cancellationToken).ConfigureAwait(false) : [];
                if (failures.Count > 0)
                {
                    var first = failures[0];
                    return first.Code == PermissionErrorCodes.Forbidden ? Error.Forbidden(first.Code, first.Message) : Error.NotFound(first.Code, first.Message);
                }

                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                written.Clear();
                var dto = await files.GetFileAsync(file.Value.Id, cancellationToken).ConfigureAwait(false);
                return new ImportUrlResponse(dto.Value, [.. documents.Select(Documents.ToDto)]);
            }
        }
        catch (Exception exception) when (Guarded(exception))
        {
            return Refused($"{url.Host} resolves to a private, loopback or link-local address, which an import may not reach.");
        }
        catch (BadHttpRequestException failure) when (failure.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Error.PayloadTooLarge(DocumentErrorCodes.TooLarge, $"The URL's content is larger than the {limits.MaxFileBytes} bytes the deployment accepts, so the fetch was stopped.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed($"{url.Host} did not answer within {options.Value.Timeout.TotalSeconds:0} seconds.");
        }
        catch (HttpRequestException failure)
        {
            return Failed($"{url.Host} could not be fetched: {failure.Message}");
        }
        finally
        {
            foreach (var key in written)
            {
                await files.DeleteBlobAsync(key, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    // A refusal of the guard, whether the handler passes it on as it is or wrapped in a request failure.
    private static bool Guarded(Exception exception) => exception is PermanentPortException || exception.InnerException is PermanentPortException;

    /// <summary>
    /// The name of the imported file: the one the response gives, or the URL's last segment, or its host; with the
    /// extension of its media type when it has none.
    /// </summary>
    public static string NameOf(HttpResponseMessage response, Uri url)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(url);
        var disposition = response.Content.Headers.ContentDisposition;
        var name = (disposition?.FileNameStar ?? disposition?.FileName)?.Trim('"', ' ');
        if (string.IsNullOrWhiteSpace(name))
        {
            var segment = WebUtility.UrlDecode(url.Segments.LastOrDefault()?.Trim('/') ?? string.Empty);
            name = segment.Length > 0 ? segment : url.Host;
        }

        name = string.Concat(FileNames.WithoutPath(name).Where(character => !char.IsControl(character)));
        if (name.Length == 0)
        {
            name = url.Host;
        }

        if (Path.GetExtension(name).Length == 0 && ExtensionOf(response.Content.Headers.ContentType) is { } extension)
        {
            name += extension;
        }

        return name.Length > ItemNames.MaximumLength ? name[..ItemNames.MaximumLength] : name;
    }

    private static string? ExtensionOf(MediaTypeHeaderValue? type) => type?.MediaType?.ToUpperInvariant() switch
    {
        "TEXT/HTML" or "APPLICATION/XHTML+XML" => ".html",
        "APPLICATION/PDF" => ".pdf",
        "TEXT/PLAIN" => ".txt",
        "TEXT/MARKDOWN" => ".md",
        "TEXT/CSV" => ".csv",
        "APPLICATION/JSON" => ".json",
        "APPLICATION/XML" or "TEXT/XML" => ".xml",
        "IMAGE/PNG" => ".png",
        "IMAGE/JPEG" => ".jpg",
        _ => null,
    };
}

/// <summary>A preview of a file (FR-FILE-007): its content as it is, or a page converted from it.</summary>
/// <param name="Key">Where the preview is.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="Converted">Whether it is a page converted from the file, which is served with a policy that runs nothing.</param>
internal sealed record Preview(BlobKey Key, string MediaType, bool Converted);

/// <summary>
/// Previews of files (FR-FILE-007): a PDF, an image, text, Markdown, audio or video is shown as it is; HTML, whose own
/// markup is never served, and Office, e-book and mail files are converted once to a page of their parsed blocks, every
/// text escaped, and kept by the content's SHA-256 so that a second preview converts nothing.
/// </summary>
internal sealed class PreviewRenderer(IEnumerable<IDocumentParser> parsers, IBlobStore blobs, ParserExecution? execution = null)
{
    /// <summary>The largest file a preview converts.</summary>
    public const long MaximumConvertedBytes = 64L * 1024 * 1024;

    /// <summary>How a file of a media type is previewed: <c>original</c>, <c>converted</c>, or none.</summary>
    public static string? KindOf(string mediaType)
    {
        ArgumentNullException.ThrowIfNull(mediaType);
        var type = mediaType.Split(';')[0].Trim().ToUpperInvariant();
        return type switch
        {
            "APPLICATION/PDF" or "TEXT/PLAIN" or "TEXT/MARKDOWN" or "TEXT/CSV" or "APPLICATION/JSON" => "original",
            _ when type.StartsWith("IMAGE/", StringComparison.Ordinal) && type != "IMAGE/SVG+XML" => "original",
            _ when type.StartsWith("AUDIO/", StringComparison.Ordinal) || type.StartsWith("VIDEO/", StringComparison.Ordinal) => "original",
            "TEXT/HTML" or "APPLICATION/XHTML+XML" or "IMAGE/SVG+XML" or "APPLICATION/XML" or "TEXT/XML" or "MESSAGE/RFC822" or "APPLICATION/VND.MS-OUTLOOK" or "APPLICATION/EPUB+ZIP" or "APPLICATION/RTF" => "converted",
            _ when type.StartsWith("APPLICATION/VND.OPENXMLFORMATS-OFFICEDOCUMENT.", StringComparison.Ordinal) || type.StartsWith("APPLICATION/VND.OASIS.OPENDOCUMENT.", StringComparison.Ordinal) || type.StartsWith("APPLICATION/VND.MS-", StringComparison.Ordinal) || type == "APPLICATION/MSWORD" => "converted",
            _ => null,
        };
    }

    /// <summary>The preview of a file's content.</summary>
    public async Task<Result<Preview>> PreviewAsync(FileContent content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        switch (KindOf(content.MediaType))
        {
            case "original":
                return new Preview(content.Key, content.MediaType, false);
            case null:
                return Error.Unprocessable(FileErrorCodes.NoPreview, $"A file of the type {content.MediaType} has no preview; download it instead.");
        }

        var key = BlobKey.Preview(content.Workspace, content.Sha256, "html");
        if (await blobs.HeadAsync(key, cancellationToken).ConfigureAwait(false) is not null)
        {
            return new Preview(key, "text/html; charset=utf-8", true);
        }

        if (content.Length > MaximumConvertedBytes)
        {
            return Error.Unprocessable(FileErrorCodes.NoPreview, "The file is too large to convert for a preview; download it instead.");
        }

        var file = new SourceFileInfo(content.FileName, string.Concat(Path.GetExtension(content.FileName).TrimStart('.').Select(char.ToLowerInvariant)), content.Length, content.MediaType);
        var options = new ParserOptions();
        if (parsers.FirstOrDefault(candidate => candidate.CanParse(file, options)) is not { } found)
        {
            return Error.Unprocessable(FileErrorCodes.NoPreview, $"No parser of this deployment reads {content.FileName}, so it has no preview.");
        }

        var parser = execution?.For(found) ?? found;
        ParsedDocument parsed;
        try
        {
            using var buffer = new MemoryStream();
            var source = await blobs.OpenReadAsync(content.Key, null, cancellationToken).ConfigureAwait(false);
            await using (source.ConfigureAwait(false))
            {
                await source.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            }

            buffer.Position = 0;
            parsed = await parser.ParseAsync(new ParseRequest { Workspace = content.Workspace, Document = DocumentId.New(), File = file, Content = buffer, Options = options }, new Progress<StageProgress>(), cancellationToken).ConfigureAwait(false);
        }
        catch (PortException exception)
        {
            return Error.Unprocessable(FileErrorCodes.NoPreview, $"The file could not be converted for a preview: {exception.Message}");
        }

        using var page = new MemoryStream(Encoding.UTF8.GetBytes(Render(parsed, content.FileName)));
        await blobs.PutAsync(key, page, new BlobPutOptions { ContentType = "text/html; charset=utf-8" }, cancellationToken).ConfigureAwait(false);
        return new Preview(key, "text/html; charset=utf-8", true);
    }

    /// <summary>A page of a parsed document's blocks, every text escaped, with no script, link or image of its own.</summary>
    public static string Render(ParsedDocument document, string title)
    {
        ArgumentNullException.ThrowIfNull(document);
        static string E(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>").Append(E(document.Info.Title ?? title)).Append("</title>")
            .Append("<style>body{font-family:system-ui,sans-serif;max-width:52rem;margin:1rem auto;padding:0 1rem;line-height:1.5}table{border-collapse:collapse}td,th{border:1px solid #999;padding:.25rem .5rem}pre{background:#f4f4f4;padding:.5rem;overflow:auto}</style></head><body>");
        foreach (var block in document.Blocks.OrderBy(block => block.Order))
        {
            switch (block)
            {
                case HeadingBlock heading:
                    var level = Math.Clamp(heading.Level, 1, 6);
                    html.Append("<h").Append(level).Append('>').Append(E(heading.Text)).Append("</h").Append(level).Append('>');
                    break;
                case ListItemBlock item:
                    html.Append("<ul><li>").Append(E(item.Text)).Append("</li></ul>");
                    break;
                case TableBlock table:
                    html.Append("<table>");
                    if (table.Caption is { Length: > 0 } caption)
                    {
                        html.Append("<caption>").Append(E(caption)).Append("</caption>");
                    }

                    foreach (var row in table.Cells.GroupBy(cell => cell.Row).OrderBy(row => row.Key))
                    {
                        html.Append("<tr>");
                        foreach (var cell in row.OrderBy(cell => cell.Column))
                        {
                            var tag = cell.IsHeader ? "th" : "td";
                            html.Append('<').Append(tag).Append('>').Append(E(cell.Text)).Append("</").Append(tag).Append('>');
                        }

                        html.Append("</tr>");
                    }

                    html.Append("</table>");
                    break;
                case FigureBlock figure:
                    html.Append("<figure><figcaption>").Append(E(string.Join(" — ", new[] { figure.Caption, figure.Description, figure.OcrText }.Where(part => !string.IsNullOrWhiteSpace(part))))).Append("</figcaption></figure>");
                    break;
                case CodeBlock code:
                    html.Append("<pre><code>").Append(E(code.Text)).Append("</code></pre>");
                    break;
                case FormulaBlock formula:
                    html.Append("<pre>").Append(E(formula.Text ?? formula.Latex)).Append("</pre>");
                    break;
                case HeaderFooterBlock:
                    break;
                case MediaSegmentBlock segment:
                    html.Append("<p>").Append(E(segment.Speaker is { } speaker ? $"{speaker}: {segment.Text}" : segment.Text)).Append("</p>");
                    break;
                case RecordBlock record:
                    html.Append("<p>").Append(E(string.Join(", ", record.Fields.Select(field => $"{field.Key}: {field.Value}")))).Append("</p>");
                    break;
                case ParagraphBlock paragraph:
                    html.Append("<p>").Append(E(paragraph.Text)).Append("</p>");
                    break;
            }
        }

        return html.Append("</body></html>").ToString();
    }
}
