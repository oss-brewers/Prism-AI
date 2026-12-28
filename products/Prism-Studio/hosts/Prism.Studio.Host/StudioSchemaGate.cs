using Npgsql;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Host;

/// <summary>The host and its schema (T12.4; L11, section 6). Before any of the host's work starts, the version in <c>prism_studio.schema_info</c> is
/// read: a schema older than this build needs is refused with the command to run, and the host does not start; one at the version or newer is
/// accepted, so that the instances of a deployment can be replaced one after another once the migrator of the new version has run. A database that
/// does not answer is left to readiness (<c>/health/ready</c>), which a load balancer reads: the host starts, and is unready until it does.</summary>
internal sealed partial class StudioSchemaGate(StudioHostSettings settings, ILogger<StudioSchemaGate> logger) : IHostedLifecycleService
{
    /// <summary>The command that brings a database to this build's schema.</summary>
    public const string Command = "prism-studio migrate --all";

    /// <summary>The version of <c>prism_studio</c> this build needs: the number of its migrations.</summary>
    public static int Needed => StudioMigrator.Scripts().Count;

    /// <summary>The version of <c>prism_studio</c> in the database, 0 when it has none; null when the database does not answer within five
    /// seconds.</summary>
    public static async Task<int?> ReadVersionAsync(string connectionString, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        try
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString) { Timeout = 5, Pooling = false };
            await using var connection = new NpgsqlConnection(builder.ConnectionString);
            await connection.OpenAsync(ct);
            await using var exists = connection.CreateCommand();
            exists.CommandText = "SELECT to_regclass('prism_studio.schema_info') IS NOT NULL";
            if (await exists.ExecuteScalarAsync(ct) is not true)
            {
                return 0;
            }

            await using var read = connection.CreateCommand();
            read.CommandText = "SELECT coalesce(max(version), 0) FROM prism_studio.schema_info";
            return Convert.ToInt32(await read.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception exception) when (exception is NpgsqlException or System.Net.Sockets.SocketException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>What the gate says about a version: null when the host may start.</summary>
    public static string? Refusal(int version, int needed) => version >= needed ? null
        : version == 0
            ? $"The database has no schema prism_studio; this build needs version {needed}. Run '{Command}' (the image prism-studio-migrator) with the owner's connection, then start the host."
            : $"The schema prism_studio is at version {version}; this build needs version {needed}. Run '{Command}' (the image prism-studio-migrator) of this version with the owner's connection, then start the host.";

    /// <inheritdoc />
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        var needed = Needed;
        switch (await ReadVersionAsync(settings.ConnectionString!, cancellationToken))
        {
            case null:
                LogUnreachable(logger);
                return;
            case var version when Refusal(version.Value, needed) is { } refusal:
                throw new StudioConfigurationException([refusal]);
            case var version when version > needed:
                LogNewer(logger, version.Value, needed);
                return;
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "PostgreSQL did not answer at start-up: the schema's version is checked by readiness until it does.")]
    private static partial void LogUnreachable(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "The schema prism_studio is at version {Version}, newer than this build's {Needed}: accepted, as an upgrade in progress.")]
    private static partial void LogNewer(ILogger logger, int version, int needed);
}
