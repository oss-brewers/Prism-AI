using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PrismRag.Connectors.Domain;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Connectors.Infrastructure;

/// <summary>The persistence module of connectors: its history table is <c>__migrations_connectors</c>.</summary>
internal sealed class ConnectorsPersistence : IPersistenceModule
{
    public static string Name => "connectors";
}

/// <summary>
/// The connector tables of design document 02, section 4.10 (WP-8.1). A link or a data source is written by its owner and
/// by its jobs at once, each changing columns of its own: a save that finds the row changed since it was read takes the
/// row's values for the columns it did not change and saves again, keeping its own, unless the caller detects conflicts.
/// </summary>
internal sealed class ConnectorsDbContext(DbContextOptions<ConnectorsDbContext> options) : ModuleDbContext<ConnectorsPersistence>(options)
{
    private const int Attempts = 3;

    public DbSet<DataSource> DataSources => Set<DataSource>();

    public DbSet<Link> Links => Set<Link>();

    public DbSet<SyncRun> SyncRuns => Set<SyncRun>();

    public DbSet<SourceItemRecord> SourceItems => Set<SourceItemRecord>();

    /// <summary>True when a row changed since it was read must fail the save, as for the scheduler, which then leaves the link to whoever came first.</summary>
    public bool DetectConflicts { get; set; }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException conflict) when (!DetectConflicts && attempt < Attempts)
            {
                foreach (var entry in conflict.Entries)
                {
                    // A row deleted meanwhile cannot be saved again.
                    if (await entry.GetDatabaseValuesAsync(cancellationToken).ConfigureAwait(false) is not { } current)
                    {
                        throw;
                    }

                    foreach (var property in entry.Properties)
                    {
                        var value = current[property.Metadata];
                        if (!property.IsModified)
                        {
                            property.CurrentValue = value;
                        }

                        property.OriginalValue = value;
                    }
                }
            }
        }
    }
}

/// <summary>A value kept as JSON in a <c>jsonb</c> column, compared by its JSON so that a change inside it is saved.</summary>
internal static class ConnectorsJson
{
    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web);

    public static PropertyBuilder<T> AsJson<T>(this PropertyBuilder<T> property) =>
        property.HasColumnType("jsonb")
            .HasConversion(
                value => JsonSerializer.Serialize(value, _options),
                text => JsonSerializer.Deserialize<T>(text, _options)!,
                new ValueComparer<T>(
                    (left, right) => JsonSerializer.Serialize(left, _options) == JsonSerializer.Serialize(right, _options),
                    value => JsonSerializer.Serialize(value, _options).GetHashCode(StringComparison.Ordinal),
                    value => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, _options), _options)!));
}

[EntityConfigurationFor(typeof(ConnectorsDbContext))]
internal sealed class DataSourceConfiguration : IEntityTypeConfiguration<DataSource>
{
    public void Configure(EntityTypeBuilder<DataSource> builder)
    {
        builder.ToTable("data_sources");
        builder.HasKey(source => source.Id);
        builder.Property(source => source.Id).ValueGeneratedNever();
        builder.Ignore(source => source.DomainEvents);
        builder.Property(source => source.ConnectorId).HasMaxLength(100);
        builder.Property(source => source.Name).HasMaxLength(DataSource.MaximumNameLength);
        builder.Property(source => source.NameKey).HasMaxLength(DataSource.MaximumNameLength);
        builder.Property(source => source.Settings).AsJson();
        builder.Property(source => source.Status).HasMaxLength(32).IsOneOf(DataSourceStatuses.Active, DataSourceStatuses.Paused, DataSourceStatuses.NeedsAuthorization);
        builder.Property(source => source.AuthMethod).HasMaxLength(32).IsOneOf("none", "api_key", "basic", "oauth", "service_account");
        builder.Property(source => source.SecretRef).HasMaxLength(500);
        builder.Property(source => source.Account).HasMaxLength(320);
        builder.Property(source => source.OAuthPending).AsJson().HasColumnName("oauth_pending");

        // A tenant's data sources have names of their own, whatever their case (L02, section 7).
        builder.HasIndex(source => new { source.TenantId, source.NameKey }).IsUnique().HasDatabaseName("ux_data_sources_name");
    }
}

[EntityConfigurationFor(typeof(ConnectorsDbContext))]
internal sealed class LinkConfiguration : IEntityTypeConfiguration<Link>
{
    public void Configure(EntityTypeBuilder<Link> builder)
    {
        builder.ToTable("data_source_links");
        builder.HasKey(link => link.Id);
        builder.Property(link => link.Id).ValueGeneratedNever();
        builder.Property(link => link.Scope).AsJson();
        builder.Property(link => link.Schedule).HasMaxLength(100);
        builder.Property(link => link.PruneSchedule).HasMaxLength(100);
        builder.Property(link => link.TimeZone).HasMaxLength(64);
        builder.Property(link => link.Status).HasMaxLength(32).IsOneOf(LinkStatuses.Active, LinkStatuses.Paused, LinkStatuses.AwaitingConfirmation);
        builder.Property(link => link.Cursor).HasMaxLength(8000);
        builder.HasOne<DataSource>().WithMany().HasForeignKey(link => link.DataSourceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(link => new { link.TenantId, link.DatasetId });
        builder.HasIndex(link => link.NextSyncAt);
    }
}

[EntityConfigurationFor(typeof(ConnectorsDbContext))]
internal sealed class SyncRunConfiguration : IEntityTypeConfiguration<SyncRun>
{
    public void Configure(EntityTypeBuilder<SyncRun> builder)
    {
        builder.ToTable("sync_runs");
        builder.HasKey(run => run.Id);
        builder.Ignore(run => run.DomainEvents);
        builder.Property(run => run.Id).ValueGeneratedNever();
        builder.Property(run => run.Kind).HasMaxLength(16).IsOneOf(SyncRunKinds.Sync, SyncRunKinds.Prune, SyncRunKinds.Rebuild, SyncRunKinds.Permissions);
        builder.Property(run => run.JobId).HasMaxLength(200);
        builder.Property(run => run.Status).HasMaxLength(32).IsOneOf(SyncRunStatuses.Running, SyncRunStatuses.Succeeded, SyncRunStatuses.Failed, SyncRunStatuses.Throttled, SyncRunStatuses.AwaitingConfirmation);
        builder.Property(run => run.Counters).AsJson();
        builder.Property(run => run.Checkpoint).HasMaxLength(8000);
        builder.Property(run => run.Error).HasMaxLength(2000);
        builder.HasOne<Link>().WithMany().HasForeignKey(run => run.LinkId).OnDelete(DeleteBehavior.Cascade);

        // One run of a link at a time (FR-CON-005): a second is refused by the store itself.
        builder.HasIndex(run => run.LinkId).IsUnique().HasFilter("status = 'running'").HasDatabaseName("ix_sync_runs_one_running_per_link");
        builder.HasIndex(run => new { run.LinkId, run.StartedAt });
    }
}

[EntityConfigurationFor(typeof(ConnectorsDbContext))]
internal sealed class SourceItemConfiguration : IEntityTypeConfiguration<SourceItemRecord>
{
    public void Configure(EntityTypeBuilder<SourceItemRecord> builder)
    {
        builder.ToTable("source_items");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.ExternalId).HasMaxLength(2048);
        builder.Property(item => item.Fingerprint).HasMaxLength(512);
        builder.Property(item => item.Permissions).AsJson();
        builder.HasOne<Link>().WithMany().HasForeignKey(item => item.LinkId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(item => new { item.LinkId, item.ExternalId }).IsUnique();
        builder.HasIndex(item => item.DocumentId);
    }
}
