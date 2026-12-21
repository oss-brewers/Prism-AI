using Microsoft.Extensions.Configuration;
using Npgsql;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Infrastructure.Hosting;

/// <summary>
/// The settings of a deployment (implementation document 13, section 6), turned into the settings the hosts read. A
/// container gets its secrets as files and its database as parts, so: <c>PrismRag:Database</c> (<c>Host</c>, <c>Port</c>,
/// <c>Name</c>, <c>OwnerUser</c>, <c>PasswordFile</c> or <c>Password</c>, and <c>Provider</c>) becomes the connection string
/// <c>ConnectionStrings:prismrag</c>, for PostgreSQL or, with <c>Provider</c> <c>MySql</c>, MySQL; <c>PrismRag:Security:KeyEncryptionKeyFile</c> becomes the key-encryption key of the secret store's
/// key ring and of the hosts' own (<c>PrismRag:Identity:DataProtection</c>); <c>PrismRag:Security:BootstrapTokenFile</c> becomes the bootstrap code; <c>PrismRag:PublicUrl</c>
/// becomes the base of the links in e-mails; <c>PrismRag:Telemetry:OtlpEndpoint</c> becomes the OTLP exporter's endpoint.
/// A setting given directly wins over one derived here.
/// </summary>
public static class DeploymentSettings
{
    /// <summary>The database as parts: <c>Host</c>, <c>Port</c>, <c>Name</c>, <c>OwnerUser</c>, <c>PasswordFile</c> or <c>Password</c>.</summary>
    public const string DatabaseSection = "PrismRag:Database";

    /// <summary>The file of the key-encryption key of the secret store's key ring and of the hosts' own: 32 bytes, base64-encoded.</summary>
    public const string KeyEncryptionKeyFile = "PrismRag:Security:KeyEncryptionKeyFile";

    /// <summary>The settings of the hosts' own Data Protection key ring, which the key-encryption key also protects.</summary>
    public const string HostKeyRingSection = "PrismRag:Identity:DataProtection";

    /// <summary>The file of the bootstrap code, which creates the first administrator.</summary>
    public const string BootstrapTokenFile = "PrismRag:Security:BootstrapTokenFile";

    /// <summary>The address users reach the deployment at.</summary>
    public const string PublicUrl = "PrismRag:PublicUrl";

    /// <summary>Where traces, metrics and logs are exported to, over OTLP.</summary>
    public const string OtlpEndpoint = "PrismRag:Telemetry:OtlpEndpoint";

    /// <summary>The ports whose PostgreSQL plugins read a connection string of their own: the queue (with the bus and leases), the secret store and the search store.</summary>
    public static IReadOnlyList<string> PostgresPorts { get; } = ["JobQueue", "SecretStore", "SearchIndex"];

