using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Operations;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Telemetry;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Operate.Audit;

/// <summary>An export of a workspace's audit records (migration 0013).</summary>
public sealed record AuditExport(Guid Id, string State, string RequestedBy, string RequestedByKind, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt)
{
    /// <summary>The role of who asked, which the export runs with.</summary>
    public WorkspaceRole? RequestedRole { get; init; }

    /// <summary>From, inclusive.</summary>
    public DateTimeOffset? FromAt { get; init; }

    /// <summary>Until, exclusive.</summary>
    public DateTimeOffset? ToAt { get; init; }

    /// <summary>The file's size, once it is written.</summary>
    public long? SizeBytes { get; init; }

    /// <summary>Why it failed: <c>code: sentence</c>.</summary>
    public string? Error { get; init; }

    /// <summary>When it ended.</summary>
    public DateTimeOffset? CompletedAt { get; init; }
}

/// <summary>The exports of the audit trail, in Studio's tables: the request, its state, and the audit store's file once written, kept for
/// <see cref="Keep"/>.</summary>
public sealed class AuditExportStore(StudioDataSource source, SystemScope system)
{
    /// <summary>How long a written file is kept.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromDays(1);

    /// <summary>The kind of the operation.</summary>
    public const string Kind = "audit-export";

    private const string Columns = "id, state, requested_by, requested_by_kind, requested_role, from_at, to_at, size_bytes, error, created_at, completed_at, expires_at";

    /// <summary>Asks for an export.</summary>
    public async ValueTask<AuditExport> AddAsync(WorkspaceId workspace, Principal by, WorkspaceRole? role, DateTimeOffset? from, DateTimeOffset? to, DateTimeOffset at, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        var export = new AuditExport(Guid.CreateVersion7(at), OperationStates.Queued, by.Subject, by.Kind.ToString().ToLowerInvariant(), at, at + Keep)
        {
            RequestedRole = role,
            FromAt = from,
            ToAt = to,
        };
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var insert = tx.Command("""
            INSERT INTO prism_studio.audit_exports (id, workspace_id, state, requested_by, requested_by_kind, requested_role, from_at, to_at, created_at, updated_at, expires_at)
            VALUES (@id, @w, 'queued', @by, @kind, @role, @from, @to, @at, @at, @expires)
            """);
        insert.Parameters.AddWithValue("id", export.Id);
        insert.Parameters.AddWithValue("w", workspace.Value);
        insert.Parameters.AddWithValue("by", export.RequestedBy);
        insert.Parameters.AddWithValue("kind", export.RequestedByKind);
        insert.Parameters.Add(new NpgsqlParameter("role", NpgsqlDbType.Text) { Value = (object?)role?.ToString() ?? DBNull.Value });
        insert.Parameters.Add(new NpgsqlParameter("from", NpgsqlDbType.TimestampTz) { Value = (object?)from ?? DBNull.Value });
        insert.Parameters.Add(new NpgsqlParameter("to", NpgsqlDbType.TimestampTz) { Value = (object?)to ?? DBNull.Value });
        insert.Parameters.AddWithValue("at", at);
        insert.Parameters.AddWithValue("expires", export.ExpiresAt);
        await insert.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return export;
    }

