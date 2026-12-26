using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Access;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Security;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>What an upload meets when a content scanner cannot be reached, times out or fails.</summary>
internal enum ScanFailureMode
{
    /// <summary>The upload is refused with 503 <c>upload.scan_unavailable</c>: nothing unscanned is kept. The default.</summary>
    Closed = 0,

    /// <summary>The upload is kept unscanned, and a warning is logged and audited.</summary>
    Open = 1,
}

/// <summary>The content scanning of uploads (FR-FILE-008), under <c>Prism:Rag:Security:ContentScanning</c>; it applies once a scanner plugin is enabled.</summary>
internal sealed class ContentScanningOptions
{
    public const string Section = "Prism:Rag:Security:ContentScanning";

    /// <summary>What an upload meets when a scanner cannot be reached, times out or fails: <c>Closed</c> refuses it, <c>Open</c> keeps it unscanned.</summary>
    public ScanFailureMode FailureMode { get; set; } = ScanFailureMode.Closed;

    /// <summary>How long one scanner may take over one upload before it counts as failed.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How long a quarantined upload and its record are kept before the blob collector removes them.</summary>
    public TimeSpan QuarantineRetention { get; set; } = TimeSpan.FromDays(30);
}

/// <summary>What an upload is, for the scanners and its quarantine record.</summary>
/// <param name="Workspace">The workspace it goes to.</param>
/// <param name="FileName">Its name.</param>
/// <param name="MediaType">The media type the platform detected.</param>
/// <param name="Sha256">Its content's SHA-256.</param>
/// <param name="SizeBytes">Its size.</param>
/// <param name="Source">How it arrived: <c>upload</c>, <c>file</c>, <c>import</c> or <c>connector</c>.</param>
internal sealed record ScannedUpload(WorkspaceId Workspace, string FileName, string MediaType, string Sha256, long SizeBytes, string Source);

