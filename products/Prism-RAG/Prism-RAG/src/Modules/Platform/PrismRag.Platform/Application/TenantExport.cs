using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Operations;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Platform.Domain;
using PrismRag.Platform.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Application;

/// <summary>The settings of tenant exports, under <c>Prism:Rag:Platform:Export</c>.</summary>
internal sealed record TenantExportOptions
{
    public const string Section = "Prism:Rag:Platform:Export";

    /// <summary>How long an export's download works once it is ready.</summary>
    public TimeSpan DownloadLifetime { get; init; } = TimeSpan.FromHours(24);
}

/// <summary>The result an export's operation keeps once it is ready.</summary>
/// <param name="BlobKey">Where the archive is.</param>
/// <param name="ExpiresAt">When its download stops working.</param>
/// <param name="SizeBytes">Its size.</param>
/// <param name="Sections">The items of each section.</param>
internal sealed record TenantExportResult(string BlobKey, DateTimeOffset ExpiresAt, long SizeBytes, IReadOnlyDictionary<string, int> Sections);

/// <summary>The manifest at the root of an export archive.</summary>
/// <param name="Format">Always <c>prismrag.tenant-export</c>.</param>
/// <param name="Version">The layout's version.</param>
/// <param name="Tenant">The tenant exported.</param>
/// <param name="ExportedAt">When.</param>
/// <param name="Sections">The items each section holds.</param>
internal sealed record TenantExportManifest(string Format, int Version, string Tenant, DateTimeOffset ExportedAt, IReadOnlyDictionary<string, int> Sections)
{
    public const string FormatName = "prismrag.tenant-export";

    public const int CurrentVersion = 1;
}

/// <summary>The export of a tenant (<c>tenant.export</c>): one job on the ingestion workers' queue, in the tenant's scope. A job that stops is tried again and writes the archive afresh.</summary>
internal sealed record TenantExportJob(TenantId Tenant, Guid Operation) : IJobPayload<TenantExportJob>
{
    public const string Queue = "ingestion";

    public static string JobType => TenantErasure.ExportJobType;

    public static TenantExportJob FromEnvelope(JobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new TenantExportJob(envelope.Workspace.GetValueOrDefault(), Guid.Parse(envelope.Routing["operation"]));
    }

    public static JobEnvelope Envelope(TenantId tenant, Guid operation) => new()
    {
        JobId = operation.ToString("N"),
        Queue = Queue,
        JobType = JobType,
        Workspace = tenant,
        FairShareKey = tenant.ToString(),
        Routing = new Dictionary<string, string>(StringComparer.Ordinal) { ["operation"] = operation.ToString() },
    };
}

/// <summary>
/// Exports a tenant's configuration and content as a documented archive (NFR-PRIV-004): a request starts an operation
/// and its job, which has every module's <see cref="ITenantExportContributor"/> write its section into a ZIP archive
/// with a manifest, keeps the archive as a temporary blob, and records where it is and until when it may be downloaded.
/// Only an operator exports it; the download stops working when its time is up.
/// </summary>
internal sealed class TenantExportService(PlatformDbContext context, IJobScheduler jobs, IWorkspaceContext workspace, TimeProvider clock, IBlobStore? blobs = null)
{
    /// <summary>The kind of the operations of exports.</summary>
    public const string OperationKind = TenantErasure.ExportOperationKind;

    public async Task<TenantExportResponse> StartAsync(TenantId target, CancellationToken cancellationToken)
    {
        var id = new IdFactory(clock).NewGuid();
        var now = clock.GetUtcNow();
        context.Operations.Add(new Operation(id, OperationKind, target.ToString(), workspace.User, now));
        jobs.Schedule(context, TenantExportJob.Envelope(target, id));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new TenantExportResponse(id, "running", null, null, null, null, now);
    }

