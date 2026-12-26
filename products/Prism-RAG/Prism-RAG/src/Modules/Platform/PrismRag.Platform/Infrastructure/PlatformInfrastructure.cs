using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Operations;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Platform.Contracts;
using PrismRag.Platform.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Infrastructure;

/// <summary>The persistence module of the platform: its history table is <c>__migrations_platform</c>.</summary>
internal sealed class PlatformPersistence : IPersistenceModule
{
    public static string Name => "platform";
}

/// <summary>A row of the audit log, as it is read; it is written by SQL only, in <see cref="AuditLogWriter"/>.</summary>
internal sealed class AuditEventRow
{
    public long Sequence { get; private set; }

    public DateTimeOffset At { get; private set; }

    public Guid? WorkspaceId { get; private set; }

    public Guid? Actor { get; private set; }

    public string Action { get; private set; } = string.Empty;

    public string Outcome { get; private set; } = string.Empty;

    public string? TargetKind { get; private set; }

    public string? TargetId { get; private set; }

    public string? SourceIp { get; private set; }

    /// <summary>The details, as JSON text.</summary>
    public string Details { get; private set; } = "{}";

    public string PrevHash { get; private set; } = string.Empty;

    public string Hash { get; private set; } = string.Empty;
}

/// <summary>The platform's tables: <c>platform_settings</c>, <c>workspace_settings</c>, <c>operations</c>, <c>audit_events</c>, the webhooks' and <c>host_heartbeats</c>.</summary>
internal sealed class PlatformDbContext(DbContextOptions<PlatformDbContext> options) : ModuleDbContext<PlatformPersistence>(options)
{
    public DbSet<PlatformSetting> PlatformSettings => Set<PlatformSetting>();

    public DbSet<WorkspaceSetting> WorkspaceSettings => Set<WorkspaceSetting>();

    public DbSet<Operation> Operations => Set<Operation>();

    public DbSet<AuditEventRow> AuditEvents => Set<AuditEventRow>();

    public DbSet<WebhookSubscription> WebhookSubscriptions => Set<WebhookSubscription>();

    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();

    public DbSet<Administration.HostHeartbeatRow> HostHeartbeats => Set<Administration.HostHeartbeatRow>();
}

[EntityConfigurationFor(typeof(PlatformDbContext))]
internal sealed class PlatformSettingConfiguration : IEntityTypeConfiguration<PlatformSetting>
{
    public void Configure(EntityTypeBuilder<PlatformSetting> builder)
    {
        builder.ToTable("platform_settings");
        builder.HasKey(setting => setting.Key);
        builder.Property(setting => setting.Key).HasMaxLength(100);
        builder.Property(setting => setting.Value).HasColumnType("jsonb");
    }
}

[EntityConfigurationFor(typeof(PlatformDbContext))]
internal sealed class WorkspaceSettingConfiguration : IEntityTypeConfiguration<WorkspaceSetting>
{
    public void Configure(EntityTypeBuilder<WorkspaceSetting> builder)
    {
        builder.ToTable("workspace_settings");
        builder.HasKey(setting => new { setting.WorkspaceId, setting.Key });
        builder.Property(setting => setting.Key).HasMaxLength(100);
        builder.Property(setting => setting.Value).HasColumnType("jsonb");
    }
}

[EntityConfigurationFor(typeof(PlatformDbContext))]
internal sealed class OperationConfiguration : IEntityTypeConfiguration<Operation>
{
    public void Configure(EntityTypeBuilder<Operation> builder)
    {
        builder.ToTable("operations");
        builder.HasKey(operation => operation.Id);
        builder.Property(operation => operation.Id).ValueGeneratedNever();
        builder.Property(operation => operation.Kind).HasMaxLength(100);
        builder.Property(operation => operation.Status).HasConversion<string>().HasMaxLength(10);
        builder.Property(operation => operation.Message).HasMaxLength(500);
        builder.Property(operation => operation.Resource).HasMaxLength(200);
        builder.Property(operation => operation.Result).HasColumnType("jsonb");
        builder.Property(operation => operation.ErrorCode).HasMaxLength(100);
        builder.Property(operation => operation.ErrorMessage).HasMaxLength(1000);
        builder.HasIndex(operation => new { operation.WorkspaceId, operation.CreatedAt });
    }
}

