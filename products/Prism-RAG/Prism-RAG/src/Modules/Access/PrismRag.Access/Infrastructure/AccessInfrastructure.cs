using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PrismRag.SharedKernel;
using PrismRag.Access.Domain;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Security;

namespace PrismRag.Access.Infrastructure;

/// <summary>The persistence module of access: its history table is <c>__migrations_access</c>.</summary>
internal sealed class AccessPersistence : IPersistenceModule
{
    public static string Name => "access";
}

/// <summary>
/// The Access module's tables (L02, section 3; L09): <c>grants</c>, <c>api_keys</c>, and the hosts' Data Protection key
/// ring <c>host_data_protection_keys</c>. The first and the last were the Identity module's, and its migration
/// <c>Access</c> takes them over.
/// </summary>
internal sealed class AccessDbContext(DbContextOptions<AccessDbContext> options) : ModuleDbContext<AccessPersistence>(options)
{
    public DbSet<Grant> Grants => Set<Grant>();

    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    public DbSet<HostDataProtectionKey> HostDataProtectionKeys => Set<HostDataProtectionKey>();
}

/// <summary>A role as a column holds it: its wire name.</summary>
internal static class RoleColumn
{
    public static WorkspaceRole Parse(string name) =>
        WorkspaceRoles.TryParse(name, out var role) ? role : throw new InvalidOperationException($"The role '{name}' is not one of owner, admin, editor or viewer.");
}

[EntityConfigurationFor(typeof(AccessDbContext))]
internal sealed class GrantConfiguration : IEntityTypeConfiguration<Grant>
{
    public void Configure(EntityTypeBuilder<Grant> builder)
    {
        builder.ToTable("grants");
        builder.HasKey(grant => grant.Id);
        builder.Property(grant => grant.Id).ValueGeneratedNever();
        builder.Property(grant => grant.ResourceKind).HasMaxLength(30);
        builder.Property(grant => grant.ResourceId).HasMaxLength(Grant.MaximumResourceIdLength);
        builder.Property(grant => grant.PrincipalKind).HasMaxLength(10);
        builder.Property(grant => grant.Role).HasConversion(role => role.ToWireName(), name => RoleColumn.Parse(name)).HasMaxLength(10);
        builder.HasIndex(grant => new { grant.WorkspaceId, grant.ResourceKind, grant.ResourceId, grant.PrincipalKind, grant.PrincipalId }).IsUnique().HasDatabaseName("ix_grants_workspace_resource_principal");
        builder.HasIndex(grant => new { grant.PrincipalKind, grant.PrincipalId });
    }
}

[EntityConfigurationFor(typeof(AccessDbContext))]
internal sealed class ApiKeyConfiguration : IEntityTypeConfiguration<ApiKey>
{
    public void Configure(EntityTypeBuilder<ApiKey> builder)
    {
        builder.ToTable("api_keys");
        builder.HasKey(key => key.Id);
        builder.Property(key => key.Id).ValueGeneratedNever();
        builder.Property(key => key.Name).HasMaxLength(ApiKey.MaximumNameLength);
        builder.Property(key => key.Prefix).HasMaxLength(ApiKeySecret.PrefixLength);
        builder.Property(key => key.KeyHash).HasMaxLength(64);
        builder.Property(key => key.Role).HasConversion(role => role.ToWireName(), name => RoleColumn.Parse(name)).HasMaxLength(10);
        builder.HasIndex(key => key.Prefix).IsUnique();
        builder.HasIndex(key => key.UserId);
        builder.HasIndex(key => new { key.WorkspaceId, key.UserId });
    }
}

/// <summary>
/// A key of the hosts' own Data Protection key ring, as Data Protection writes it: an XML element, encrypted under the
/// key-encryption key unless a development host runs without one. The rows are system-wide, not a tenant's.
/// </summary>
internal sealed class HostDataProtectionKey
{
    private HostDataProtectionKey()
    {
        Xml = string.Empty;
    }

    public long Id { get; private set; }

    /// <summary>The name Data Protection gives the key, such as <c>key-&lt;guid&gt;</c>.</summary>
    public string? FriendlyName { get; private set; }

    /// <summary>The key's XML element, its secret part encrypted.</summary>
    public string Xml { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
}

[EntityConfigurationFor(typeof(AccessDbContext))]
internal sealed class HostDataProtectionKeyConfiguration : IEntityTypeConfiguration<HostDataProtectionKey>
{
    public void Configure(EntityTypeBuilder<HostDataProtectionKey> builder)
    {
        builder.ToTable(HostKeyRing.Table);
        builder.HasKey(key => key.Id);
        builder.Property(key => key.FriendlyName).HasMaxLength(200);
        builder.Property(key => key.Xml).HasColumnType("text");
    }
}

/// <summary>
/// The hosts' own Data Protection: the signed passage handles of the retrieval routes (C1.6) and anything else a host
/// protects for its replicas. Its key ring is kept in <see cref="Table"/>, encrypted with a key-encryption key from outside
/// the database, under one application name for every host, so that every replica reads what another protected. Taken
/// from the platform's Identity module (C3.4).
/// </summary>
internal static class HostKeyRing
{
    /// <summary>The application name every host shares.</summary>
    public const string ApplicationName = "PrismRag";

    /// <summary>The table of the key ring.</summary>
    public const string Table = "host_data_protection_keys";

    private const string DataSourceKey = "PrismRag.Access.HostKeyRing";

    /// <summary>The connection string of the key ring's pool: its connections close a few seconds after their last use.</summary>
    internal static string KeyRingConnectionString(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { ConnectionIdleLifetime = 10, ConnectionPruningInterval = 5 }.ConnectionString;

    /// <summary>
    /// Registers Data Protection with the key ring in the database. Without a connection string (a host or test with no
    /// database) the key ring is the framework's default, which keeps nothing across restarts.
    /// </summary>
    public static IServiceCollection AddHostDataProtection(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, KeyRingSettings settings, string settingsPath)
    {
        var builder = services.AddDataProtection().SetApplicationName(ApplicationName);
        var connectionString = configuration.GetConnectionString(PersistenceOptions.ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return services;
        }

        services.AddKeyedSingleton(DataSourceKey, (_, _) => NpgsqlDataSource.Create(KeyRingConnectionString(connectionString)));
        builder.PersistKeysToDatabase(
            provider => provider.GetRequiredKeyedService<NpgsqlDataSource>(DataSourceKey),
            Table,
            settings,
            environment.IsProduction(),
            "The hosts' Data Protection key ring (passage handles)",
            settingsPath);
        return services;
    }
}

/// <summary>
/// Removes an erased tenant's API keys (L09, section 9): a key is found before the tenant is known, so its table carries
/// no tenant policy, and the row eraser, which deletes by the policy, does not reach it. Grants carry the policy.
/// </summary>
internal sealed class AccessDataEraser(IServiceScopeFactory scopes) : PrismRag.Abstractions.Operations.IWorkspaceDataEraser
{
    public string Name => "access.api_keys";

    public async Task EraseAsync(PrismRag.SharedKernel.Ids.WorkspaceId workspace, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccessDbContext>().ApiKeys.Where(key => key.WorkspaceId == workspace).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}
