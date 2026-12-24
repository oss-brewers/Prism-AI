using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Storage;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// The content of an upload, stored (FR-FILE-002, 004): streamed to the blob store while it is hashed and sniffed, then
/// kept once per workspace under its SHA-256. Documents, files, imports and connectors store their content through it.
/// Before it is kept it is inspected for archive and image bombs and scanned by the deployment's content scanners
/// (WP-9.10, FR-FILE-008): what fails either never becomes available.
/// </summary>
internal sealed class ContentStore(KnowledgeDbContext context, IBlobStore blobs, UploadInspector inspector, ContentScanning scanning, TimeProvider timeProvider)
{
    /// <summary>The source of content a person uploaded to a dataset.</summary>
    public const string UploadSource = "upload";

    // Streams one file to a temporary key while hashing it, inspects and scans it there, then keeps it under its content's
    // key, or uses the blob of identical content the workspace has already.
    public async Task<Result<Blob>> StoreAsync(WorkspaceId workspaceId, UploadedFile file, UploadOptions limits, IdFactory ids, List<BlobKey> written, string? expectedSha256, string source, CancellationToken cancellationToken)
    {
        if (!limits.Allows(file.FileName))
        {
            return TypeNotAllowed(file.FileName);
        }

        var header = new byte[MediaTypeSniffer.HeaderLength];
        var headerLength = await file.Content.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        var mediaType = MediaTypeSniffer.Sniff(header.AsSpan(0, headerLength), file.FileName);
        if (mediaType is null)
        {
            return TypeNotAllowed(file.FileName);
        }

        var temporary = BlobKey.Temporary(workspaceId, ids.NewGuid().ToString("N"));
        written.Add(temporary);
        using var prefixed = new PrefixedStream(header, headerLength, file.Content);
        using var hashing = new HashingStream(prefixed, limits.MaxFileBytes);
        await blobs.PutAsync(temporary, hashing, new BlobPutOptions { ContentType = mediaType }, cancellationToken).ConfigureAwait(false);
        var hash = ContentHash.FromBytes(hashing.Hash());
        var sha256 = hash.ToHex();
        if (expectedSha256 is not null && !string.Equals(expectedSha256.Trim(), sha256, StringComparison.OrdinalIgnoreCase))
        {
            return new ValidationError([new("sha256", $"The parts compose content whose SHA-256 is {sha256}, not {expectedSha256}.")], UploadErrorCodes.HashMismatch);
        }

        // Nothing is available before it passed: the temporary blob goes with the request when it fails.
        var inspected = await inspector.InspectAsync(temporary, mediaType, file.FileName, limits, cancellationToken).ConfigureAwait(false);
        if (inspected.IsFailure)
        {
            return inspected.Error;
        }

        var scanned = await scanning.ScanAsync(temporary, new ScannedUpload(workspaceId, file.FileName, mediaType, sha256, hashing.BytesRead, source), cancellationToken).ConfigureAwait(false);
        if (scanned.IsFailure)
        {
            return scanned.Error;
        }

        var existing = context.Blobs.Local.FirstOrDefault(blob => blob.Sha256 == sha256)
            ?? await context.Blobs.FirstOrDefaultAsync(blob => blob.Sha256 == sha256, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            existing.AddReference();
            return existing;
        }

        var key = BlobKey.ContentAddressed(workspaceId, hash);
        await blobs.CopyAsync(temporary, key, cancellationToken).ConfigureAwait(false);
        written.Add(key);
        var blob = Blob.Create(ids.NewGuid(), workspaceId, sha256, hashing.BytesRead, mediaType, key.ToString(), timeProvider.GetUtcNow());
        context.Blobs.Add(blob);
        return blob;
    }

    public static ValidationError TypeNotAllowed(string fileName) =>
        new([new("files", $"{fileName} is not a type of file the deployment accepts, or its content is not what its name says.")], DocumentErrorCodes.TypeNotAllowed);
}
