using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Security;

namespace Prism.Studio.Identity.Infrastructure;

/// <summary>
/// A key of the hosts' own Data Protection key ring, as Data Protection writes it: an XML element, encrypted under the
/// key-encryption key unless a development host runs without one. The rows are system-wide, not a workspace's.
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

[EntityConfigurationFor(typeof(IdentityDbContext))]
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
/// The hosts' own Data Protection (D-R1-01): session cookies, anti-forgery tokens, embed tokens, the state of an external
/// sign-in and the challenge of a second factor. Its key ring is kept in <see cref="Table"/>, encrypted with a
/// key-encryption key from outside the database (<see cref="DatabaseKeyRing"/>), under one application name for every
/// host. So a restarted host still reads the cookies it issued, and every replica reads what another issued.
/// </summary>
internal static class HostKeyRing
{
    /// <summary>The application name every host shares: the API replicas and the worker read one another's protected data.</summary>
    public const string ApplicationName = "PrismRag";

    /// <summary>The table of the key ring, which the Identity module's migration <c>HostKeyRing</c> creates.</summary>
    public const string Table = "host_data_protection_keys";

    private const string DataSourceKey = "Prism.Studio.Identity.HostKeyRing";

    /// <summary>
    /// The connection string of the key ring's pool: its connections close a few seconds after their last use. The ring is
    /// read at start-up and when a key is added or found expiring, so a connection kept open would sit idle beside the
    /// host's own pool for the life of the host (one for every host started on a server).
    /// </summary>
    internal static string KeyRingConnectionString(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { ConnectionIdleLifetime = 10, ConnectionPruningInterval = 5 }.ConnectionString;

    /// <summary>
    /// Registers Data Protection with the key ring in the platform's database. Without a connection string (a host or test
    /// with no database) the key ring is the framework's default, which keeps nothing across restarts.
    /// </summary>
    /// <exception cref="InvalidOperationException">Production without a key-encryption key, or wrong key-encryption settings.</exception>
    public static IServiceCollection AddHostDataProtection(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, KeyRingSettings settings)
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
            "The hosts' Data Protection key ring (session cookies, anti-forgery, embed tokens)",
            // Where the settings are read from, for the messages that name them.
            $"{Application.IdentityModuleOptions.Section}:{nameof(Application.IdentityModuleOptions.DataProtection)}:");
        return services;
    }
}
