using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Domain;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Infrastructure;

/// <summary>The persistence module of ingestion: its history table is <c>__migrations_ingestion</c>.</summary>
internal sealed class IngestionPersistence : IPersistenceModule
{
    public static string Name => "ingestion";
}

/// <summary>A message of a run for people to read (table <c>ingestion_messages</c>, partitioned by month). Written once.</summary>
[AppendOnlyRow]
internal sealed class IngestionMessage : IWorkspaceOwned
{
    public Guid RunId { get; set; }

    public long Sequence { get; set; }

    public WorkspaceId WorkspaceId { get; set; }

    public DateTimeOffset At { get; set; }

    public string Level { get; set; } = "info";

    public string? Stage { get; set; }

    public string Text { get; set; } = string.Empty;
}

/// <summary>The ingestion tables of design document 02, section 4.4: <c>ingestion_runs</c>, <c>ingestion_stage_runs</c> and <c>ingestion_messages</c>.</summary>
internal sealed class IngestionDbContext(DbContextOptions<IngestionDbContext> options) : ModuleDbContext<IngestionPersistence>(options)
{
    /// <summary>The sequence every change of a run takes its version from.</summary>
    public const string ProgressSequence = "ingestion_progress_sequence";

    /// <summary>The sequence the messages take their order from.</summary>
    public const string MessageSequence = "ingestion_messages_sequence";

    public DbSet<IngestionRun> Runs => Set<IngestionRun>();

    public DbSet<StageRun> StageRuns => Set<StageRun>();

    public DbSet<IngestionMessage> Messages => Set<IngestionMessage>();

    /// <summary>The next version of a run's change.</summary>
    public async Task<long> NextVersionAsync(CancellationToken cancellationToken) =>
        (await Database.SqlQueryRaw<long>($"SELECT nextval('{ProgressSequence}') AS \"Value\"").ToListAsync(cancellationToken).ConfigureAwait(false))[0];

    /// <inheritdoc />
    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasSequence<long>(ProgressSequence);
        modelBuilder.HasSequence<long>(MessageSequence);
    }
}

[EntityConfigurationFor(typeof(IngestionDbContext))]
internal sealed class IngestionRunConfiguration : IEntityTypeConfiguration<IngestionRun>
{
    public void Configure(EntityTypeBuilder<IngestionRun> builder)
    {
        builder.ToTable("ingestion_runs");
        builder.HasKey(run => run.Id);
        builder.Property(run => run.Id).ValueGeneratedNever();
        builder.Ignore(run => run.DomainEvents);
        builder.Ignore(run => run.IsTerminal);
        builder.Property(run => run.Trigger).HasMaxLength(20);
        builder.Property(run => run.PipelineRef).HasMaxLength(200);
        builder.Property(run => run.JobId).HasMaxLength(64);
        builder.Property(run => run.ConfigHash).HasMaxLength(64);
        builder.Property(run => run.Status).HasConversion(status => IngestionTransitions.Name(status), text => Parse(text)).HasMaxLength(20);
        builder.Property(run => run.Stage).HasMaxLength(50);
        builder.Property(run => run.Error).HasMaxLength(4000);
        builder.Property(run => run.Counters).HasColumnType("jsonb");
        builder.HasMany(run => run.Stages).WithOne().HasForeignKey(stage => stage.RunId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(run => run.Stages).HasField("_stages").UsePropertyAccessMode(PropertyAccessMode.Field);

        // At most one run of a document has not ended (design document 05, section 2.1).
        builder.HasIndex(run => run.DocumentId).IsUnique().HasFilter("status IN ('queued', 'running')").HasDatabaseName("ix_ingestion_runs_active_document");
        builder.HasIndex(run => new { run.WorkspaceId, run.DatasetId, run.CreatedAt });
        builder.HasIndex(run => new { run.WorkspaceId, run.Status });
        builder.HasIndex(run => new { run.DatasetId, run.Version });
    }

    private static IngestionRunStatus Parse(string text) =>
        IngestionTransitions.TryParse(text, out var status) ? status : throw new InvalidOperationException($"'{text}' is not a run state.");
}

[EntityConfigurationFor(typeof(IngestionDbContext))]
internal sealed class StageRunConfiguration : IEntityTypeConfiguration<StageRun>
{
    public void Configure(EntityTypeBuilder<StageRun> builder)
    {
        builder.ToTable("ingestion_stage_runs");
        builder.HasKey(stage => new { stage.RunId, stage.Position });
        builder.Property(stage => stage.Stage).HasMaxLength(50);
        builder.Property(stage => stage.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(stage => stage.Counters).HasColumnType("jsonb");
        builder.Property(stage => stage.Warnings).HasColumnType("jsonb");
        builder.Property(stage => stage.ResultBlob).HasMaxLength(1024);
        builder.Property(stage => stage.StageKey).HasMaxLength(64);
        builder.Property(stage => stage.Error).HasMaxLength(4000);
    }
}

[EntityConfigurationFor(typeof(IngestionDbContext))]
internal sealed class IngestionMessageConfiguration : IEntityTypeConfiguration<IngestionMessage>
{
    public void Configure(EntityTypeBuilder<IngestionMessage> builder)
    {
        // Partitioned by month on "at", so the partition key is part of the key.
        builder.ToTable("ingestion_messages");
        builder.HasKey(message => new { message.RunId, message.Sequence, message.At });
        builder.Property(message => message.Sequence).HasDefaultValueSql($"nextval('{IngestionDbContext.MessageSequence}')").ValueGeneratedOnAdd();
        builder.Property(message => message.Level).HasMaxLength(10);
        builder.Property(message => message.Stage).HasMaxLength(50);
        builder.Property(message => message.Text).HasMaxLength(2000);
    }
}

/// <summary>Publishes the end of a document's ingestion: <see cref="DocumentIngested"/> or <see cref="DocumentIngestionFailed"/>.</summary>
internal sealed class IngestionEventMapper : IIntegrationEventMapper
{
    public IEnumerable<OutgoingEvent> Map(IDomainEvent domainEvent)
    {
        switch (domainEvent)
        {
            case IngestionRunEnded { Status: IngestionRunStatus.Succeeded } ended:
                yield return OutgoingEvent.Of(new DocumentIngested(ended.Workspace, ended.Dataset, ended.Document, ended.Run, ended.Generation), ended.Workspace);
                break;
            case IngestionRunEnded { Status: IngestionRunStatus.Failed } ended:
                yield return OutgoingEvent.Of(new DocumentIngestionFailed(ended.Workspace, ended.Dataset, ended.Document, ended.Run, ended.Stage, ended.Error ?? "The run failed."), ended.Workspace);
                break;
        }
    }
}

/// <summary>How often a running run's worker looks whether a cancel was asked for (FR-ING-004: within 10 seconds).</summary>
internal sealed record CancellationOptions
{
    /// <summary>The configuration section these options are read from.</summary>
    public const string Section = "Prism:Rag:Ingestion:Cancellation";