[EntityConfigurationFor(typeof(PlatformDbContext))]
internal sealed class WebhookSubscriptionConfiguration : IEntityTypeConfiguration<WebhookSubscription>
{
    public void Configure(EntityTypeBuilder<WebhookSubscription> builder)
    {
        builder.ToTable("webhook_subscriptions");
        builder.HasKey(subscription => subscription.Id);
        builder.Property(subscription => subscription.Id).ValueGeneratedNever();
        builder.Property(subscription => subscription.Name).HasMaxLength(WebhookSubscription.MaximumNameLength);
        builder.Property(subscription => subscription.Url).HasMaxLength(WebhookSubscription.MaximumUrlLength);
        builder.Property(subscription => subscription.SecretRef).HasMaxLength(500);
        builder.HasIndex(subscription => subscription.WorkspaceId);
    }
}

internal sealed class WebhookDeliveryConfiguration : IEntityTypeConfiguration<WebhookDelivery>
{
    public void Configure(EntityTypeBuilder<WebhookDelivery> builder)
    {
        builder.ToTable("webhook_deliveries");
        builder.HasKey(delivery => delivery.Id);
        builder.Property(delivery => delivery.Id).ValueGeneratedNever();
        builder.Property(delivery => delivery.EventId).HasMaxLength(200);
        builder.Property(delivery => delivery.EventType).HasMaxLength(64);
        builder.Property(delivery => delivery.Body).HasColumnType("jsonb");
        builder.Property(delivery => delivery.Status).HasMaxLength(16);
        builder.Property(delivery => delivery.LastError).HasMaxLength(1000);
        builder.HasIndex(delivery => new { delivery.SubscriptionId, delivery.CreatedAt });
        builder.HasOne<WebhookSubscription>().WithMany().HasForeignKey(delivery => delivery.SubscriptionId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AuditEventConfiguration : IEntityTypeConfiguration<AuditEventRow>
{
    public void Configure(EntityTypeBuilder<AuditEventRow> builder)
    {
        // Partitioned by month and append-only: the migration creates it by SQL, so EF Core leaves it alone.
        builder.ToTable(AuditTables.Events, table => table.ExcludeFromMigrations());
        builder.HasKey(row => new { row.Sequence, row.At });
        builder.Property(row => row.Details).HasColumnType("jsonb");
    }
}

/// <summary>The audit table and the statements that keep it.</summary>
internal static class AuditTables
{
    public const string Events = "audit_events";

    /// <summary>The key of the advisory lock that puts appends in one line, so that each record chains to the one before.</summary>
    public const long ChainLock = 0x5052_4953_4155_4449; // "PRISAUDI"

    /// <summary>The hash a record carries: the SHA-256 of the previous hash and of the record's fields, as hex.</summary>
    public static string HashOf(string previous, long sequence, DateTimeOffset at, AuditRecord record, string details)
    {
        ArgumentNullException.ThrowIfNull(record);
        var text = string.Join(
            '\u001f',
            previous,
            sequence.ToString(CultureInfo.InvariantCulture),
            at.UtcTicks.ToString(CultureInfo.InvariantCulture),
            record.Workspace?.Value.ToString() ?? string.Empty,
            record.Actor?.Value.ToString() ?? string.Empty,
            record.Action,
            record.Outcome,
            record.TargetKind ?? string.Empty,
            record.TargetId ?? string.Empty,
            record.SourceAddress ?? string.Empty,
            details);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>The details as JSON with sorted keys, so that the same details always hash alike.</summary>
    public static string DetailsOf(IReadOnlyDictionary<string, string>? details) =>
        JsonSerializer.Serialize(new SortedDictionary<string, string>(details?.ToDictionary() ?? [], StringComparer.Ordinal));
}

/// <summary>
/// Appends to the audit log (FR-ID-040): in a transaction of its own, under an advisory lock, each record carries the
/// hash of the one before and its own, so that a changed or removed record breaks the chain at that point.
/// </summary>
internal sealed class AuditLogWriter(PersistenceOptions options, TimeProvider timeProvider) : IAuditLog
{
    public async Task AppendAsync(AuditRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var connection = new NpgsqlConnection(options.ConnectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                await ExecuteAsync(connection, transaction, PostgresDialect.Instance.AdvisoryTransactionLock("key"), cancellationToken, ("key", AuditTables.ChainLock)).ConfigureAwait(false);
                var previous = (string?)await ScalarAsync(connection, transaction, $"SELECT hash FROM {AuditTables.Events} ORDER BY sequence DESC LIMIT 1", cancellationToken).ConfigureAwait(false) ?? string.Empty;
                var sequence = Convert.ToInt64(await ScalarAsync(connection, transaction, "SELECT nextval('audit_events_sequence')", cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
                // To the microsecond, as PostgreSQL keeps it, so that the hash of what is read back is the hash of what was written.
                var now = timeProvider.GetUtcNow();
                var at = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % 10), TimeSpan.Zero);
                var details = AuditTables.DetailsOf(record.Details);
                await ExecuteAsync(
                    connection,
                    transaction,
                    $"""
                    INSERT INTO {AuditTables.Events} (sequence, at, workspace_id, actor, action, outcome, target_kind, target_id, source_ip, details, prev_hash, hash)
                    VALUES (@sequence, @at, @workspace, @actor, @action, @outcome, @targetKind, @targetId, @sourceIp, @details::jsonb, @previous, @hash)
                    """,
                    cancellationToken,
                    ("sequence", sequence),
                    ("at", at),
                    ("workspace", record.Workspace is { } workspace ? workspace.Value : DBNull.Value),
                    ("actor", record.Actor is { } actor ? actor.Value : DBNull.Value),
                    ("action", record.Action),
                    ("outcome", record.Outcome),
                    ("targetKind", (object?)record.TargetKind ?? DBNull.Value),
                    ("targetId", (object?)record.TargetId ?? DBNull.Value),
                    ("sourceIp", (object?)record.SourceAddress ?? DBNull.Value),
                    ("details", details),
                    ("previous", previous),
                    ("hash", AuditTables.HashOf(previous, sequence, at, record, details))).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

#pragma warning disable CA2100 // The statements are this class's constants; every value goes in a parameter.
    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        await using (command.ConfigureAwait(false))
        {
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        await using (command.ConfigureAwait(false))
        {
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
#pragma warning restore CA2100
}

/// <summary>Reads, filters, exports and verifies the audit log.</summary>
internal sealed class AuditLogReader(PlatformDbContext context)
{
    public const int MaximumPage = 200;

    public async Task<IReadOnlyList<AuditEventResponse>> ListAsync(string? action, WorkspaceId? workspace, DateTimeOffset? from, DateTimeOffset? to, long? before, int limit, CancellationToken cancellationToken)
    {
        var rows = await Filtered(action, workspace, from, to)
            .Where(row => before == null || row.Sequence < before)
            .OrderByDescending(row => row.Sequence)
            .Take(Math.Clamp(limit, 1, MaximumPage))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(Response).ToList();
    }

    /// <summary>Every record of the filter, oldest first, read a page at a time.</summary>
    public async IAsyncEnumerable<AuditEventResponse> ExportAsync(string? action, WorkspaceId? workspace, DateTimeOffset? from, DateTimeOffset? to, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        long after = 0;
        while (true)
        {
            var page = await Filtered(action, workspace, from, to).Where(row => row.Sequence > after).OrderBy(row => row.Sequence).Take(MaximumPage).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in page)
            {
                yield return Response(row);
            }

            if (page.Count < MaximumPage)
            {
                yield break;
            }

            after = page[^1].Sequence;
        }
    }

    /// <summary>Walks the chain from the start: each record's hash must be its own and carry the one before.</summary>
    public async Task<AuditVerification> VerifyAsync(CancellationToken cancellationToken)
    {
        var previous = string.Empty;
        long checkedCount = 0;
        await foreach (var row in context.AuditEvents.AsNoTracking().OrderBy(row => row.Sequence).AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            checkedCount++;
            var record = new AuditRecord(row.Action, row.Outcome, row.WorkspaceId is { } ws ? WorkspaceId.FromGuid(ws) : null, row.Actor is { } actor ? UserId.FromGuid(actor) : null, row.TargetKind, row.TargetId, row.SourceIp);
            var details = AuditTables.DetailsOf(JsonSerializer.Deserialize<Dictionary<string, string>>(row.Details));
            if (row.PrevHash != previous || row.Hash != AuditTables.HashOf(previous, row.Sequence, row.At, record, details))
            {
                return new AuditVerification(checkedCount, Intact: false, FirstBroken: row.Sequence);
            }

            previous = row.Hash;
        }

        return new AuditVerification(checkedCount, Intact: true, FirstBroken: null);
    }

    private IQueryable<AuditEventRow> Filtered(string? action, WorkspaceId? workspace, DateTimeOffset? from, DateTimeOffset? to)
    {
        var rows = context.AuditEvents.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(action))
        {
            rows = rows.Where(row => row.Action == action);
        }

        if (workspace is { } named)
        {
            var id = named.Value;
            rows = rows.Where(row => row.WorkspaceId == id);
        }

        if (from is { } start)
        {
            rows = rows.Where(row => row.At >= start);
        }

        if (to is { } end)
        {
            rows = rows.Where(row => row.At < end);
        }

        return rows;
    }

    private static AuditEventResponse Response(AuditEventRow row) =>
        new(
            row.Sequence,
            row.At,
            row.Action,
            row.Outcome,
            row.WorkspaceId is { } ws ? WorkspaceId.FromGuid(ws) : null,
            row.Actor is { } actor ? UserId.FromGuid(actor) : null,
            row.TargetKind,
            row.TargetId,
            row.SourceIp,
            JsonSerializer.Deserialize<Dictionary<string, string>>(row.Details) ?? [],
            row.Hash);
}

/// <summary>
/// The runtime settings (FR-ADM-003): a workspace's value, else the platform's, else the default; values cached for
/// five minutes, and a change evicts on every host at once through the <c>prismrag_settings</c> notification, sent
/// in the change's transaction.
/// </summary>
internal sealed class SettingsService(IServiceScopeFactory scopes, IEnumerable<ISettingKey> keys, TimeProvider timeProvider) : ISettings
{
    public const string Channel = "prismrag_settings";

    private static readonly TimeSpan _lifetime = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<(string Key, WorkspaceId? Workspace), (string? Json, DateTimeOffset Until)> _cache = new();
    private long _generation;

    /// <summary>Every setting the modules registered.</summary>
    public IReadOnlyDictionary<string, ISettingKey> Keys { get; } = keys.ToDictionary(key => key.Name, StringComparer.Ordinal);

    public async Task<T> GetAsync<T>(SettingKey<T> key, WorkspaceId? workspace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (workspace is { } named && key.Scope.HasFlag(SettingScope.Workspace) && await StoredAsync(key.Name, named, cancellationToken).ConfigureAwait(false) is { } own)
        {
            return JsonSerializer.Deserialize<T>(own)!;
        }

        return key.Scope.HasFlag(SettingScope.Platform) && await StoredAsync(key.Name, null, cancellationToken).ConfigureAwait(false) is { } platform
            ? JsonSerializer.Deserialize<T>(platform)!
            : key.Default;
    }

    public async Task<Result> SetAsync<T>(SettingKey<T> key, T value, WorkspaceId? workspace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!Keys.ContainsKey(key.Name))
        {
            return Error.NotFound(SettingErrorCodes.Unknown, $"No setting is named {key.Name}.");
        }

        if (!key.Scope.HasFlag(workspace is null ? SettingScope.Platform : SettingScope.Workspace))
        {
            return Error.Validation(SettingErrorCodes.WrongScope, $"{key.Name} cannot be set {(workspace is null ? "for the platform" : "for a workspace")}.");
        }

        if (key.Check(value) is { } problem)
        {
            return new ValidationError([new("value", problem)], SettingErrorCodes.Invalid);
        }

        var json = JsonSerializer.Serialize(value);
        var now = timeProvider.GetUtcNow();
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        using (workspace is { } named ? WorkspaceScope.Begin(named) : null)
        {
            if (workspace is { } owned)
            {
                var row = await context.WorkspaceSettings.SingleOrDefaultAsync(setting => setting.Key == key.Name && setting.WorkspaceId == owned, cancellationToken).ConfigureAwait(false);
                if (row is null)
                {
                    context.WorkspaceSettings.Add(new WorkspaceSetting(owned, key.Name, json, now));
                }
                else
                {
                    row.Change(json, now);
                }
            }
            else
            {
                var row = await context.PlatformSettings.SingleOrDefaultAsync(setting => setting.Key == key.Name, cancellationToken).ConfigureAwait(false);
                if (row is null)
                {
                    context.PlatformSettings.Add(new PlatformSetting(key.Name, json, now));
                }
                else
                {
                    row.Change(json, now);
                }
            }

            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await context.Database.ExecuteSqlRawAsync(PostgresDialect.Instance.Notify("channel", "payload"), [new NpgsqlParameter("channel", Channel), new NpgsqlParameter("payload", Payload(key.Name, workspace))], cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        Evict(key.Name, workspace);
        return Result.Success();
    }

    /// <summary>The platform's stored value of a setting, as JSON text, if any.</summary>
    public Task<string?> PlatformValueAsync(string key, CancellationToken cancellationToken) => StoredAsync(key, null, cancellationToken);

    /// <summary>
    /// Removes the platform's value of a setting, so that its default applies again, and tells every host. Succeeds
    /// when nothing was set.
    /// </summary>
    public async Task<Result> ResetAsync(ISettingKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!Keys.ContainsKey(key.Name))
        {
            return Error.NotFound(SettingErrorCodes.Unknown, $"No setting is named {key.Name}.");
        }

        await using (var scope = scopes.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await context.PlatformSettings.Where(setting => setting.Key == key.Name).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.Database.ExecuteSqlRawAsync(PostgresDialect.Instance.Notify("channel", "payload"), [new NpgsqlParameter("channel", Channel), new NpgsqlParameter("payload", Payload(key.Name, null))], cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        Evict(key.Name, null);
        return Result.Success();
    }

    /// <summary>
    /// Raised after a setting's cached value was dropped on this host, because it changed here or on another host, with
    /// the setting's name; with <see cref="AllSettings"/> when every cached value was dropped.
    /// </summary>
    public event Action<string>? Changed;

    /// <summary>The name <see cref="Changed"/> carries when every setting may have changed.</summary>
    public const string AllSettings = "*";

    public void Evict(string key, WorkspaceId? workspace)
    {
        Interlocked.Increment(ref _generation);
        _cache.TryRemove((key, workspace), out _);
        Changed?.Invoke(key);
    }

    public void Clear()
    {
        Interlocked.Increment(ref _generation);
        _cache.Clear();
        Changed?.Invoke(AllSettings);
    }

    public static string Payload(string key, WorkspaceId? workspace) => workspace is { } named ? $"{key}|{named.Value}" : key;

    public static (string Key, WorkspaceId? Workspace) Parse(string payload)
    {
        var separator = payload.IndexOf('|', StringComparison.Ordinal);
        return separator < 0 ? (payload, null) : (payload[..separator], Guid.TryParse(payload[(separator + 1)..], out var id) ? WorkspaceId.FromGuid(id) : null);
    }

    private async Task<string?> StoredAsync(string key, WorkspaceId? workspace, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (_cache.TryGetValue((key, workspace), out var cached) && cached.Until > now)
        {
            return cached.Json;
        }

        var generation = Interlocked.Read(ref _generation);
        string? json;
        await using (var scope = scopes.CreateAsyncScope())
        {
            // A host without a database runs on the defaults.
            if (scope.ServiceProvider.GetService<PersistenceOptions>() is null)
            {
                return null;
            }

            var context = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            if (workspace is { } named)
            {
                using (WorkspaceScope.Begin(named))
                {
                    json = await context.WorkspaceSettings.AsNoTracking().Where(setting => setting.Key == key).Select(setting => setting.Value).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                json = await context.PlatformSettings.AsNoTracking().Where(setting => setting.Key == key).Select(setting => setting.Value).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        if (Interlocked.Read(ref _generation) == generation)
        {
            _cache[(key, workspace)] = (json, now + _lifetime);
        }

        return json;
    }
}

/// <summary>Listens on <see cref="SettingsService.Channel"/> and evicts the settings changed on any host; clears all on (re)connecting.</summary>
internal sealed partial class SettingsChangeListener(IServiceProvider services, SettingsService settings, TimeProvider timeProvider, ILogger<SettingsChangeListener> logger) : BackgroundService
{
    private readonly TaskCompletionSource _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completed once the listener is listening, for tests.</summary>
    public Task Listening => _listening.Task;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (services.GetService<PersistenceOptions>() is not { } options)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var connection = new NpgsqlConnection(options.ConnectionString);
                await using (connection.ConfigureAwait(false))
                {
                    connection.Notification += (_, notification) =>
                    {
                        var (key, workspace) = SettingsService.Parse(notification.Payload);
                        settings.Evict(key, workspace);
                    };
                    await connection.OpenAsync(stoppingToken).ConfigureAwait(false);
                    var listen = new NpgsqlCommand($"LISTEN {SettingsService.Channel}", connection);
                    await using (listen.ConfigureAwait(false))
                    {
                        await listen.ExecuteNonQueryAsync(stoppingToken).ConfigureAwait(false);
                    }

                    settings.Clear();
                    _listening.TrySetResult();
                    while (!stoppingToken.IsCancellationRequested)
                    {
                        await connection.WaitAsync(stoppingToken).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or TimeoutException)
            {
                LogLost(logger, exception);
                await Task.Delay(TimeSpan.FromSeconds(5), timeProvider, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The settings change listener lost its connection; it reconnects, and the settings cache starts again")]
    private static partial void LogLost(ILogger logger, Exception exception);
}

/// <summary>Long-running operations of the current workspace, kept in <c>operations</c> under row-level security.</summary>
internal sealed class OperationTracker(IServiceScopeFactory scopes, IWorkspaceContext workspace, TimeProvider timeProvider) : IOperationTracker
{
    public async Task<Guid> StartAsync(string kind, string? resource, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        if (workspace.Current is null)
        {
            throw new InvalidOperationException("An operation belongs to a workspace: start it inside a workspace scope.");
        }

        var id = new IdFactory(timeProvider).NewGuid();
        await ChangeAsync(context => context.Operations.Add(new Operation(id, kind, resource, workspace.User, timeProvider.GetUtcNow())), cancellationToken).ConfigureAwait(false);
        return id;
    }

    public Task ReportAsync(Guid operation, int percent, string? message, CancellationToken cancellationToken) =>
        UpdateAsync(operation, (row, now) => row.Report(percent, message, now), cancellationToken);

    public Task CompleteAsync(Guid operation, string? result, CancellationToken cancellationToken) =>
        UpdateAsync(operation, (row, now) => row.Complete(result, now), cancellationToken);

    public Task FailAsync(Guid operation, Error error, CancellationToken cancellationToken) =>
        UpdateAsync(operation, (row, now) => row.Fail(error, now), cancellationToken);

    /// <summary>The operation as a client sees it, if it is the current workspace's.</summary>
    public async Task<OperationResponse?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Operations.AsNoTracking().SingleOrDefaultAsync(operation => operation.Id == id, cancellationToken).ConfigureAwait(false);
        return row is null
            ? null
            : new OperationResponse(row.Id, row.Kind, StatusName(row.Status), row.Progress, row.Message, row.Resource, row.Result, row.ErrorCode, row.ErrorMessage, row.CreatedAt, row.UpdatedAt);
    }

    private static string StatusName(OperationStatus status) => status switch
    {
        OperationStatus.Running => "running",
        OperationStatus.Succeeded => "succeeded",
        _ => "failed",
    };

    private async Task UpdateAsync(Guid id, Action<Operation, DateTimeOffset> change, CancellationToken cancellationToken) =>
        await ChangeAsync(
            async context =>
            {
                var row = await context.Operations.SingleOrDefaultAsync(operation => operation.Id == id, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"The operation {id} does not exist in this workspace.");
                change(row, timeProvider.GetUtcNow());
            },
            cancellationToken).ConfigureAwait(false);

    private Task ChangeAsync(Action<PlatformDbContext> change, CancellationToken cancellationToken) =>
        ChangeAsync(context =>
        {
            change(context);
            return Task.CompletedTask;
        }, cancellationToken);

    private async Task ChangeAsync(Func<PlatformDbContext, Task> change, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        await change(context).ConfigureAwait(false);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