    public async Task<IReadOnlyList<TenantExportResponse>> ListAsync(TenantId target, CancellationToken cancellationToken)
    {
        var rows = await context.Operations.AsNoTracking().Where(operation => operation.Kind == OperationKind)
            .OrderByDescending(operation => operation.CreatedAt).Take(20).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(row => Response(target, row))];
    }

    public async Task<Result<TenantExportResponse>> GetAsync(TenantId target, Guid id, CancellationToken cancellationToken) =>
        await FindAsync(id, cancellationToken).ConfigureAwait(false) is { } row ? Response(target, row) : NotFound();

    /// <summary>The archive, while its download works; an expired one is removed.</summary>
    public async Task<Result<(Stream Content, string FileName)>> OpenAsync(TenantId target, Guid id, CancellationToken cancellationToken)
    {
        if (await FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } row)
        {
            return NotFound();
        }

        if (row.Status != OperationStatus.Succeeded || ResultOf(row) is not { } result)
        {
            return row.Status == OperationStatus.Failed
                ? Error.Conflict(DataLifecycleErrorCodes.ExportNotReady, $"The export failed: {row.ErrorMessage}")
                : Error.Conflict(DataLifecycleErrorCodes.ExportNotReady, "The export is not ready yet; follow its operation until it has succeeded.");
        }

        var key = BlobKey.Parse(result.BlobKey);
        if (clock.GetUtcNow() >= result.ExpiresAt || blobs is null || await blobs.HeadAsync(key, cancellationToken).ConfigureAwait(false) is null)
        {
            if (blobs is not null)
            {
                await blobs.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
            }

            return Expired();
        }

        return (await blobs.OpenReadAsync(key, null, cancellationToken).ConfigureAwait(false), $"tenant-{target}-{row.CreatedAt.UtcDateTime:yyyyMMdd-HHmmss}.zip");
    }

    public static string DownloadPath(TenantId target, Guid id) => $"/api/v1/admin/tenants/{target}/exports/{id}/download";

    public static TenantExportResult? ResultOf(Operation row) =>
        row.Result is { Length: > 0 } json ? JsonSerializer.Deserialize<TenantExportResult>(json, JsonSerializerOptions.Web) : null;

    private static Error NotFound() => Error.NotFound(DataLifecycleErrorCodes.ExportNotFound, "There is no export with this id in this tenant.");

    private static Error Expired() => Error.NotFound(DataLifecycleErrorCodes.ExportExpired, "The export's download has expired; ask for a new export.");

    private Task<Operation?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        context.Operations.AsNoTracking().SingleOrDefaultAsync(operation => operation.Id == id && operation.Kind == OperationKind, cancellationToken);

    private TenantExportResponse Response(TenantId target, Operation row)
    {
        var result = row.Status == OperationStatus.Succeeded ? ResultOf(row) : null;
        var expired = result is not null && clock.GetUtcNow() >= result.ExpiresAt;
        var status = row.Status switch
        {
            OperationStatus.Running => "running",
            OperationStatus.Failed => "failed",
            _ => expired ? "expired" : "succeeded",
        };
        return new TenantExportResponse(row.Id, status, result is null || expired ? null : DownloadPath(target, row.Id), result?.ExpiresAt, result?.SizeBytes, result?.Sections, row.CreatedAt);
    }
}

/// <summary>Writes the sections of an export into a ZIP archive; a path is relative, with forward slashes and no parent step.</summary>
internal sealed class ZipExportWriter(ZipArchive archive) : ITenantExportWriter
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly JsonSerializerOptions _lines = new(JsonSerializerDefaults.Web);
    private readonly HashSet<string> _written = new(StringComparer.Ordinal);

    public async Task WriteJsonAsync(string path, object value, CancellationToken cancellationToken)
    {
        var entry = Create(path);
        var stream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            await JsonSerializer.SerializeAsync(stream, value, value?.GetType() ?? typeof(object), _json, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task WriteJsonLinesAsync(string path, IAsyncEnumerable<object> values, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(values);
        var entry = Create(path);
        var stream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            await foreach (var value in values.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                await JsonSerializer.SerializeAsync(stream, value, value.GetType(), _lines, cancellationToken).ConfigureAwait(false);
                stream.WriteByte((byte)'\n');
            }
        }
    }

    public async Task WriteFileAsync(string path, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var entry = Create(path);
        var stream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            await content.CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>A path an archive can hold: segments without parent steps or separators of their own, unique in the archive.</summary>
    public static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var segments = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(segment => segment is "." or ".."))
        {
            throw new ArgumentException($"The path {path} is not a relative path an archive can hold.", nameof(path));
        }

        return string.Join('/', segments.Select(segment => new string([.. segment.Select(character => char.IsControl(character) || character is ':' or '*' or '?' or '"' or '<' or '>' or '|' ? '_' : character)])));
    }

    private ZipArchiveEntry Create(string path)
    {
        var normalized = Normalize(path);
        if (!_written.Add(normalized))
        {
            // Two files of the same name in one folder keep both, the second with a suffix.
            var stem = normalized;
            for (var copy = 2; !_written.Add(normalized); copy++)
            {
                var dot = stem.LastIndexOf('.', StringComparison.Ordinal);
                normalized = dot > stem.LastIndexOf('/', StringComparison.Ordinal) ? $"{stem[..dot]} ({copy.ToString(CultureInfo.InvariantCulture)}){stem[dot..]}" : $"{stem} ({copy.ToString(CultureInfo.InvariantCulture)})";
            }
        }

        return archive.CreateEntry(normalized, CompressionLevel.Optimal);
    }
}