    /// <summary>The settings derived from the configuration's deployment settings; empty when it has none.</summary>
    public static IReadOnlyDictionary<string, string?> Derive(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var derived = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        var connection = $"ConnectionStrings:{PersistenceOptions.ConnectionStringName}";
        var database = configuration.GetSection(DatabaseSection);
        var provider = PersistenceServiceCollectionExtensions.ProviderOf(configuration);
        if (string.IsNullOrWhiteSpace(configuration[connection]) && !string.IsNullOrWhiteSpace(database["Host"]))
        {
            var password = Secret(database["PasswordFile"], DatabaseSection + ":PasswordFile") ?? database["Password"];
            var portGiven = int.TryParse(database["Port"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port);
            if (provider == RelationalProvider.MySql)
            {
                // MySqlConnector's keywords; the hosts reference no MySQL driver, so the string is built with the generic builder.
                var builder = new System.Data.Common.DbConnectionStringBuilder
                {
                    ["Server"] = database["Host"],
                    ["Port"] = portGiven ? port : 3306,
                    ["Database"] = database["Name"] ?? "prismrag",
                    ["User ID"] = database["OwnerUser"] ?? database["User"],
                };
                if (password is not null)
                {
                    builder["Password"] = password;
                }

                derived[connection] = builder.ConnectionString;
            }
            else
            {
                var builder = new NpgsqlConnectionStringBuilder
                {
                    Host = database["Host"],
                    Port = portGiven ? port : 5432,
                    Database = database["Name"] ?? "prismrag",
                    Username = database["OwnerUser"] ?? database["User"],
                    Password = password,

                    // The images carry no Kerberos library: the driver's attempt at GSS encryption would only log an
                    // error at every start (D-R1-99). A deployment that needs Kerberos gives the whole connection string.
                    GssEncryptionMode = GssEncryptionMode.Disable,
                };
                derived[connection] = builder.ConnectionString;
            }
        }

        // A plugin reads only its own settings, so with the database given as parts the PostgreSQL plugins are given the
        // platform's, as the application model gives it to them, unless a deployment gives one of them a database of its own.
        // A MySQL database is no PostgreSQL plugin's: each is then given a database of its own, or another plugin is chosen.
        if (provider == RelationalProvider.Postgres && derived.GetValueOrDefault(connection) is { Length: > 0 } platform)
        {
            foreach (var port in PostgresPorts)
            {
                var setting = $"PrismRag:Plugins:{port}:Options:ConnectionString";
                if (string.IsNullOrWhiteSpace(configuration[setting]))
                {
                    derived[setting] = platform;
                }
            }
        }

        if (Secret(configuration[KeyEncryptionKeyFile], KeyEncryptionKeyFile) is { } key)
        {
            if (string.IsNullOrWhiteSpace(configuration["PrismRag:Plugins:SecretStore:Options:Key"]))
            {
                derived["PrismRag:Plugins:SecretStore:Options:KeyEncryption"] = "Key";
                derived["PrismRag:Plugins:SecretStore:Options:Key"] = key;
            }

            // The hosts' own key ring (session cookies, anti-forgery, embed tokens) is encrypted with the same key, unless a
            // deployment gives it a key or a certificate of its own.
            if (string.IsNullOrWhiteSpace(configuration[HostKeyRingSection + ":Key"]) && string.IsNullOrWhiteSpace(configuration[HostKeyRingSection + ":KeyEncryption"]))
            {
                derived[HostKeyRingSection + ":KeyEncryption"] = "Key";
                derived[HostKeyRingSection + ":Key"] = key;
            }
        }

        if (Secret(configuration[BootstrapTokenFile], BootstrapTokenFile) is { } token && string.IsNullOrWhiteSpace(configuration["PrismRag:Identity:BootstrapCode"]))
        {
            derived["PrismRag:Identity:BootstrapCode"] = token;
        }

        if (configuration[PublicUrl] is { Length: > 0 } url && string.IsNullOrWhiteSpace(configuration["PrismRag:Identity:PublicBaseUrl"]))
        {
            derived["PrismRag:Identity:PublicBaseUrl"] = url;
        }

        if (configuration[OtlpEndpoint] is { Length: > 0 } endpoint && string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            derived["OTEL_EXPORTER_OTLP_ENDPOINT"] = endpoint;
        }

        return derived;
    }

    /// <summary>Adds the derived settings to the host's configuration.</summary>
    public static IConfigurationManager AddDeploymentSettings(this IConfigurationManager configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var derived = Derive(configuration);
        if (derived.Count > 0)
        {
            configuration.AddInMemoryCollection(derived);
        }

        return configuration;
    }

    // The content of a secret's file, without the line break an editor or `echo` adds; null when no file is named.
    private static string? Secret(string? path, string setting)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"The setting {setting} names the file '{path}', which does not exist.");
        }

        var value = File.ReadAllText(path).Trim();
        return value.Length > 0 ? value : throw new InvalidOperationException($"The file '{path}' of the setting {setting} is empty.");
    }
}
