using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>The settings of the PostgreSQL stores, under <c>Prism:Agents:Stores:PostgreSql</c> (design 02, sections 7 and 8; WP-3.1). The schema is
/// <c>prism_agents</c>: its name is part of the policies, the roles and the suite's contract, so it is not a setting.</summary>
public sealed class PostgreSqlStoreOptions
{
    /// <summary>The section.</summary>
    public const string SectionName = "Prism:Agents:Stores:PostgreSql";

    /// <summary>The lowest major version of PostgreSQL the stores support: the oldest in community support when 1.0 ships (STO-4).</summary>
    public const int LowestServerVersion = 15;

    /// <summary>The application role's connection string to the shared database: every tenant without a database of its own, and the versions of
    /// agents. Required unless the host registers its own <see cref="ITenantConnectionResolver"/>.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>Tenants with a database of their own (TEN-12): the tenant's identifier and the application role's connection string to that
    /// database, which has the same schema and policies.</summary>
    public Dictionary<string, string> TenantConnectionStrings { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The connection string of a login of the role <c>prism_agents_management</c> to the shared database (WP-9.4, R-25): the management
    /// reader and the background services that find their work across tenants (the start-up sweep, retention, the deletion of tenants, the
    /// reconciliation of quotas) read through it, and the application role cannot (the database ignores its setting of the scope). Optional: without
    /// it every read across tenants is refused with <c>configuration.invalid</c>. Give it only to the processes that need such reads. The login is a
    /// member of <c>prism_agents_management</c> and of neither <c>prism_agents_app</c> nor <c>prism_agents_owner</c>, which the start-up check
    /// verifies.</summary>
    public string? ManagementConnectionString { get; set; }

    /// <summary>The management login's connection string to the database of a tenant of <see cref="TenantConnectionStrings"/>, by the tenant's
    /// identifier. A tenant's database without one is reached with its application connection string and the user name and password of
    /// <see cref="ManagementConnectionString"/>.</summary>
    public Dictionary<string, string> TenantManagementConnectionStrings { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Refuse a tenant that has no database of its own, rather than place it in the shared database. Off by default.</summary>
    public bool RequireTenantDatabase { get; set; }

    /// <summary>The timeout of every command.</summary>
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Permits a connection that does not ask for TLS with verification of the server. Off by default.</summary>
    public bool AllowInsecureTransport { get; set; }

    /// <summary>The lowest major version of the server the start-up check accepts; at least <see cref="LowestServerVersion"/>.</summary>
    public int MinServerVersion { get; set; } = LowestServerVersion;

    /// <summary>The highest major version of the server the start-up check accepts: the newest this release was tested on.</summary>
    public int MaxServerVersion { get; set; } = 18;

    /// <summary>Reads the section from a configuration, by hand, so that the package needs no binder.</summary>
    /// <param name="configuration">The configuration that holds the section.</param>
    public void Bind(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(SectionName);
        ConnectionString = section[nameof(ConnectionString)] ?? ConnectionString;
        foreach (var tenant in section.GetSection(nameof(TenantConnectionStrings)).GetChildren())
        {
            if (tenant.Value is { } value)
            {
                TenantConnectionStrings[tenant.Key] = value;
            }
        }

        ManagementConnectionString = section[nameof(ManagementConnectionString)] ?? ManagementConnectionString;
        foreach (var tenant in section.GetSection(nameof(TenantManagementConnectionStrings)).GetChildren())
        {
            if (tenant.Value is { } value)
            {
                TenantManagementConnectionStrings[tenant.Key] = value;
            }
        }

        RequireTenantDatabase = Read(section, nameof(RequireTenantDatabase), bool.Parse, RequireTenantDatabase);
        CommandTimeout = Read(section, nameof(CommandTimeout), v => TimeSpan.Parse(v, CultureInfo.InvariantCulture), CommandTimeout);
        AllowInsecureTransport = Read(section, nameof(AllowInsecureTransport), bool.Parse, AllowInsecureTransport);
        MinServerVersion = Read(section, nameof(MinServerVersion), v => int.Parse(v, CultureInfo.InvariantCulture), MinServerVersion);
        MaxServerVersion = Read(section, nameof(MaxServerVersion), v => int.Parse(v, CultureInfo.InvariantCulture), MaxServerVersion);
    }

    private static T Read<T>(IConfigurationSection section, string key, Func<string, T> parse, T current)
    {
        if (section[key] is not { Length: > 0 } text)
        {
            return current;
        }

        try
        {
            return parse(text);
        }
        catch (Exception exception) when (exception is FormatException or OverflowException)
        {
            throw new AgentConfigurationException([new ConfigurationError(AgentErrorCodes.ConfigurationInvalid, $"{SectionName}:{key}", $"The value '{text}' cannot be read as {typeof(T).Name}.", "Correct the value.")]);
        }
    }
}

/// <summary>Validates <c>Prism:Agents:Stores:PostgreSql</c> when the host starts (design 01, section 6), with every error and its fix. TLS with
/// verification of the server is required unless allowed, for each connection string (design 09, section 11).</summary>
/// <param name="hostResolver">Whether the host registered a connection resolver of its own, which then needs no connection string.</param>
internal sealed class PostgreSqlStoreOptionsValidator(bool hostResolver = false) : IValidateOptions<PostgreSqlStoreOptions>
{
    public ValidateOptionsResult Validate(string? name, PostgreSqlStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = Collect(options).Select(e => e.ToString()).ToList();
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    public IEnumerable<ConfigurationError> Collect(PostgreSqlStoreOptions options)
    {
        const string key = PostgreSqlStoreOptions.SectionName;
        if (!hostResolver && string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            yield return Error($"{key}:ConnectionString", "It is not set.", "Set the application role's connection string, or register an ITenantConnectionResolver.");
        }
        else if (!hostResolver)
        {
            foreach (var error in CheckConnection($"{key}:ConnectionString", options.ConnectionString!, options.AllowInsecureTransport))
            {
                yield return error;
            }
        }

        foreach (var (tenant, connection) in options.TenantConnectionStrings ?? [])
        {
            var setting = $"{key}:TenantConnectionStrings:{tenant}";
            if (!Tenancy.TenantId.TryParse(tenant, out _))
            {
                yield return Error(setting, $"'{tenant}' is not a tenant identifier.", "Use the tenant's identifier as the key.");
            }

            foreach (var error in string.IsNullOrWhiteSpace(connection)
                ? [Error(setting, "It is empty.", "Set the connection string of the tenant's database, or remove the entry.")]
                : CheckConnection(setting, connection, options.AllowInsecureTransport))
            {
                yield return error;
            }
        }

        if (options.ManagementConnectionString is { } management)
        {
            const string setting = $"{key}:ManagementConnectionString";
            if (string.IsNullOrWhiteSpace(management))
            {
                yield return Error(setting, "It is empty.", "Set the connection string of a login of prism_agents_management, or remove the setting.");
            }
            else if (string.Equals(management, options.ConnectionString, StringComparison.Ordinal) || SameLogin(management, options.ConnectionString))
            {
                yield return Error(setting, "It connects with the same login as ConnectionString, the application role's.",
                    "Use a login of its own that is a member of prism_agents_management, and of neither prism_agents_app nor prism_agents_owner (WP-9.4, R-25).");
            }
            else
            {
                foreach (var error in CheckConnection(setting, management, options.AllowInsecureTransport))
                {
                    yield return error;
                }
            }
        }

        foreach (var (tenant, connection) in options.TenantManagementConnectionStrings ?? [])
        {
            var setting = $"{key}:TenantManagementConnectionStrings:{tenant}";
            if (options.TenantConnectionStrings?.ContainsKey(tenant) != true)
            {
                yield return Error(setting, $"'{tenant}' has no entry in TenantConnectionStrings.", "Remove the entry, or give the tenant a database of its own in TenantConnectionStrings.");
            }
            else if (string.IsNullOrWhiteSpace(options.ManagementConnectionString))
            {
                yield return Error(setting, "ManagementConnectionString is not set.", "Set ManagementConnectionString, the management login's connection to the shared database.");
            }

            foreach (var error in string.IsNullOrWhiteSpace(connection)
                ? [Error(setting, "It is empty.", "Set the management login's connection string to the tenant's database, or remove the entry.")]
                : CheckConnection(setting, connection, options.AllowInsecureTransport))
            {
                yield return error;
            }
        }

        if (options.CommandTimeout <= TimeSpan.Zero)
        {
            yield return Error($"{key}:CommandTimeout", $"It is {options.CommandTimeout}.", "Use a duration greater than zero, such as 00:00:15.");
        }

        if (options.MinServerVersion < PostgreSqlStoreOptions.LowestServerVersion)
        {
            yield return Error($"{key}:MinServerVersion", $"It is {options.MinServerVersion}, below {PostgreSqlStoreOptions.LowestServerVersion}, the lowest version the stores support.",
                $"Set it to {PostgreSqlStoreOptions.LowestServerVersion} or higher.");
        }

        if (options.MaxServerVersion < options.MinServerVersion)
        {
            yield return Error($"{key}:MaxServerVersion", $"It is {options.MaxServerVersion}, below MinServerVersion ({options.MinServerVersion}).", "Set it to MinServerVersion or higher.");
        }
    }

    /// <summary>Refuses a connection string that does not ask for TLS with verification of the server, unless plain text is allowed (design 09,
    /// section 11; NFR-SEC-1): the owner's entry points and <see cref="PostgreSqlStores.Create"/> call it before they connect (WP-9.4, R-15).</summary>
    /// <exception cref="AgentConfigurationException">The connection string cannot be read, or asks for no verified TLS.</exception>
    internal static void RequireTls(string setting, string connectionString, bool allowInsecure, string? optIn = null)
    {
        if (CheckConnection(setting, connectionString, allowInsecure, optIn).ToList() is { Count: > 0 } errors)
        {
            throw new AgentConfigurationException(errors);
        }
    }

    internal static IEnumerable<ConfigurationError> CheckConnection(string setting, string connectionString, bool allowInsecure, string? optIn = null)
    {
        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException exception)
        {
            return [Error(setting, $"It cannot be read: {exception.Message.Split('.')[0]}.", "Correct the connection string.")];
        }

        return !allowInsecure && builder.SslMode is not (SslMode.VerifyFull or SslMode.VerifyCA)
            ? [Error(setting, $"It does not ask for TLS with verification of the server (SSL Mode is {builder.SslMode}).", $"Set 'SSL Mode=VerifyFull', or {optIn ?? $"set {PostgreSqlStoreOptions.SectionName}:AllowInsecureTransport to true"}.")]
            : [];
    }

    // Whether two connection strings name the same login; false when either cannot be read (its own check reports that).
    private static bool SameLogin(string first, string? second)
    {
        if (second is null)
        {
            return false;
        }

        try
        {
            var (a, b) = (new NpgsqlConnectionStringBuilder(first), new NpgsqlConnectionStringBuilder(second));
            return a.Username is { Length: > 0 } user && string.Equals(user, b.Username, StringComparison.Ordinal)
                && string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Database, b.Database, StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static ConfigurationError Error(string setting, string message, string fix) => new(AgentErrorCodes.ConfigurationInvalid, setting, message, fix);
}
