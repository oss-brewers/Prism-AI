using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace PrismRag.Infrastructure.Persistence;

/// <summary>The tables of the platform's own machinery, which belong to no module: for now, <c>schema_info</c>.</summary>
public sealed class InfrastructureModule : IPersistenceModule
{
    /// <inheritdoc />
    public static string Name => "infrastructure";
}

/// <summary>
/// The context of the platform's own tables. Its first migration also creates what every other module needs:
/// the database extensions and the application role (design document 02, sections 7 and 10).
/// </summary>
public sealed class InfrastructureDbContext : ModuleDbContext<InfrastructureModule>
{
    /// <summary>The extensions the database must have.</summary>
    public static readonly IReadOnlyList<string> Extensions = ["vector", "citext", "ltree", "pgcrypto"];

    /// <summary>Creates the context.</summary>
    public InfrastructureDbContext(DbContextOptions<InfrastructureDbContext> options)
        : base(options)
    {
    }

    /// <summary>The recorded versions of the parts of the schema.</summary>
    public DbSet<SchemaInfoRecord> SchemaInfo => Set<SchemaInfoRecord>();

    /// <inheritdoc />
    protected override bool OwnsPlatformTables => true;

    /// <inheritdoc />
    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        foreach (var extension in Extensions)
        {
            modelBuilder.HasPostgresExtension(extension);
        }
    }
}

/// <summary>Maps <c>schema_info</c>.</summary>
internal sealed class SchemaInfoConfiguration : IEntityTypeConfiguration<SchemaInfoRecord>
{
    public void Configure(EntityTypeBuilder<SchemaInfoRecord> builder)
    {
        builder.ToTable("schema_info");
        builder.HasKey(record => record.Component);
        builder.Property(record => record.Component).HasMaxLength(100);
        builder.Property(record => record.Version).HasMaxLength(20);
    }
}

/// <summary>The roles of the database (design document 02, section 7).</summary>
public static class DatabaseRoles
{
    /// <summary>
    /// The role the hosts act as. It may read and write rows but owns no table, so it can neither change the
    /// schema nor get past the row-level security policies. The migrator acts as the owner.
    /// </summary>
    public const string Application = "prism_rag_app";
}