/// <summary>
/// Writes a tenant's export (NFR-PRIV-004): the manifest and every contributor's section into a ZIP archive in a
/// temporary file, then the archive into the blob store under the tenant's temporary prefix, and completes the
/// operation with where it is and until when it may be downloaded. A contributor that fails fails the export.
/// </summary>
internal sealed partial class TenantExportJobHandler(
    PlatformDbContext context,
    IEnumerable<ITenantExportContributor> contributors,
    IBlobStore blobs,
    TenantExportOptions options,
    IServiceProvider services,
    TimeProvider clock,
    ILogger<TenantExportJobHandler> logger) : IJobHandler<TenantExportJob>
{
    public async Task<JobOutcome> HandleAsync(TenantExportJob payload, JobContext jobContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var operation = await context.Operations.SingleOrDefaultAsync(row => row.Id == payload.Operation, cancellationToken).ConfigureAwait(false);
        if (operation is null || operation.Status != OperationStatus.Running)
        {
            return JobOutcome.Completed;
        }

        var file = Path.Combine(Path.GetTempPath(), $"prismrag-export-{payload.Operation:N}.zip");
        try
        {
            var sections = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var archiveFile = File.Create(file);
            await using (archiveFile.ConfigureAwait(false))
            {
                using var archive = new ZipArchive(archiveFile, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8);
                var writer = new ZipExportWriter(archive);
                var step = 0;
                foreach (var contributor in contributors.OrderBy(contributor => contributor.Section, StringComparer.Ordinal))
                {
                    sections[contributor.Section] = sections.GetValueOrDefault(contributor.Section) + await contributor.ExportAsync(payload.Tenant, writer, cancellationToken).ConfigureAwait(false);
                    operation.Report(++step * 90 / Math.Max(1, contributors.Count()), $"Exported {contributor.Section}.", clock.GetUtcNow());
                }

                await writer.WriteJsonAsync("manifest.json", new TenantExportManifest(TenantExportManifest.FormatName, TenantExportManifest.CurrentVersion, payload.Tenant.ToString(), clock.GetUtcNow(), sections), cancellationToken).ConfigureAwait(false);
            }

            var key = BlobKey.Temporary(payload.Tenant, $"export-{payload.Operation:N}.zip");
            BlobInfo stored;
            var upload = File.OpenRead(file);
            await using (upload.ConfigureAwait(false))
            {
                stored = await blobs.PutAsync(key, upload, new BlobPutOptions { ContentType = "application/zip" }, cancellationToken).ConfigureAwait(false);
            }

            var result = new TenantExportResult(key.ToString(), clock.GetUtcNow() + options.DownloadLifetime, stored.Length, sections);
            operation.Complete(JsonSerializer.Serialize(result, JsonSerializerOptions.Web), clock.GetUtcNow());
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await AuditTrail.AppendSuccessAsync(services, "tenant.exported", payload.Tenant, operation.CreatedBy, "tenant", payload.Tenant.ToString(), new Dictionary<string, string>(StringComparer.Ordinal) { ["operation"] = payload.Operation.ToString() }, cancellationToken).ConfigureAwait(false);
            return JobOutcome.Completed;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or JsonException or DbUpdateException or Abstractions.Errors.PortException)
        {
            LogFailed(logger, payload.Tenant, exception);
            operation.Fail(Error.Unexpected("export.failed", "The export could not be written; ask for a new one."), clock.GetUtcNow());
            await context.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            return JobOutcome.Completed;
        }
        finally
        {
            File.Delete(file);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "The export of tenant {Tenant} failed.")]
    private static partial void LogFailed(ILogger logger, TenantId tenant, Exception exception);
}