/// <summary>
/// Runs every content scanner the deployment enables over an upload before it becomes available (FR-FILE-008, WP-9.10):
/// after it is stored under a temporary key and before it is kept under its content's key, so that nothing flagged is ever
/// a document, a file or a parser's input. A flagged upload is moved to the workspace's quarantine, recorded, logged and
/// audited, and the request is refused with 422 <c>upload.quarantined</c>. A scanner that fails follows
/// <see cref="ContentScanningOptions.FailureMode"/>.
/// </summary>
internal sealed partial class ContentScanning(
    IEnumerable<IContentScanner> scanners,
    KnowledgeDbContext context,
    IBlobStore blobs,
    IKnowledgeContext workspace,
    IOptions<ContentScanningOptions> options,
    TimeProvider timeProvider,
    ILogger<ContentScanning> logger,
    IKnowledgeAuditSink? audit = null)
{
    private readonly IReadOnlyList<IContentScanner> _scanners = [.. scanners];

    /// <summary>Whether any scanner is enabled.</summary>
    public bool IsEnabled => _scanners.Count > 0;

    /// <summary>Scans the content stored under the key; a failure is the refusal of the upload.</summary>
    public async Task<Result> ScanAsync(BlobKey key, ScannedUpload upload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upload);
        var settings = options.Value;
        foreach (var scanner in _scanners)
        {
            var name = scanner.GetType().Name;
            ScanVerdict verdict;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(settings.Timeout);
                var content = await blobs.OpenReadAsync(key, null, timeout.Token).ConfigureAwait(false);
                await using (content.ConfigureAwait(false))
                {
                    verdict = await scanner.ScanAsync(content, new ScanContext(upload.FileName, upload.MediaType, upload.Workspace), timeout.Token).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && exception is not OutOfMemoryException)
            {
                if (settings.FailureMode == ScanFailureMode.Closed)
                {
                    LogRefusedUnscanned(logger, upload.FileName, name, exception);
                    return Error.DependencyFailed(UploadErrorCodes.ScanUnavailable, $"{upload.FileName} could not be scanned for malware, and the deployment keeps nothing unscanned; try again later.");
                }

                LogKeptUnscanned(logger, upload.FileName, name, exception);
                await AuditAsync("upload.scan_skipped", KnowledgeAuditRecord.Failure, upload, null, new Dictionary<string, string> { ["scanner"] = name, ["reason"] = exception.GetType().Name }, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (!verdict.IsClean)
            {
                return await QuarantineAsync(key, upload, verdict.Threat ?? "unnamed", verdict.Scanner ?? name, cancellationToken).ConfigureAwait(false);
            }
        }

        return Result.Success();
    }

    // Moves the content to the quarantine and records it at once, on its own: the request that brought it fails, and its
    // other changes are not saved, but the record stays.
    private async Task<Result> QuarantineAsync(BlobKey key, ScannedUpload upload, string threat, string scanner, CancellationToken cancellationToken)
    {
        var id = new IdFactory(timeProvider).NewGuid();
        var quarantine = BlobKey.Quarantine(upload.Workspace, id.ToString("N"));
        await blobs.CopyAsync(key, quarantine, cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        Guid? uploadedBy = workspace.User is { } user ? user.Value : null;
        var fileName = Truncate(upload.FileName, Document.MaximumNameLength);
        var threatName = Truncate(threat, QuarantinedUpload.MaximumThreatLength);
        var scannerName = Truncate(scanner, 100);
        await context.Database.ExecuteSqlAsync(
            $"INSERT INTO quarantined_uploads (id, workspace_id, file_name, media_type, sha256, size_bytes, threat, scanner, source, uploaded_by, storage_key, quarantined_at) VALUES ({id}, {upload.Workspace.Value}, {fileName}, {upload.MediaType}, {upload.Sha256}, {upload.SizeBytes}, {threatName}, {scannerName}, {upload.Source}, {uploadedBy}, {quarantine.ToString()}, {now})",
            cancellationToken).ConfigureAwait(false);
        LogQuarantined(logger, upload.FileName, threatName, scannerName, id);
        await AuditAsync("upload.quarantined", KnowledgeAuditRecord.Success, upload, id, new Dictionary<string, string> { ["threat"] = threatName, ["scanner"] = scannerName, ["sha256"] = upload.Sha256 }, cancellationToken).ConfigureAwait(false);
        return Error.Unprocessable(UploadErrorCodes.Quarantined, $"{upload.FileName} was flagged by the malware scanner ({threatName}) and quarantined as {id}; it was not kept.");
    }

    private async Task AuditAsync(string action, string outcome, ScannedUpload upload, Guid? target, Dictionary<string, string> details, CancellationToken cancellationToken)
    {
        if (audit is null)
        {
            return;
        }

        details["fileName"] = upload.FileName;
        details["source"] = upload.Source;
        await audit.WriteAsync(new KnowledgeAuditRecord(upload.Workspace, workspace.User is null ? "system" : "user", workspace.User?.ToString(), action, "upload", target?.ToString(), outcome, timeProvider.GetUtcNow()) { Details = details }, cancellationToken).ConfigureAwait(false);
    }

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The upload {FileName} was flagged as {Threat} by {Scanner} and quarantined as {QuarantineId}.")]
    private static partial void LogQuarantined(ILogger logger, string fileName, string threat, string scanner, Guid quarantineId);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "The upload {FileName} was refused: the scanner {Scanner} failed, and the deployment keeps nothing unscanned.")]
    private static partial void LogRefusedUnscanned(ILogger logger, string fileName, string scanner, Exception exception);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "The upload {FileName} was kept unscanned: the scanner {Scanner} failed, and the deployment keeps what it cannot scan.")]
    private static partial void LogKeptUnscanned(ILogger logger, string fileName, string scanner, Exception exception);
}

/// <summary>The quarantined uploads of the workspace, newest first, for its owners and admins (FR-FILE-008).</summary>
internal sealed class QuarantineQueries(KnowledgeDbContext context)
{
    /// <summary>The most records one answer lists.</summary>
    public const int MaximumListed = 500;

    public async Task<IReadOnlyList<QuarantinedUploadDto>> ListAsync(CancellationToken cancellationToken) =>
        await context.QuarantinedUploads.OrderByDescending(record => record.QuarantinedAt).Take(MaximumListed)
            .Select(record => new QuarantinedUploadDto(record.Id, record.FileName, record.MediaType, record.Sha256, record.SizeBytes, record.Threat, record.Scanner, record.Source, record.UploadedBy, record.QuarantinedAt))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
}

/// <summary>Removes quarantined uploads, and their content, once their retention has passed; run by the blob collector, across workspaces.</summary>
internal sealed class QuarantinePurger(IServiceScopeFactory scopes, SystemScope system, IBlobStore blobs, IOptions<ContentScanningOptions> options, TimeProvider timeProvider)
{
    public async Task<int> PurgeAsync(int batchSize, CancellationToken cancellationToken)
    {
        var before = timeProvider.GetUtcNow() - options.Value.QuarantineRetention;
        using var crossing = system.Begin("The quarantine's retention removes the flagged uploads of every workspace.");
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
        var expired = await context.QuarantinedUploads.AcrossWorkspaces().Where(record => record.QuarantinedAt <= before).Take(batchSize).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var record in expired)
        {
            await blobs.DeleteAsync(BlobKey.Parse(record.StorageKey), cancellationToken).ConfigureAwait(false);
        }

        context.QuarantinedUploads.RemoveRange(expired);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return expired.Count;
    }
}
