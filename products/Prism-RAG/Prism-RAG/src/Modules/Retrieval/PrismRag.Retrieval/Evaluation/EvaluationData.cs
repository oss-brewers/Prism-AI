using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Abstractions.Retrieval;

namespace PrismRag.Retrieval.Evaluation;

/// <summary>An evaluation set of a dataset (FR-RET-022): questions with what retrieval should find for them.</summary>
internal sealed class EvaluationSet : IWorkspaceOwned
{
    public const int MaximumNameLength = 200;

    public const int MaximumCases = 200;

    public const int MaximumQuestionLength = 2000;

    public Guid Id { get; set; }

    public WorkspaceId WorkspaceId { get; set; }

    public DatasetId DatasetId { get; set; }

    public string Name { get; set; } = string.Empty;

    public List<EvaluationCase> Cases { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A run of an evaluation set, kept as its history.</summary>
internal sealed class EvaluationRun : IWorkspaceOwned
{
    public Guid Id { get; set; }

    public WorkspaceId WorkspaceId { get; set; }

    public Guid SetId { get; set; }

    public RetrievalSettings Settings { get; set; } = RetrievalSettings.Default;

    public EvaluationMetrics Metrics { get; set; } = new(10, 0, 0, 0);

    public List<EvaluationCaseResult> Cases { get; set; } = [];

    /// <summary>The strategy the run retrieved with (C5.9).</summary>
    public string Strategy { get; set; } = "hybrid";

    /// <summary>The retrieval template the run named, if any (C5.9).</summary>
    public string? Template { get; set; }

    /// <summary>The answer measures, when the run answered its cases (C5.9).</summary>
    public AnswerMeasures? Answers { get; set; }

    /// <summary>What the run cost (C5.9).</summary>
    public EvaluationCost? Cost { get; set; }

    public DateTimeOffset RanAt { get; set; }
}

/// <summary>A saved test query of a dataset (FR-RET-021).</summary>
internal sealed class SavedQuery : IWorkspaceOwned
{
    public const int MaximumNameLength = 200;

    public Guid Id { get; set; }

    public WorkspaceId WorkspaceId { get; set; }

    public DatasetId DatasetId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Question { get; set; } = string.Empty;

    public RetrievalSettings Settings { get; set; } = RetrievalSettings.Default;

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>The persistence module of retrieval: its history table is <c>__migrations_retrieval</c>.</summary>
internal sealed class RetrievalPersistence : IPersistenceModule
{
    public static string Name => "retrieval";
}

/// <summary>The tables of the Retrieval module: evaluation sets, their runs and saved queries (WP-7.11).</summary>
internal sealed class RetrievalDbContext(DbContextOptions<RetrievalDbContext> options) : ModuleDbContext<RetrievalPersistence>(options)
{
    public DbSet<EvaluationSet> EvaluationSets => Set<EvaluationSet>();

    public DbSet<EvaluationRun> EvaluationRuns => Set<EvaluationRun>();

    public DbSet<SavedQuery> SavedQueries => Set<SavedQuery>();
}

/// <summary>A value kept as JSON in a <c>jsonb</c> column, compared by its JSON so that a change inside it is saved.</summary>
internal static class EvaluationJson
{
    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web);

    public static PropertyBuilder<T> AsJson<T>(this PropertyBuilder<T> property)
        where T : class =>
        property.HasColumnType("jsonb")
            .HasConversion(
                value => JsonSerializer.Serialize(value, _options),
                text => JsonSerializer.Deserialize<T>(text, _options)!,
                new ValueComparer<T>(
                    (left, right) => JsonSerializer.Serialize(left, _options) == JsonSerializer.Serialize(right, _options),
                    value => JsonSerializer.Serialize(value, _options).GetHashCode(StringComparison.Ordinal),
                    value => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, _options), _options)!));
}

[EntityConfigurationFor(typeof(RetrievalDbContext))]
internal sealed class EvaluationSetConfiguration : IEntityTypeConfiguration<EvaluationSet>
{
    public void Configure(EntityTypeBuilder<EvaluationSet> builder)
    {
        builder.ToTable("evaluation_sets");
        builder.HasKey(set => set.Id);
        builder.Property(set => set.Id).ValueGeneratedNever();
        builder.Property(set => set.Name).HasMaxLength(EvaluationSet.MaximumNameLength);
        builder.Property(set => set.Cases).AsJson();
        builder.HasIndex(set => new { set.WorkspaceId, set.DatasetId });
    }
}

[EntityConfigurationFor(typeof(RetrievalDbContext))]
internal sealed class EvaluationRunConfiguration : IEntityTypeConfiguration<EvaluationRun>
{
    public void Configure(EntityTypeBuilder<EvaluationRun> builder)
    {
        builder.ToTable("evaluation_runs");
        builder.HasKey(run => run.Id);
        builder.Property(run => run.Id).ValueGeneratedNever();
        builder.Property(run => run.Settings).AsJson();
        builder.Property(run => run.Metrics).AsJson();
        builder.Property(run => run.Cases).AsJson();
        builder.Property(run => run.Strategy).HasMaxLength(64).HasDefaultValue("hybrid");
        builder.Property(run => run.Template).HasMaxLength(300);
        builder.Property(run => run.Answers!).AsJson();
        builder.Property(run => run.Cost!).AsJson();
        builder.HasOne<EvaluationSet>().WithMany().HasForeignKey(run => run.SetId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(run => new { run.SetId, run.RanAt });
    }
}

[EntityConfigurationFor(typeof(RetrievalDbContext))]
internal sealed class SavedQueryConfiguration : IEntityTypeConfiguration<SavedQuery>
{
    public void Configure(EntityTypeBuilder<SavedQuery> builder)
    {
        builder.ToTable("saved_queries");
        builder.HasKey(query => query.Id);
        builder.Property(query => query.Id).ValueGeneratedNever();
        builder.Property(query => query.Name).HasMaxLength(SavedQuery.MaximumNameLength);
        builder.Property(query => query.Question).HasMaxLength(EvaluationSet.MaximumQuestionLength);
        builder.Property(query => query.Settings).AsJson();
        builder.HasIndex(query => new { query.WorkspaceId, query.DatasetId });
    }
}
