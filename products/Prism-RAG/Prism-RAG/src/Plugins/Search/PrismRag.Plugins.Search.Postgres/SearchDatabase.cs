using System.Globalization;
using Npgsql;
using NpgsqlTypes;
using PrismRag.Abstractions.Errors;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.Postgres;

/// <summary>
/// The plugin's connections. Every operation is one transaction that first takes the application role, so that the
/// collections' row-level security applies, and says whose rows it works on: one workspace, or every workspace
/// for the few operations that count or create across them.
/// </summary>
internal sealed class SearchDatabase : IAsyncDisposable, IDisposable
{
    private readonly NpgsqlDataSource _source;
    private readonly string? _role;
    private readonly int _timeoutMilliseconds;

    public SearchDatabase(PostgresSearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ConnectionString);
        if (!string.IsNullOrEmpty(options.ApplicationRole) && !IsIdentifier(options.ApplicationRole))
        {
            throw new ArgumentException($"The application role '{options.ApplicationRole}' is not a plain lower-case identifier.", nameof(options));
        }

        _source = NpgsqlDataSource.Create(options.ConnectionString);
        _role = string.IsNullOrEmpty(options.ApplicationRole) ? null : options.ApplicationRole;
        _timeoutMilliseconds = (int)Math.Clamp(options.StatementTimeout.TotalMilliseconds, 1, int.MaxValue);
        Options = options;
    }

    public PostgresSearchOptions Options { get; }

    /// <summary>
    /// Runs work in one transaction as the application role. With a workspace the row-level security admits that
    /// workspace's rows; with none it admits none, unless <paramref name="everyWorkspace"/> asks for the system scope.
    /// </summary>
    public async Task<T> RunAsync<T>(
        TenantId? workspace,
        Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work,
        CancellationToken cancellationToken,
        bool everyWorkspace = false,
        int? efSearch = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        try
        {
            var connection = await _source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    var setup = new NpgsqlCommand(Setup(efSearch), connection, transaction);
                    await using (setup.ConfigureAwait(false))
                    {
                        setup.Parameters.Add(new NpgsqlParameter("workspace", NpgsqlDbType.Text) { Value = workspace?.Value ?? string.Empty });
                        setup.Parameters.Add(new NpgsqlParameter("scope", NpgsqlDbType.Text) { Value = everyWorkspace ? "system" : string.Empty });
                        await setup.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }

                    var result = await work(connection, transaction).ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return result;
                }
            }
        }
        catch (PostgresException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw Translate(exception);
        }
        catch (NpgsqlException exception) when (exception.IsTransient && !cancellationToken.IsCancellationRequested)
        {
            throw new TransientPortException("The search database cannot be reached.", exception);
        }
    }

    /// <summary>Changes the workspace whose rows the rest of the transaction works on.</summary>
    public static async Task SetWorkspaceAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, TenantId workspace, CancellationToken cancellationToken)
    {
        var command = new NpgsqlCommand($"SELECT set_config('{SearchPostgresSchema.TenantSetting}', @workspace, true)", connection, transaction);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.Add(new NpgsqlParameter("workspace", NpgsqlDbType.Text) { Value = workspace.Value });
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>A command on the transaction with the parameters given.</summary>
    public static NpgsqlCommand Command(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, SqlParameters? parameters = null)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        parameters?.ApplyTo(command);
        return command;
    }

    /// <summary>The port's exception for what the database said.</summary>
    public static Exception Translate(PostgresException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.SqlState switch
        {
            PostgresErrorCodes.UndefinedTable =>
                new CollectionNotFoundException("The collection does not exist. Ensure it before it is used.", exception),
            PostgresErrorCodes.QueryCanceled =>
                new TransientPortException("The search store stopped a statement that ran longer than the statement timeout.", exception),
            PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.TooManyConnections =>
                new TransientPortException($"The search store could not complete the operation now: {exception.MessageText}", exception),
            _ => exception.IsTransient
                ? new TransientPortException($"The search store could not complete the operation now: {exception.MessageText}", exception)
                : new PermanentPortException($"The search store refused the operation: {exception.MessageText}", exception),
        };
    }

    public ValueTask DisposeAsync() => _source.DisposeAsync();

    public void Dispose() => _source.Dispose();

    private static bool IsIdentifier(string value) =>
        value.Length is > 0 and <= 63 && (value[0] is (>= 'a' and <= 'z') or '_') && value.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');

    private string Setup(int? efSearch)
    {
        var role = _role is null ? string.Empty : $"SET LOCAL ROLE {_role}; ";
        var search = efSearch is { } candidates
            ? string.Create(CultureInfo.InvariantCulture, $" SET LOCAL hnsw.ef_search = {Math.Clamp(candidates, 1, 1000)}; SET LOCAL hnsw.iterative_scan = strict_order;")
            : string.Empty;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{role}SELECT set_config('{SearchPostgresSchema.TenantSetting}', @workspace, true), set_config('{SearchPostgresSchema.ScopeSetting}', @scope, true); SET LOCAL statement_timeout = {_timeoutMilliseconds};{search}");
    }
}
