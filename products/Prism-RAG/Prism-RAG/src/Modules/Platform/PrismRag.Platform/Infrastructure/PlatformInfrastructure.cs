using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Operations;
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Platform.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Infrastructure;

/// <summary>The persistence module of the platform: its history table is <c>__migrations_platform</c>.</summary>
internal sealed class PlatformPersistence : IPersistenceModule
{
    public static string Name => "platform";
}

/// <summary>The platform's tables: <c>platform_settings</c>, <c>tenant_settings</c>, <c>tenants</c>, <c>operations</c>, the webhooks' and <c>host_heartbeats</c>.</summary>
internal sealed class PlatformDbContext(DbContextOptions<PlatformDbContext> options) : ModuleDbContext<PlatformPersistence>(options)
{
    public DbSet<PlatformSetting> PlatformSettings => Set<PlatformSetting>();

    public DbSet<WorkspaceSetting> WorkspaceSettings => Set<WorkspaceSetting>();

    public DbSet<Operation> Operations => Set<Operation>();

    public DbSet<Tenant> Tenants => Set<Tenant>();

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
        builder.ToTable("tenant_settings");
        builder.HasKey(setting => new { setting.TenantId, setting.Key });
        builder.Property(setting => setting.Key).HasMaxLength(100);
        builder.Property(setting => setting.Value).HasColumnType("jsonb");
    }
}

/// <summary>The tenants an operator named, suspended or is erasing: a table of the platform, outside every tenant's scope.</summary>
[EntityConfigurationFor(typeof(PlatformDbContext))]
internal sealed class TenantConfiguration : IEntityTypeConfiguration<Tenant>
{
    public void Configure(EntityTypeBuilder<Tenant> builder)
    {
        builder.ToTable("tenants");
        builder.HasKey(tenant => tenant.TenantId);
        builder.Property(tenant => tenant.TenantId).ValueGeneratedNever();
        builder.Property(tenant => tenant.DisplayName).HasMaxLength(Tenant.MaximumDisplayNameLength);
        builder.Property(tenant => tenant.State).HasMaxLength(10);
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
        builder.HasIndex(operation => new { operation.TenantId, operation.CreatedAt });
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
        builder.HasIndex(subscription => subscription.TenantId);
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

/// <summary>
/// The runtime settings (FR-ADM-003): a workspace's value, else the platform's, else the default; values cached for
/// five minutes, and a change evicts on every host at once through the <c>prismrag_settings</c> notification, sent
/// in the change's transaction.
/// </summary>
internal sealed class SettingsService(IServiceScopeFactory scopes, IEnumerable<ISettingKey> keys, TimeProvider timeProvider) : ISettings
{
    public const string Channel = "prismrag_settings";

    private static readonly TimeSpan _lifetime = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<(string Key, TenantId? Workspace), (string? Json, DateTimeOffset Until)> _cache = new();
    private long _generation;

    /// <summary>Every setting the modules registered.</summary>
    public IReadOnlyDictionary<string, ISettingKey> Keys { get; } = keys.ToDictionary(key => key.Name, StringComparer.Ordinal);

    public async Task<T> GetAsync<T>(SettingKey<T> key, TenantId? workspace, CancellationToken cancellationToken)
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

    public async Task<Result> SetAsync<T>(SettingKey<T> key, T value, TenantId? workspace, CancellationToken cancellationToken)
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
                var row = await context.WorkspaceSettings.SingleOrDefaultAsync(setting => setting.Key == key.Name && setting.TenantId == owned, cancellationToken).ConfigureAwait(false);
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

    public void Evict(string key, TenantId? workspace)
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

    public static string Payload(string key, TenantId? workspace) => workspace is { } named ? $"{key}|{named.Value}" : key;

    public static (string Key, TenantId? Workspace) Parse(string payload)
    {
        var separator = payload.IndexOf('|', StringComparison.Ordinal);
        return separator < 0 ? (payload, null) : (payload[..separator], TenantId.TryParse(payload[(separator + 1)..], out var id) ? id : null);
    }

    private async Task<string?> StoredAsync(string key, TenantId? workspace, CancellationToken cancellationToken)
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
        return row is null ? null : ToResponse(row);
    }

    /// <summary>An operation as a client sees it.</summary>
    public static OperationResponse ToResponse(Operation row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new OperationResponse(row.Id, row.Kind, StatusName(row.Status), row.Progress, row.Message, row.Resource, row.Result, row.ErrorCode, row.ErrorMessage, row.CreatedAt, row.UpdatedAt);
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
