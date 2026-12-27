using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel.Domain;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Domain;

namespace PrismRag.Templates.Infrastructure;

/// <summary>The persistence module of templates: its history table is <c>__migrations_templates</c>.</summary>
internal sealed class TemplatesPersistence : IPersistenceModule
{
    public static string Name => "templates";
}

/// <summary>The Templates module's tables (L02, section 4): <c>templates</c> and <c>template_versions</c>.</summary>
internal sealed class TemplatesDbContext(DbContextOptions<TemplatesDbContext> options) : ModuleDbContext<TemplatesPersistence>(options)
{
    public DbSet<Template> Templates => Set<Template>();

    public DbSet<TemplateVersion> Versions => Set<TemplateVersion>();

    public DbSet<Skills.SkillRecord> Skills => Set<Skills.SkillRecord>();

    public DbSet<Skills.SkillVersionRecord> SkillVersions => Set<Skills.SkillVersionRecord>();

    public DbSet<Skills.SkillFileRecord> SkillFiles => Set<Skills.SkillFileRecord>();
}

/// <summary>The table names, for the migration and the tests.</summary>
internal static class TemplateTables
{
    public const string Templates = "templates";

    public const string Versions = "template_versions";

    /// <summary>The tenant's column, under its baseline name (L02, section 1); it holds the workspace's id until C6.1.</summary>
    public const string TenantColumn = "tenant_id";
}

[EntityConfigurationFor(typeof(TemplatesDbContext))]
internal sealed class TemplateConfiguration : IEntityTypeConfiguration<Template>
{
    public void Configure(EntityTypeBuilder<Template> builder)
    {
        builder.ToTable(TemplateTables.Templates);
        builder.HasKey(template => template.Id);
        builder.Property(template => template.Id).ValueGeneratedNever();
        builder.Ignore(template => template.DomainEvents);
        builder.Property(template => template.WorkspaceId).HasColumnName(TemplateTables.TenantColumn);
        builder.Property(template => template.Kind).HasMaxLength(20);
        builder.Property(template => template.Name).HasMaxLength(Template.MaximumNameLength);
        builder.Property(template => template.Description).HasMaxLength(Template.MaximumDescriptionLength);
        builder.Property(template => template.OwnerSubject).HasMaxLength(200);
        builder.Property(template => template.Sharing).HasMaxLength(10);
        builder.Property(template => template.Draft).HasColumnType("jsonb");
        builder.Property(template => template.DraftHash).HasMaxLength(64).IsFixedLength();
        builder.Property(template => template.DraftUpdatedBy).HasMaxLength(200);
        builder.HasIndex(template => new { template.WorkspaceId, template.Kind, template.Name }).IsUnique();
    }
}

[EntityConfigurationFor(typeof(TemplatesDbContext))]
internal sealed class TemplateVersionConfiguration : IEntityTypeConfiguration<TemplateVersion>
{
    public void Configure(EntityTypeBuilder<TemplateVersion> builder)
    {
        builder.ToTable(TemplateTables.Versions);
        builder.HasKey(version => version.Id);
        builder.Property(version => version.Id).ValueGeneratedNever();
        builder.Ignore(version => version.IsRetired);
        builder.Property(version => version.WorkspaceId).HasColumnName(TemplateTables.TenantColumn);
        builder.Property(version => version.Identity).HasMaxLength(64).IsFixedLength();
        builder.Property(version => version.Document).HasColumnType("jsonb");
        builder.Property(version => version.Source).HasColumnType("jsonb");
        builder.Property(version => version.Refs).HasColumnType("jsonb");
        builder.Property(version => version.State).HasMaxLength(10);
        builder.Property(version => version.Notes).HasMaxLength(4000);
        builder.Property(version => version.PublishedBy).HasMaxLength(200);
        builder.HasOne<Template>().WithMany().HasForeignKey(version => version.TemplateId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(version => new { version.TemplateId, version.Number }).IsUnique();
        builder.HasIndex(version => new { version.WorkspaceId, version.Identity });
    }
}

/// <summary>The integration events of the Templates module: a publication becomes <see cref="TemplatePublished"/>.</summary>
internal sealed class TemplatesEventMapper : IIntegrationEventMapper
{
    public IEnumerable<OutgoingEvent> Map(IDomainEvent domainEvent)
    {
        if (domainEvent is TemplateVersionPublished published)
        {
            yield return OutgoingEvent.Of(new TemplatePublished(published.Workspace, published.Template, published.Kind, published.Name, published.Version, published.VersionId, published.Identity), published.Workspace);
        }
    }
}
