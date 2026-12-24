using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Ingestion.Domain;

namespace PrismRag.Ingestion.Infrastructure;

/// <summary>The table <c>pipelines</c> (design document 02, section 4.4).</summary>
[EntityConfigurationFor(typeof(IngestionDbContext))]
internal sealed class PipelineConfiguration : IEntityTypeConfiguration<IngestionPipeline>
{
    public void Configure(EntityTypeBuilder<IngestionPipeline> builder)
    {
        builder.ToTable("pipelines");
        builder.HasKey(pipeline => pipeline.Id);
        builder.Property(pipeline => pipeline.Id).ValueGeneratedNever();
        builder.Ignore(pipeline => pipeline.DomainEvents);
        builder.Property(pipeline => pipeline.Name).HasMaxLength(IngestionPipeline.MaximumNameLength);
        builder.Property(pipeline => pipeline.Description).HasMaxLength(IngestionPipeline.MaximumDescriptionLength);
        builder.Property(pipeline => pipeline.SharingScope).HasConversion<string>().HasMaxLength(20);
        builder.Property(pipeline => pipeline.Draft).HasColumnType("jsonb");
        builder.Property(pipeline => pipeline.DraftHash).HasMaxLength(64);
        builder.HasIndex(pipeline => new { pipeline.WorkspaceId, pipeline.DeletedAt, pipeline.UpdatedAt });
    }
}

/// <summary>The table <c>pipeline_versions</c>: immutable rows.</summary>
[EntityConfigurationFor(typeof(IngestionDbContext))]
internal sealed class PipelineVersionConfiguration : IEntityTypeConfiguration<IngestionPipelineVersion>
{
    public void Configure(EntityTypeBuilder<IngestionPipelineVersion> builder)
    {
        builder.ToTable("pipeline_versions");
        builder.HasKey(version => version.Id);
        builder.Property(version => version.Id).ValueGeneratedNever();
        builder.Property(version => version.Notes).HasMaxLength(IngestionPipelineVersion.MaximumNotesLength);
        builder.Property(version => version.Definition).HasColumnType("jsonb");
        builder.Property(version => version.DefinitionHash).HasMaxLength(64);
        builder.HasIndex(version => new { version.PipelineId, version.Number }).IsUnique();
        builder.HasOne<IngestionPipeline>().WithMany().HasForeignKey(version => version.PipelineId).OnDelete(DeleteBehavior.Restrict);
    }
}
