using Npgsql;
using Prism.Agents.Stores.PostgreSql;
using Prism.Gateway.Stores.PostgreSql;
using Prism.Studio.Stores.PostgreSql;
using Prism.Workflows.Stores.PostgreSql;

namespace Prism.Studio.Migrator;

/// <summary>What one component's migrator applied.</summary>
public sealed record ComponentMigration(string Component, string Schema, IReadOnlyList<string> Applied);

/// <summary>Applies, in order, Prism Gateway's, Prism AI Workflow's and Prism-Agents' migrations, each by the component's own migrator, then
/// Studio's (L11, section 6). Studio holds none of the components' scripts. Each migrator takes an advisory lock of its own and is safe to run
/// again.</summary>
public sealed class SuiteMigrator(TimeProvider time)
{
    /// <summary>The components in the order they are migrated: lowest first.</summary>
    public static readonly IReadOnlyList<string> Order = ["prism-gateway", "prism-workflow", "prism-agents", "prism-studio"];

    /// <summary>Permits an owner's connection that does not ask for TLS with verification of the server: for a database on the same host
    /// only, as each component's own migrator allows it.</summary>
    public bool AllowInsecureTransport { get; init; }

    /// <summary>Studio's own migrations: <see cref="StudioMigrator.MigrateAsync"/> unless a test gives others.</summary>
    public Func<string, CancellationToken, Task<IReadOnlyList<string>>> StudioMigrations { get; init; } = StudioMigrator.MigrateAsync;

    /// <summary>Migrates every component with the owner's connection string.</summary>
    public async Task<IReadOnlyList<ComponentMigration>> MigrateAllAsync(string ownerConnectionString, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);

        // The whole suite under one advisory lock of its own (T12.4), beside each component's: two migrators started together (two deployments'
        // jobs, a retried job) run one after the other, and the second finds every schema current.
        await using var held = new NpgsqlConnection(ownerConnectionString);
        await held.OpenAsync(ct);
        await using (var take = new NpgsqlCommand("SELECT pg_advisory_lock(@key)", held))
        {
            take.Parameters.AddWithValue("key", SuiteLockKey);
            await take.ExecuteNonQueryAsync(ct);
        }

        try
        {
            return await MigrateEachAsync(ownerConnectionString, ct);
        }
        finally
        {
            await using var release = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", held);
            release.Parameters.AddWithValue("key", SuiteLockKey);
            await release.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    /// <summary>The key of the suite's advisory lock: "prismsui".</summary>
    public const long SuiteLockKey = 0x7072_6973_6d73_7569;

    private async Task<IReadOnlyList<ComponentMigration>> MigrateEachAsync(string ownerConnectionString, CancellationToken ct)
    {
        var results = new List<ComponentMigration>();
        var gateway = await GatewayMigrator.MigrateAsync(ownerConnectionString, time.GetUtcNow(), ct);
        results.Add(new("prism-gateway", "prism_gateway", gateway.Applied));
        var workflow = await new WorkflowMigrator(ownerConnectionString).MigrateAsync(ct);
        results.Add(new("prism-workflow", "prism_workflow", workflow.Applied));
        var agents = await MigrationRunner.MigrateAsync(ownerConnectionString, time.GetUtcNow(), upTo: null, AllowInsecureTransport, ct);
        results.Add(new("prism-agents", "prism_agents", agents.Applied));
        var studio = await StudioMigrations(ownerConnectionString, ct);
        results.Add(new("prism-studio", "prism_studio", studio));
        return results;
    }

    /// <summary>The components' application roles, which a host's login is a member of (L11, section 6: the hosts' role has data rights on
    /// the tables and nothing else).</summary>
    public static readonly IReadOnlyList<string> ApplicationRoles = ["prism_gateway_app", "prism_workflow_app", "prism_agents_app", "prism_studio_app"];

    /// <summary>Prism-Agents' role of reads across tenants, which its retention pass and the deletion of a tenant need (T4.5; T12.4).</summary>
    public static readonly IReadOnlyList<string> ManagementRoles = ["prism_agents_management"];

    /// <summary>A login's password from configuration: <c>Prism:Studio:Stores:PostgreSql:&lt;name&gt;</c>, or the content of the file that
    /// <c>&lt;name&gt;File</c> names (a secret mounted into the container); null when neither is set.</summary>
    public static string? Password(Microsoft.Extensions.Configuration.IConfiguration configuration, string name)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        const string section = "Prism:Studio:Stores:PostgreSql:";
        if (configuration[section + name] is { Length: > 0 } password)
        {
            return password;
        }

        return configuration[section + name + "File"] is { Length: > 0 } file ? File.ReadAllText(file).Trim() : null;
    }

    /// <summary>Creates the hosts' login when it does not exist (without superuser, bypass of row-level security, or the right to create
    /// roles or databases), sets its password when one is given, and grants it every application role that the migrations created.</summary>
    public static Task GrantApplicationRolesAsync(string ownerConnectionString, string login, string? password, CancellationToken ct) =>
        GrantRolesAsync(ownerConnectionString, login, password, ApplicationRoles, ct);

    /// <summary>Creates a login when it does not exist (without superuser, bypass of row-level security, or the right to create roles or
    /// databases), sets its password when one is given, and grants it each of the roles that exists.</summary>
    public static async Task GrantRolesAsync(string ownerConnectionString, string login, string? password, IReadOnlyList<string> roles, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentException.ThrowIfNullOrWhiteSpace(login);
        if (!System.Text.RegularExpressions.Regex.IsMatch(login, "^[a-z_][a-z0-9_]{0,62}$"))
        {
            throw new ArgumentException("A login is lower-case letters, digits and underscores, and starts with a letter or an underscore.", nameof(login));
        }

        await using var connection = new NpgsqlConnection(ownerConnectionString);
        await connection.OpenAsync(ct);
        await using (var exists = new NpgsqlCommand("SELECT 1 FROM pg_roles WHERE rolname = @login", connection))
        {
            exists.Parameters.AddWithValue("login", login);
            if (await exists.ExecuteScalarAsync(ct) is null)
            {
                await using var create = new NpgsqlCommand($"CREATE ROLE {login} LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE", connection);
                await create.ExecuteNonQueryAsync(ct);
            }
        }

        if (!string.IsNullOrEmpty(password))
        {
            // A password cannot be a bind parameter of ALTER ROLE; it is quoted as a literal, with quotes doubled.
            await using var alter = new NpgsqlCommand($"ALTER ROLE {login} PASSWORD '{password.Replace("'", "''", StringComparison.Ordinal)}'", connection);
            await alter.ExecuteNonQueryAsync(ct);
        }

        foreach (var role in roles)
        {
            await using var check = new NpgsqlCommand("SELECT 1 FROM pg_roles WHERE rolname = @role", connection);
            check.Parameters.AddWithValue("role", role);
            if (await check.ExecuteScalarAsync(ct) is not null)
            {
                await using var grant = new NpgsqlCommand($"GRANT {role} TO {login}", connection);
                await grant.ExecuteNonQueryAsync(ct);
            }
        }
    }
}
