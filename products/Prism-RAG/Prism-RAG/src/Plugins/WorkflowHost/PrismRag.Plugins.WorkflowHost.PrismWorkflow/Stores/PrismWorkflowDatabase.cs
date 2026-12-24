using System.Text.RegularExpressions;
using Npgsql;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;

/// <summary>
/// The tenant a store call acts for, flowing with the execution context. Set for the work of one tenant — a call the
/// port makes for a workspace, a run of one — and absent for the dispatcher's claims and the sweepers, which act across
/// tenants.
/// </summary>
public static class PrismWorkflowTenantScope
{
    private static readonly AsyncLocal<string?> _current = new();

    /// <summary>The tenant of the work in progress, or null outside one.</summary>
    public static string? Current => _current.Value;

    /// <summary>Acts for the tenant until the returned object is disposed.</summary>
    public static IDisposable Begin(string tenant)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenant);
        var previous = _current.Value;
        _current.Value = tenant;
        return new Restore(previous);
    }

    private sealed class Restore(string? previous) : IDisposable
    {
        public void Dispose() => _current.Value = previous;
    }
}

/// <summary>How the stores reach the database.</summary>
public sealed class PrismWorkflowDatabaseOptions
{
    /// <summary>The database whose schema <c>prism_workflow</c> the stores use.</summary>
    public required string ConnectionString { get; init; }

    /// <summary>
    /// The role every session takes before it reads or writes, so that the row-level policies apply even when the login
    /// could pass them; none when empty.
    /// </summary>
    public string? ApplicationRole { get; init; } = PrismWorkflowSchema.ApplicationRole;
}

/// <summary>
/// The stores' connections. Every connection says, before it is used, the workspace of the tenant it acts for —
/// <see cref="PrismWorkflowTenantScope.Current"/>, else the tenant of the row being written — so that the row-level policies
/// show it that workspace's rows alone and refuse a write to another's; a call for no tenant, or for one that is not a
/// workspace, runs in the system scope.
/// </summary>
public sealed partial class PrismWorkflowDatabase : IAsyncDisposable
{
    private readonly NpgsqlDataSource _source;
    private readonly string? _role;
    private volatile bool _killed;

    /// <summary>Creates the stores' access to the database.</summary>
    public PrismWorkflowDatabase(PrismWorkflowDatabaseOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ConnectionString);
        _source = NpgsqlDataSource.Create(options.ConnectionString);
        _role = string.IsNullOrWhiteSpace(options.ApplicationRole) ? null : options.ApplicationRole;
        if (_role is not null && !Identifier().IsMatch(_role))
        {
            throw new ArgumentException($"'{_role}' is not a role name.", nameof(options));
        }
    }

    /// <summary>The workspace a tenant names, as the policies compare it, or null when it names none.</summary>
    public static Guid? WorkspaceOf(string? tenant) =>
        tenant is { Length: 35 } && tenant.StartsWith("ws_", StringComparison.Ordinal) && Guid.TryParseExact(tenant[3..], "N", out var workspace) ? workspace : null;

    /// <summary>A connection that acts for the ambient tenant, or, outside one, for the tenant given.</summary>
    public async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken, string? tenant = null)
    {
        if (_killed)
        {
            throw new InvalidOperationException("This replica's database access was stopped, as a process that died stops.");
        }

        var connection = await _source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var workspace = WorkspaceOf(PrismWorkflowTenantScope.Current ?? tenant);
            var settings = $"SELECT set_config('{PrismWorkflowSchema.WorkspaceSetting}', @workspace, false), set_config('{PrismWorkflowSchema.ScopeSetting}', @scope, false)";
            await using var command = new NpgsqlCommand(_role is null ? settings : $"SET ROLE {_role}; {settings}", connection);
            command.Parameters.AddWithValue("workspace", workspace?.ToString() ?? string.Empty);
            command.Parameters.AddWithValue("scope", workspace is null ? PrismWorkflowSchema.SystemScope : string.Empty);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>A command on the connection with the parameters given.</summary>
    public static NpgsqlCommand Command(NpgsqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    /// <summary>Runs a statement on a connection of its own and returns the number of rows it changed.</summary>
    public async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = Command(connection, sql, parameters);
            await using (command.ConfigureAwait(false))
            {
                return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Refuses every further connection, as a process that died makes none: for tests that kill a replica.</summary>
    internal void Kill() => _killed = true;

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _source.DisposeAsync();

    [GeneratedRegex("^[a-z_][a-z0-9_]*$")]
    private static partial Regex Identifier();
}
