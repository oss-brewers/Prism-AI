using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>An image of a document or its thumbnail, ready to stream: its blob, media type, and an entity tag.</summary>
/// <param name="Key">The blob.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="ETag">An entity tag that changes with the content.</param>
internal sealed record DocumentImageContent(BlobKey Key, string MediaType, string ETag);

/// <summary>
/// An image of a document, by the id the parsed document gives it (a chunk's <c>imageId</c>). The dataset is the route's;
/// or, for an embed token, any of <paramref name="Datasets"/>, the datasets of the resource it opens.
/// </summary>
internal sealed record GetDocumentImageQuery(DatasetId? Dataset, DocumentId Document, string ImageId, IReadOnlyCollection<DatasetId>? Datasets = null) : IQuery<DocumentImageContent>;

/// <summary>The thumbnail of a document, or the document's name and type for a placeholder when it has none.</summary>
internal sealed record GetDocumentThumbnailQuery(DatasetId Dataset, DocumentId Document) : IQuery<DocumentThumbnail>;

/// <summary>A document's thumbnail: its blob, or null with the file name for a placeholder.</summary>
internal sealed record DocumentThumbnail(BlobKey? Key, string FileName);

/// <summary>
/// What the image handlers share: the images of a generation's parsed document, read once and kept by its blob key. The
/// parsed result is read as the parser stage stores it (design document 05, section 1): Brotli over the SHA-256 of the
/// content and the content; plain JSON is read as it is.
/// </summary>
internal static class DocumentImageIndex
{
    private const int Capacity = 256;

    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, ImageAsset>> _byParsed = new(StringComparer.Ordinal);

    public static Error ImageNotFound { get; } = Error.NotFound(DocumentErrorCodes.NotFound, "There is no image with this id in the document.");

    private static byte[] Content(byte[] stored)
    {
        if (stored.Length > 0 && stored[0] == (byte)'{')
        {
            return stored;
        }

        using var input = new MemoryStream(stored, writable: false);
        using var brotli = new BrotliStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        brotli.CopyTo(output);
        var content = output.ToArray();
        return content.Length >= 32 ? content[32..] : throw new InvalidDataException("The parsed result of the document is damaged.");
    }

    public static async Task<IReadOnlyDictionary<string, ImageAsset>> ImagesAsync(IBlobStore blobs, string parsedKey, CancellationToken cancellationToken)
    {
        if (_byParsed.TryGetValue(parsedKey, out var known))
        {
            return known;
        }

        var stream = await blobs.OpenReadAsync(BlobKey.Parse(parsedKey), null, cancellationToken).ConfigureAwait(false);
        ParsedDocument parsed;
        await using (stream.ConfigureAwait(false))
        {
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
            parsed = ParsedDocumentSerializer.Deserialize(Content(copy.ToArray()));
        }

        // A parsed result never changes under its key; the index is bounded, and starts again when full.
        if (_byParsed.Count >= Capacity)
        {
            _byParsed.Clear();
        }

        var images = parsed.Images.GroupBy(image => image.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        _byParsed[parsedKey] = images;
        return images;
    }
}

internal sealed class GetDocumentImageHandler(KnowledgeDbContext context, IBlobStore blobs) : IQueryHandler<GetDocumentImageQuery, DocumentImageContent>
{
    public async Task<Result<DocumentImageContent>> HandleAsync(GetDocumentImageQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var documents = context.Documents.Where(document => document.Id == query.Document);
        documents = query.Dataset is { } dataset
            ? documents.Where(document => document.DatasetId == dataset)
            : documents.Where(document => (query.Datasets ?? Array.Empty<DatasetId>()).Contains(document.DatasetId));
        var found = await documents.Select(document => new { document.Id, document.ActiveGeneration }).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            return Documents.NotFound;
        }

        var results = await context.DocumentGenerations
            .Where(generation => generation.DocumentId == found.Id && generation.Generation == found.ActiveGeneration)
            .Select(generation => generation.StageResults)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var parsedKey = results?.FirstOrDefault(key => key.EndsWith("/parsed.json", StringComparison.Ordinal));
        if (parsedKey is null)
        {
            return DocumentImageIndex.ImageNotFound;
        }

        var images = await DocumentImageIndex.ImagesAsync(blobs, parsedKey, cancellationToken).ConfigureAwait(false);
        return images.TryGetValue(query.ImageId, out var image)
            ? new DocumentImageContent(image.Key, image.MediaType, '"' + Path.GetFileNameWithoutExtension(image.Key.ToString()) + '"')
            : DocumentImageIndex.ImageNotFound;
    }
}

internal sealed class GetDocumentThumbnailHandler(KnowledgeDbContext context) : IQueryHandler<GetDocumentThumbnailQuery, DocumentThumbnail>
{
    public async Task<Result<DocumentThumbnail>> HandleAsync(GetDocumentThumbnailQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var found = await context.Documents
            .Where(document => document.Id == query.Document && document.DatasetId == query.Dataset)
            .Select(document => new { document.Name, document.ThumbnailBlob })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return found is null ? Documents.NotFound : new DocumentThumbnail(found.ThumbnailBlob is { } key ? BlobKey.Parse(key) : null, found.Name);
    }
}

/// <summary>
/// The placeholder of a document without a thumbnail (FR-PARSE-032): a page with the file's extension on it, so that a
/// list shows every document, those of formats without a renderer and those whose thumbnail is not made yet.
/// </summary>
internal static class ThumbnailPlaceholder
{
    public static string Svg(string fileName)
    {
        var extension = Path.GetExtension(fileName).TrimStart('.');
        var label = WebUtility.HtmlEncode(extension.Length is > 0 and <= 5 ? extension.ToUpperInvariant() : "FILE");
        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" width="192" height="256" viewBox="0 0 192 256" role="img" aria-label="{label} file">
              <path d="M16 8h112l48 48v192a8 8 0 0 1-8 8H16a8 8 0 0 1-8-8V16a8 8 0 0 1 8-8z" fill="#f4f5f7" stroke="#8a919c" stroke-width="4"/>
              <path d="M128 8v48h48" fill="none" stroke="#8a919c" stroke-width="4"/>
              <text x="96" y="160" font-family="sans-serif" font-size="36" font-weight="600" text-anchor="middle" fill="#4a505a">{label}</text>
            </svg>
            """;
    }
}