    /// <summary>How often a worker running an ingestion run looks whether a cancel was asked for.</summary>
    public TimeSpan CheckInterval { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// Watches whether a cancel was asked for a run while a worker runs it: one look at the run's flag every
/// <see cref="CancellationOptions.CheckInterval"/>, on the host's clock, in the run's workspace.
/// </summary>
internal sealed class CancellationRegistry(IServiceScopeFactory scopes, CancellationOptions options, TimeProvider clock)
{
    /// <summary>Calls <paramref name="cancel"/> once when a cancel is asked for, until the token ends.</summary>
    public async Task WatchAsync(Guid run, WorkspaceId workspace, Func<Task> cancel, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cancel);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(options.CheckInterval, clock, cancellationToken).ConfigureAwait(false);
                if (await IsRequestedAsync(run, workspace, cancellationToken).ConfigureAwait(false))
                {
                    await cancel().ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The run ended first.
        }
    }

    /// <summary>Whether a cancel was asked for the run.</summary>
    public async Task<bool> IsRequestedAsync(Guid run, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<IngestionDbContext>();
            return await context.Runs.AsNoTracking().Where(candidate => candidate.Id == run).Select(candidate => candidate.CancelRequested).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>Measures a tenant's ingestion runs queued or running, for its limit of concurrent ingestion (FR-ADM-007; C3.5).</summary>
internal sealed class IngestionQuotaMeasure(Microsoft.Extensions.DependencyInjection.IServiceScopeFactory scopes) : PrismRag.Abstractions.Operations.IQuotaMeasure
{
    public IReadOnlyCollection<PrismRag.Abstractions.Operations.QuotaKind> Kinds { get; } = [PrismRag.Abstractions.Operations.QuotaKind.ConcurrentIngestion];

    public async Task<long> MeasureAsync(PrismRag.SharedKernel.Ids.WorkspaceId workspace, PrismRag.Abstractions.Operations.QuotaKind kind, CancellationToken cancellationToken)
    {
        using (PrismRag.Infrastructure.Tenancy.WorkspaceScope.Begin(workspace))
        {
            await using var scope = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateAsyncScope(scopes);
            return await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IngestionDbContext>(scope.ServiceProvider)
                .Runs.LongCountAsync(run => run.Status == Domain.IngestionRunStatus.Queued || run.Status == Domain.IngestionRunStatus.Running, cancellationToken).ConfigureAwait(false);
        }
    }
}