    /// <summary>An export, without its file; null when there is none.</summary>
    public async ValueTask<AuditExport?> FindAsync(WorkspaceId workspace, Guid id, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command($"SELECT {Columns} FROM prism_studio.audit_exports WHERE workspace_id = @w AND id = @id");
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("id", id);
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    /// <summary>The file of an export that succeeded and has not expired; null otherwise.</summary>
    public async ValueTask<byte[]?> ReadFileAsync(WorkspaceId workspace, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT content FROM prism_studio.audit_exports WHERE workspace_id = @w AND id = @id AND state = 'succeeded' AND expires_at > @now");
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("id", id);
        read.Parameters.AddWithValue("now", now);
        return await read.ExecuteScalarAsync(ct) as byte[];
    }

    /// <summary>Marks an export running.</summary>
    public ValueTask MarkRunningAsync(WorkspaceId workspace, Guid id, DateTimeOffset at, CancellationToken ct) =>
        UpdateAsync(workspace, id, "UPDATE prism_studio.audit_exports SET state = 'running', updated_at = @at WHERE workspace_id = @w AND id = @id AND state = 'queued'", at, null, ct);

    /// <summary>Stores the file and marks the export succeeded.</summary>
    public async ValueTask CompleteAsync(WorkspaceId workspace, Guid id, AuditRange? range, byte[] content, DateTimeOffset at, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var update = tx.Command("""
            UPDATE prism_studio.audit_exports SET state = 'succeeded', content = @content, size_bytes = @size, from_sequence = @fromSeq, to_sequence = @toSeq,
                   updated_at = @at, completed_at = @at, expires_at = @expires
             WHERE workspace_id = @w AND id = @id
            """);
        update.Parameters.AddWithValue("w", workspace.Value);
        update.Parameters.AddWithValue("id", id);
        update.Parameters.AddWithValue("content", content);
        update.Parameters.AddWithValue("size", (long)content.Length);
        update.Parameters.AddWithValue("fromSeq", range?.FromSequence ?? 1);
        update.Parameters.Add(new NpgsqlParameter("toSeq", NpgsqlDbType.Bigint) { Value = (object?)range?.ToSequence ?? DBNull.Value });
        update.Parameters.AddWithValue("at", at);
        update.Parameters.AddWithValue("expires", at + Keep);
        await update.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Marks an export failed, with its error's code and a sentence.</summary>
    public ValueTask FailAsync(WorkspaceId workspace, Guid id, string code, string message, DateTimeOffset at, CancellationToken ct) =>
        UpdateAsync(workspace, id, "UPDATE prism_studio.audit_exports SET state = 'failed', error = @error, updated_at = @at, completed_at = @at WHERE workspace_id = @w AND id = @id",
            at, Cut($"{code}: {message}"), ct);

    /// <summary>Deletes the exports past their expiry, in every workspace.</summary>
    public async ValueTask<int> DeleteExpiredAsync(DateTimeOffset now, CancellationToken ct)
    {
        using (system.Begin("audit-exports: expiry"))
        {
            await using var tx = await source.BeginAsync(ct);
            await using var delete = tx.Command("DELETE FROM prism_studio.audit_exports WHERE expires_at <= @now");
            delete.Parameters.AddWithValue("now", now);
            var deleted = await delete.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            return deleted;
        }
    }

    /// <summary>The address of an export's file.</summary>
    public static string Link(WorkspaceId workspace, Guid id) => $"/api/v1/workspaces/{workspace.Value}/exports/{id:D}.jsonl";

    /// <summary>An export as an operation.</summary>
    public static OperationView View(WorkspaceId workspace, AuditExport export)
    {
        ArgumentNullException.ThrowIfNull(export);
        var error = export.Error is { } text && text.IndexOf(": ", StringComparison.Ordinal) is var colon and > 0
            ? new OperationError(text[..colon], text[(colon + 2)..])
            : export.Error is { } bare ? new OperationError("studio.internal", bare) : null;
        return new OperationView(export.Id, Kind, export.State, export.CreatedAt)
        {
            Progress = export.State switch { OperationStates.Succeeded => 1, OperationStates.Running => 0.5, _ => 0 },
            Result = export.State == OperationStates.Succeeded ? new { link = Link(workspace, export.Id), sizeBytes = export.SizeBytes, expiresAt = export.ExpiresAt } : null,
            Error = error,
            CompletedAt = export.CompletedAt,
        };
    }

    private async ValueTask UpdateAsync(WorkspaceId workspace, Guid id, string sql, DateTimeOffset at, string? error, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var update = tx.Command(sql);
        update.Parameters.AddWithValue("w", workspace.Value);
        update.Parameters.AddWithValue("id", id);
        update.Parameters.AddWithValue("at", at);
        if (error is not null)
        {
            update.Parameters.AddWithValue("error", error);
        }

        await update.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static AuditExport Read(NpgsqlDataReader reader) =>
        new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), At(reader, 9)!.Value, At(reader, 11)!.Value)
        {
            RequestedRole = reader.IsDBNull(4) ? null : Enum.Parse<WorkspaceRole>(reader.GetString(4)),
            FromAt = At(reader, 5),
            ToAt = At(reader, 6),
            SizeBytes = reader.IsDBNull(7) ? null : reader.GetInt64(7),
            Error = reader.IsDBNull(8) ? null : reader.GetString(8),
            CompletedAt = At(reader, 10),
        };

    private static DateTimeOffset? At(NpgsqlDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : new DateTimeOffset(reader.GetDateTime(column), TimeSpan.Zero);

    private static string Cut(string text) => text.Length <= 1000 ? text : text[..1000];
}

/// <summary>An audit export as an operation of <c>GET /operations/{id}</c>, for administrators and the owner.</summary>
public sealed class AuditExportOperations(AuditExportStore exports, IWorkspaceContext context) : IOperationSource
{
    /// <inheritdoc />
    public async ValueTask<OperationView?> FindAsync(WorkspaceId workspace, Guid id, CancellationToken ct)
    {
        if (context.IsKey || context.Role is not { } role || !role.IsAtLeast(WorkspaceRole.Admin))
        {
            return null;
        }

        return await exports.FindAsync(workspace, id, ct) is { } export ? AuditExportStore.View(workspace, export) : null;
    }
}

/// <summary>Runs the audit store's exports (design 09, section 2.4) where the agent plane is: each queued export is read from the audit store as
/// the person who asked, with their role's permissions, into a file of at most <see cref="MaxBytes"/>. A refusal or a failure of the store ends
/// the export failed; a component that did not answer is tried again, three times in all.</summary>
public sealed partial class AuditExportWorker(IJobQueue jobs, AuditExportStore exports, IServiceProvider services, TimeProvider time, ILogger<AuditExportWorker> logger)
    : BackgroundService
{
    /// <summary>The largest file an export writes; a larger period is to be exported in parts.</summary>
    public const int MaxBytes = 64 * 1024 * 1024;

    /// <summary>The attempts of an export whose component did not answer.</summary>
    public const int Attempts = 3;

    private readonly string _worker = $"{Environment.MachineName}/{Guid.NewGuid():N}";

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastExpiry = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
                if (time.GetUtcNow() - lastExpiry > TimeSpan.FromMinutes(10))
                {
                    lastExpiry = time.GetUtcNow();
                    await exports.DeleteExpiredAsync(lastExpiry, stoppingToken);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(1), time, stoppingToken);
        }
    }

