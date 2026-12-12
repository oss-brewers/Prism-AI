using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace PrismRag.Infrastructure.Persistence;

/// <summary>
/// The version of a database schema, <c>major.minor</c>. A minor step only adds (expand); a major step also
/// removes or changes what an older release uses (contract). A host therefore runs against a newer minor
/// version of its own major version, which is what allows rolling upgrades (ADR-015), and against nothing else.
/// </summary>
/// <param name="Major">Raised by a release that removes or changes what the previous release used.</param>
/// <param name="Minor">Raised by a release that only adds.</param>
public readonly record struct SchemaVersion(int Major, int Minor) : IComparable<SchemaVersion>
{
    /// <summary>Whether one version is older than another.</summary>
    public static bool operator <(SchemaVersion left, SchemaVersion right) => left.CompareTo(right) < 0;

    /// <summary>Whether one version is newer than another.</summary>
    public static bool operator >(SchemaVersion left, SchemaVersion right) => left.CompareTo(right) > 0;

    /// <summary>Whether one version is older than or the same as another.</summary>
    public static bool operator <=(SchemaVersion left, SchemaVersion right) => left.CompareTo(right) <= 0;

    /// <summary>Whether one version is newer than or the same as another.</summary>
    public static bool operator >=(SchemaVersion left, SchemaVersion right) => left.CompareTo(right) >= 0;

    /// <summary>Reads <c>major.minor</c>.</summary>
    /// <exception cref="FormatException">The text is not a version.</exception>
    public static SchemaVersion Parse(string text) =>
        TryParse(text, out var version) ? version : throw new FormatException($"'{text}' is not a schema version of the form major.minor.");

    /// <summary>Reads <c>major.minor</c>, both non-negative whole numbers.</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out SchemaVersion version)
    {
        version = default;
        var parts = text?.Split('.');
        if (parts is not { Length: 2 }
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor))
        {
            return false;
        }

        version = new SchemaVersion(major, minor);
        return true;
    }

    /// <inheritdoc />
    public int CompareTo(SchemaVersion other) => Major != other.Major ? Major.CompareTo(other.Major) : Minor.CompareTo(other.Minor);

    /// <summary>Whether a host built for this version can run against a database at another.</summary>
    public bool CanRunAgainst(SchemaVersion database) => database.Major == Major && database.Minor >= Minor;

    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}");
}

/// <summary>The relational schema this build was made for.</summary>
public static class RelationalSchema
{
    /// <summary>The component under which the relational schema's version is recorded in <c>schema_info</c>.</summary>
    public const string Component = "relational";

    /// <summary>
    /// The version of the relational schema this build expects. A release that adds a migration raises it: the
    /// minor number for a migration that only adds, the major number for one that removes or changes.
    /// </summary>
    public static SchemaVersion Current { get; } = new(1, 18);
}

/// <summary>A row of <c>schema_info</c>: the version of one part of the schema and when it was applied.</summary>
public sealed class SchemaInfoRecord
{
    /// <summary>Creates a record.</summary>
    public SchemaInfoRecord(string component, string version, DateTimeOffset appliedAt)
    {
        Component = component;
        Version = version;
        AppliedAt = appliedAt;
    }

    /// <summary>The part of the schema: <c>relational</c>, or a search collection.</summary>
    public string Component { get; private set; }

    /// <summary>Its version, <c>major.minor</c>.</summary>
    public string Version { get; private set; }

    /// <summary>When the migrator recorded it.</summary>
    public DateTimeOffset AppliedAt { get; private set; }

    /// <summary>Records that a newer version has been applied.</summary>
    public void Update(string version, DateTimeOffset appliedAt)
    {
        Version = version;
        AppliedAt = appliedAt;
    }
}

/// <summary>Reads the recorded version of a part of the schema.</summary>
public interface ISchemaInfoReader
{
    /// <summary>The recorded version, or null when the database has none: no <c>schema_info</c> table, or no row for the component.</summary>
    Task<SchemaVersion?> ReadAsync(string component, CancellationToken cancellationToken);
}

