using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NpgsqlTypes;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Infrastructure;

namespace PrismRag.Templates.Skills;

/// <summary>A tenant's skill (L02, section 4): its name, description and latest version. Built-in skills ship in the module.</summary>
internal sealed class SkillRecord : IWorkspaceOwned
{
    private SkillRecord()
    {
        Name = string.Empty;
        Description = string.Empty;
        OwnerSubject = string.Empty;
        Sharing = "tenant";
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public string Name { get; private set; }

    public string Description { get; private set; }

    public string OwnerSubject { get; private set; }

    public string Sharing { get; private set; }

    public string? LatestVersion { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>The full-text vector of the name and the description, made by the database.</summary>
    public NpgsqlTsVector? Search { get; private set; }

    public static SkillRecord Create(Guid id, WorkspaceId workspace, string name, string owner, DateTimeOffset now) => new()
    {
        Id = id,
        WorkspaceId = workspace,
        Name = name,
        OwnerSubject = owner,
        CreatedAt = now,
        UpdatedAt = now,
    };

    public void Latest(string version, string description, DateTimeOffset now)
    {
        LatestVersion = version;
        Description = description;
        UpdatedAt = now;
    }
}

/// <summary>A version of a tenant's skill: its front matter, the tokens of its instructions, whether it has scripts.</summary>
internal sealed class SkillVersionRecord : IWorkspaceOwned
{
    private SkillVersionRecord()
    {
        Version = string.Empty;
        FrontMatter = string.Empty;
        CreatedBy = string.Empty;
    }

    public Guid SkillId { get; private set; }

    public string Version { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public string? Label { get; private set; }

    /// <summary>The front matter, as JSON.</summary>
    public string FrontMatter { get; private set; }

    public int InstructionsTokens { get; private set; }

    public bool HasScripts { get; private set; }

    public string CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static SkillVersionRecord Create(Guid skill, string version, WorkspaceId workspace, string? label, string frontMatter, int tokens, bool scripts, string by, DateTimeOffset now) => new()
    {
        SkillId = skill,
        Version = version,
        WorkspaceId = workspace,
        Label = label,
        FrontMatter = frontMatter,
        InstructionsTokens = tokens,
        HasScripts = scripts,
        CreatedBy = by,
        CreatedAt = now,
    };
}

/// <summary>A file of a skill version: its role, and its content in the blob store by its hash.</summary>
internal sealed class SkillFileRecord : IWorkspaceOwned
{
    private SkillFileRecord()
    {
        Version = string.Empty;
        Path = string.Empty;
        Role = string.Empty;
        ContentHash = string.Empty;
        MediaType = string.Empty;
    }

    public Guid SkillId { get; private set; }

    public string Version { get; private set; }

    public string Path { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public string Role { get; private set; }

    /// <summary>The SHA-256 of the content, which keys its blob.</summary>
    public string ContentHash { get; private set; }

    public long SizeBytes { get; private set; }

    public string MediaType { get; private set; }

    public int? Tokens { get; private set; }

    public static SkillFileRecord Create(Guid skill, string version, WorkspaceId workspace, SkillFileEntry entry) => new()
    {
        SkillId = skill,
        Version = version,
        Path = entry.Path,
        WorkspaceId = workspace,
        Role = entry.Role,
        ContentHash = entry.Hash.ToHex(),
        SizeBytes = entry.SizeBytes,
        MediaType = entry.MediaType,
        Tokens = entry.Tokens,
    };
}

[EntityConfigurationFor(typeof(TemplatesDbContext))]
internal sealed class SkillRecordConfiguration : IEntityTypeConfiguration<SkillRecord>
{
    public void Configure(EntityTypeBuilder<SkillRecord> builder)
    {
        builder.ToTable("skills");
        builder.HasKey(skill => skill.Id);
        builder.Property(skill => skill.Id).ValueGeneratedNever();
        builder.Property(skill => skill.WorkspaceId).HasColumnName(TemplateTables.TenantColumn);
        builder.Property(skill => skill.Name).HasMaxLength(64);
        builder.Property(skill => skill.Description).HasMaxLength(1024);
        builder.Property(skill => skill.OwnerSubject).HasMaxLength(200);
        builder.Property(skill => skill.Sharing).HasMaxLength(10);
        builder.Property(skill => skill.LatestVersion).HasMaxLength(64).IsFixedLength();
        builder.Property(skill => skill.Search).HasComputedColumnSql("to_tsvector('simple', name || ' ' || description)", stored: true);
        builder.HasIndex(skill => skill.Search).HasMethod("gin");
        builder.HasIndex(skill => new { skill.WorkspaceId, skill.Name }).IsUnique();
    }
}

[EntityConfigurationFor(typeof(TemplatesDbContext))]
internal sealed class SkillVersionRecordConfiguration : IEntityTypeConfiguration<SkillVersionRecord>
{
    public void Configure(EntityTypeBuilder<SkillVersionRecord> builder)
    {
        builder.ToTable("skill_versions");
        builder.HasKey(version => new { version.SkillId, version.Version });
        builder.Property(version => version.WorkspaceId).HasColumnName(TemplateTables.TenantColumn);
        builder.Property(version => version.Version).HasMaxLength(64).IsFixedLength();
        builder.Property(version => version.Label).HasMaxLength(64);
        builder.Property(version => version.FrontMatter).HasColumnType("jsonb");
        builder.Property(version => version.CreatedBy).HasMaxLength(200);
        builder.HasOne<SkillRecord>().WithMany().HasForeignKey(version => version.SkillId).OnDelete(DeleteBehavior.Cascade);
    }
}

[EntityConfigurationFor(typeof(TemplatesDbContext))]
internal sealed class SkillFileRecordConfiguration : IEntityTypeConfiguration<SkillFileRecord>
{
    public void Configure(EntityTypeBuilder<SkillFileRecord> builder)
    {
        builder.ToTable("skill_files");
        builder.HasKey(file => new { file.SkillId, file.Version, file.Path });
        builder.Property(file => file.WorkspaceId).HasColumnName(TemplateTables.TenantColumn);
        builder.Property(file => file.Version).HasMaxLength(64).IsFixedLength();
        builder.Property(file => file.Path).HasMaxLength(SkillPackage.MaximumPathLength);
        builder.Property(file => file.Role).HasMaxLength(10);
        builder.Property(file => file.ContentHash).HasMaxLength(64).IsFixedLength();
        builder.Property(file => file.MediaType).HasMaxLength(255);
        builder.HasOne<SkillVersionRecord>().WithMany().HasForeignKey(file => new { file.SkillId, file.Version }).OnDelete(DeleteBehavior.Cascade);
    }
}