    /// <summary>Runs the exports that are due; the number leased.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        if (services.GetService<IAgentPlane>() is not { } agents)
        {
            return 0;
        }

        var leased = await jobs.LeaseAsync(AuditTrailService.Queue, _worker, 2, TimeSpan.FromMinutes(5), ct);
        foreach (var job in leased)
        {
            if (job.Kind != AuditTrailService.ExportJob)
            {
                await jobs.FailAsync(job.Id, _worker, retryAt: null, ct);
                continue;
            }

            var workspace = new WorkspaceId(job.Workspace ?? job.Payload.GetProperty("workspace").GetString()!);
            var id = job.Payload.GetProperty("export").GetGuid();
            using var telemetry = StudioTelemetry.Begin(workspace.Value);
            using var scope = logger.BeginScope(StudioTelemetry.LogScope(workspace.Value));
            try
            {
                if (await RunAsync(agents, workspace, id, job.Attempts, ct))
                {
                    await jobs.CompleteAsync(job.Id, _worker, ct);
                }
                else
                {
                    await jobs.FailAsync(job.Id, _worker, time.GetUtcNow() + TimeSpan.FromSeconds(30 * job.Attempts), ct);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception.GetType().Name);
                await jobs.FailAsync(job.Id, _worker, time.GetUtcNow() + TimeSpan.FromSeconds(30), CancellationToken.None);
            }
        }

        return leased.Count;
    }

    // True when the export has ended, either way; false to try again later.
    private async Task<bool> RunAsync(IAgentPlane agents, WorkspaceId workspace, Guid id, int attempts, CancellationToken ct)
    {
        if (await exports.FindAsync(workspace, id, ct) is not { State: OperationStates.Queued or OperationStates.Running } export)
        {
            return true;
        }

        await exports.MarkRunningAsync(workspace, id, time.GetUtcNow(), ct);
        var kind = Enum.TryParse<PrincipalKind>(export.RequestedByKind, ignoreCase: true, out var k) ? k : PrincipalKind.User;
        var by = new Principal(workspace, export.RequestedBy, kind).WithPermissions(PermissionMap.For(export.RequestedRole ?? WorkspaceRole.Admin));
        try
        {
            var range = await AuditTrailService.RangeAsync(agents, by, export.FromAt, export.ToAt, ct);
            using var file = new CappedStream(MaxBytes);
            if (range is not null)
            {
                await agents.ExportAuditAsync(by, range, file, ct);
            }

            await exports.CompleteAsync(workspace, id, range, file.ToArray(), time.GetUtcNow(), ct);
            LogExported(logger, id, file.Length);
            return true;
        }
        catch (CappedStream.FullException)
        {
            await exports.FailAsync(workspace, id, "studio.validation",
                $"The period holds more than {(MaxBytes / (1024 * 1024)).ToString(CultureInfo.InvariantCulture)} MB of records: export it in parts.", time.GetUtcNow(), ct);
            return true;
        }
        catch (PlaneException exception) when (exception.Error.Retryable && attempts < Attempts)
        {
            LogRetry(logger, id, exception.Error.Code);
            return false;
        }
        catch (PlaneException exception)
        {
            await exports.FailAsync(workspace, id, exception.Error.Code, exception.Error.Message, time.GetUtcNow(), ct);
            return true;
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A pass of the audit exports failed ({Error}).")]
    private static partial void LogFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Audit export {Export} written: {Bytes} bytes.")]
    private static partial void LogExported(ILogger logger, Guid export, long bytes);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Audit export {Export} waits for the audit store ({Code}).")]
    private static partial void LogRetry(ILogger logger, Guid export, string code);

    /// <summary>A memory stream that refuses to grow past a size.</summary>
    private sealed class CappedStream(int capacity) : MemoryStream
    {
        public sealed class FullException : Exception
        {
            public FullException()
                : base("The export is larger than its limit.")
            {
            }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Check(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Check(buffer.Length);
            base.Write(buffer);
        }

        public override void WriteByte(byte value)
        {
            Check(1);
            base.WriteByte(value);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Check(count);
            return base.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Check(buffer.Length);
            return base.WriteAsync(buffer, cancellationToken);
        }

        private void Check(int count)
        {
            if (Length + count > capacity)
            {
                throw new FullException();
            }
        }
    }
}