/// <summary>Reads <c>schema_info</c> with a plain connection, without a context, so that it works before anything else is set up.</summary>
/// <param name="options">Where the database is.</param>
public sealed class PostgresSchemaInfoReader(PersistenceOptions options) : ISchemaInfoReader
{
    /// <inheritdoc />
    public async Task<SchemaVersion?> ReadAsync(string component, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var command = new NpgsqlCommand("SELECT version FROM schema_info WHERE component = @component", connection);
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.AddWithValue("component", component);
                try
                {
                    var text = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
                    return text is null ? null : SchemaVersion.Parse(text);
                }
                catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UndefinedTable)
                {
                    return null;
                }
            }
        }
    }
}

/// <summary>The schema the host found is not one it can run against. The message says what to do.</summary>
public sealed class SchemaVersionMismatchException : InvalidOperationException
{
    /// <summary>Creates the exception with the message that names the remedy.</summary>
    public SchemaVersionMismatchException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    public SchemaVersionMismatchException()
    {
    }

    /// <summary>Creates the exception with an inner exception.</summary>
    public SchemaVersionMismatchException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Stops a host before it starts its work when the database is not at a schema version it can run against
/// (FR-ADM-011): one that was never migrated, one that is older, or one of a newer major version.
/// </summary>
/// <param name="reader">Reads the recorded version.</param>
/// <param name="logger">Where the outcome is logged.</param>
public sealed partial class SchemaVersionGuard(ISchemaInfoReader reader, ILogger<SchemaVersionGuard> logger) : IHostedLifecycleService
{
    /// <summary>The version this host needs. <see cref="RelationalSchema.Current"/> unless a test says otherwise.</summary>
    public SchemaVersion Expected { get; init; } = RelationalSchema.Current;

    /// <summary>How many times the version is read before a failure that may pass (a busy database) stops the host.</summary>
    public const int Attempts = 5;

    /// <summary>How long the guard waits before it reads the version again after a failure that may pass.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The clock the waits are measured on.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Checks the version. Throws <see cref="SchemaVersionMismatchException"/> when the host cannot run against it.</summary>
    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        var found = await ReadAsync(cancellationToken).ConfigureAwait(false);
        if (found is not { } database)
        {
            throw new SchemaVersionMismatchException(
                $"The database has no schema version. Run the migrator (PrismRag.Migrator) against it, then start this host. This host needs schema {Expected}.");
        }

        if (database < Expected)
        {
            throw new SchemaVersionMismatchException(
                $"The database schema is at {database}; this host needs {Expected}. Run the migrator (PrismRag.Migrator) of this release, then start this host.");
        }

        if (database.Major > Expected.Major)
        {
            throw new SchemaVersionMismatchException(
                $"The database schema is at {database}, from a newer release; this host understands {Expected.Major}.x only. Upgrade the host to the release that migrated the database.");
        }

        LogAccepted(logger, database, Expected);
    }

    /// <summary>
    /// Reads the version, again after a failure that may pass: a database that is busy as the host starts (its connect
    /// timeout is 5 s, D-R1-03) does not stop the host at once, as a missing or older schema does (D-R1-36).
    /// </summary>
    private async Task<SchemaVersion?> ReadAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await reader.ReadAsync(RelationalSchema.Component, cancellationToken).ConfigureAwait(false);
            }
            catch (System.Data.Common.DbException exception) when (exception.IsTransient && attempt < Attempts && !cancellationToken.IsCancellationRequested)
            {
                LogRetrying(logger, attempt, Attempts, exception);
                await Task.Delay(RetryDelay, TimeProvider, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public Task StartingAsync(CancellationToken cancellationToken) => CheckAsync(cancellationToken);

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

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "The database schema is at {Found}; this host needs {Expected}")]
    private static partial void LogAccepted(ILogger logger, SchemaVersion found, SchemaVersion expected);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The database schema could not be read (attempt {Attempt} of {Attempts}); it is read again")]
    private static partial void LogRetrying(ILogger logger, int attempt, int attempts, Exception exception);
}
