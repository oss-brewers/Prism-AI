using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Domain;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Compilation.Infrastructure;

/// <summary>The persistence module of compilation: its history table is <c>__migrations_compilation</c>.</summary>
internal sealed class CompilationPersistence : IPersistenceModule
{
    public static string Name => "compilation";
}

/// <summary>The compilation tables of design document 02, section 4.5 (WP-7.3).</summary>
internal sealed class CompilationDbContext(DbContextOptions<CompilationDbContext> options) : ModuleDbContext<CompilationPersistence>(options)
{
    public DbSet<Artifact> Artifacts => Set<Artifact>();

    public DbSet<ArtifactEdge> Edges => Set<ArtifactEdge>();

    public DbSet<CompileBacklogItem> Backlog => Set<CompileBacklogItem>();

    public DbSet<CompileRun> Runs => Set<CompileRun>();

    public DbSet<CompilationCacheEntry> Cache => Set<CompilationCacheEntry>();
}

[EntityConfigurationFor(typeof(CompilationDbContext))]
internal sealed class ArtifactConfiguration : IEntityTypeConfiguration<Artifact>
{
    public void Configure(EntityTypeBuilder<Artifact> builder)
    {
        builder.ToTable("artifacts");
        builder.HasKey(artifact => artifact.Id);
        builder.Property(artifact => artifact.Id).ValueGeneratedNever();
        builder.Property(artifact => artifact.Kind).HasMaxLength(64);
        builder.Property(artifact => artifact.Slug).HasMaxLength(512);
        builder.Property(artifact => artifact.Title).HasMaxLength(1024);
        builder.Property(artifact => artifact.Body).HasColumnType("jsonb");
        builder.Property(artifact => artifact.Sources).HasColumnType("jsonb");
        builder.Property(artifact => artifact.ContentHash).HasMaxLength(64);
        builder.Property(artifact => artifact.UpdatedReason).HasMaxLength(64);

        // An artifact is known by its dataset, kind, document and slug (design document 02, section 2): a document-scope
        // artifact's slug is its document's, so that two documents' page indexes may both have a root.
        builder.HasIndex(artifact => new { artifact.DatasetId, artifact.Kind, artifact.DocumentId, artifact.Slug }).IsUnique().AreNullsDistinct(false);
        builder.HasIndex(artifact => new { artifact.DatasetId, artifact.DocumentId });
    }
}

[EntityConfigurationFor(typeof(CompilationDbContext))]
internal sealed class ArtifactEdgeConfiguration : IEntityTypeConfiguration<ArtifactEdge>
{
    public void Configure(EntityTypeBuilder<ArtifactEdge> builder)
    {
        builder.ToTable("artifact_edges");
        builder.HasKey(edge => edge.Id);
        builder.Property(edge => edge.Id).ValueGeneratedNever();
        builder.Property(edge => edge.Relation).HasMaxLength(256);
        builder.Property(edge => edge.Sources).HasColumnType("jsonb");
        builder.HasIndex(edge => new { edge.DatasetId, edge.FromId });
        builder.HasIndex(edge => new { edge.DatasetId, edge.ToId });
    }
}

[EntityConfigurationFor(typeof(CompilationDbContext))]
internal sealed class CompileBacklogItemConfiguration : IEntityTypeConfiguration<CompileBacklogItem>
{
    public void Configure(EntityTypeBuilder<CompileBacklogItem> builder)
    {
        builder.ToTable("compile_backlog");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Kind).HasMaxLength(64);
        builder.Property(item => item.Reason).HasMaxLength(16);
        builder.Property(item => item.ClaimedBy).HasMaxLength(256);

        // One item per dataset, kind and document: a change already waiting is not queued twice. The whole dataset's
        // regeneration has no document, and PostgreSQL 15's NULLS NOT DISTINCT keeps it single as well.
        builder.HasIndex(item => new { item.DatasetId, item.Kind, item.DocumentId }).IsUnique().AreNullsDistinct(false);
        builder.HasIndex(item => new { item.AvailableAt, item.ClaimedUntil });
    }
}

[EntityConfigurationFor(typeof(CompilationDbContext))]
internal sealed class CompileRunConfiguration : IEntityTypeConfiguration<CompileRun>
{
    public void Configure(EntityTypeBuilder<CompileRun> builder)
    {
        builder.ToTable("compile_runs");
        builder.HasKey(run => run.Id);
        builder.Property(run => run.Id).ValueGeneratedNever();
        builder.Property(run => run.Kind).HasMaxLength(64);
        builder.Property(run => run.Status).HasMaxLength(16);
        builder.Property(run => run.Counters).HasColumnType("jsonb");
        builder.Property(run => run.Error).HasMaxLength(2000);
        builder.HasIndex(run => new { run.DatasetId, run.Kind, run.StartedAt });
    }
}

[EntityConfigurationFor(typeof(CompilationDbContext))]
internal sealed class CompilationCacheEntryConfiguration : IEntityTypeConfiguration<CompilationCacheEntry>
{
    public void Configure(EntityTypeBuilder<CompilationCacheEntry> builder)
    {
        builder.ToTable("compilation_cache");
        builder.HasKey(entry => new { entry.TenantId, entry.Key });
        builder.Property(entry => entry.Key).HasMaxLength(64);
        builder.HasIndex(entry => entry.CreatedAt);
    }
}
