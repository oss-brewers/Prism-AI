using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;
using Npgsql;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Migrator;

/// <summary>A module whose migrations the migrator applies: its name, its place in the order, and how to make its context.</summary>
/// <param name="Module">The module's name, as in its history table.</param>
/// <param name="Order">Lower first. The infrastructure module, which creates what the others need, is 0.</param>
/// <param name="CreateContext">Makes the module's context on the database, with the migrations assembly set.</param>
internal sealed record MigrationTarget(string Module, int Order, Func<DbContext> CreateContext);

/// <summary>Data the platform needs in every database, applied after the migrations on every run. A seed must be idempotent.</summary>
internal interface ISeed
{
    /// <summary>The seed's name, for the report.</summary>
    string Name { get; }

    /// <summary>Lower first.</summary>
    int Order { get; }

    /// <summary>Applies the seed. Applying it again changes nothing.</summary>
    Task ApplyAsync(NpgsqlConnection connection, CancellationToken cancellationToken);
}

/// <summary>What the migrator was asked to do.</summary>
/// <param name="DryRun">List what would be applied and change nothing.</param>
/// <param name="TargetModule">With <paramref name="TargetMigration"/>: move one module to a given migration, up or down. For development only.</param>
/// <param name="TargetMigration">The migration to move the module to; <c>0</c> undoes them all.</param>
internal sealed record MigrationRunOptions(bool DryRun = false, string? TargetModule = null, string? TargetMigration = null);

/// <summary>What happened to one module.</summary>
/// <param name="Module">The module.</param>
/// <param name="Pending">The migrations that were pending when the run began.</param>
/// <param name="Applied">Whether the run changed the module's schema.</param>
internal sealed record ModuleOutcome(string Module, IReadOnlyList<string> Pending, bool Applied);

/// <summary>What a run did.</summary>
/// <param name="Modules">One entry per module, in the order they were migrated.</param>
/// <param name="Seeds">The seeds applied, in order.</param>
/// <param name="RecordedVersion">The schema version recorded, or null when none was (a dry run, or a run with a target).</param>
internal sealed record MigrationReport(IReadOnlyList<ModuleOutcome> Modules, IReadOnlyList<string> Seeds, SchemaVersion? RecordedVersion);

/// <summary>
/// Applies the migrations of every module in order, then the seeds, then records the schema version in
/// <c>schema_info</c> and takes from the application role what it must not have (ADR-015; design document 02,
/// section 10). Running it again when nothing is pending applies nothing.
/// </summary>
internal sealed partial class MigrationRunner(
    string connectionString,
    IEnumerable<MigrationTarget> targets,
    IEnumerable<ISeed> seeds,
    TimeProvider timeProvider,
    ILogger<MigrationRunner> logger)
{
    private readonly MigrationTarget[] _targets = [.. targets.OrderBy(target => target.Order).ThenBy(target => target.Module, StringComparer.Ordinal)];
    private readonly ISeed[] _seeds = [.. seeds.OrderBy(seed => seed.Order).ThenBy(seed => seed.Name, StringComparer.Ordinal)];

    /// <summary>Runs the migrator.</summary>
    public async Task<MigrationReport> RunAsync(MigrationRunOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.TargetModule is { } module && _targets.All(target => target.Module != module))
        {
            throw new ArgumentException($"There is no module '{module}'. The modules are: {string.Join(", ", _targets.Select(target => target.Module))}.", nameof(options));
        }

        var outcomes = new List<ModuleOutcome>();
        foreach (var target in _targets)
        {
            var context = target.CreateContext();
            await using (context.ConfigureAwait(false))
            {
                var pending = (await context.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToList();
                if (options.DryRun)
                {
                    LogPending(logger, target.Module, pending.Count);
                    outcomes.Add(new ModuleOutcome(target.Module, pending, Applied: false));
                    continue;
                }

                if (options.TargetModule == target.Module)
                {
                    LogTarget(logger, target.Module, options.TargetMigration ?? "the latest");
                    await context.GetService<IMigrator>().MigrateAsync(options.TargetMigration, cancellationToken).ConfigureAwait(false);
                    outcomes.Add(new ModuleOutcome(target.Module, pending, Applied: true));
                    continue;
                }

                if (pending.Count > 0)
                {
                    LogApplying(logger, target.Module, pending.Count);
                    await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
                }

                outcomes.Add(new ModuleOutcome(target.Module, pending, Applied: pending.Count > 0));
            }
        }

        if (options.DryRun)
        {
            return new MigrationReport(outcomes, [], RecordedVersion: null);
        }

        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            var applied = new List<string>();
            foreach (var seed in _seeds)
            {
                await seed.ApplyAsync(connection, cancellationToken).ConfigureAwait(false);
                applied.Add(seed.Name);
            }

            await RestrictHistoryTablesAsync(connection, cancellationToken).ConfigureAwait(false);

            if (options.TargetModule is not null)
            {
                // A module moved to a chosen migration is not at the version this release expects.
                LogNotRecorded(logger);
                return new MigrationReport(outcomes, applied, RecordedVersion: null);
            }

            await RecordVersionAsync(connection, cancellationToken).ConfigureAwait(false);
            return new MigrationReport(outcomes, applied, RelationalSchema.Current);
        }
    }

    private async Task RecordVersionAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var command = new NpgsqlCommand(
            """
            INSERT INTO schema_info (component, version, applied_at) VALUES (@component, @version, @applied_at)
            ON CONFLICT (component) DO UPDATE SET version = EXCLUDED.version, applied_at = EXCLUDED.applied_at
            """,
            connection);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.AddWithValue("component", RelationalSchema.Component);
            command.Parameters.AddWithValue("version", RelationalSchema.Current.ToString());
            command.Parameters.AddWithValue("applied_at", timeProvider.GetUtcNow());
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        LogRecorded(logger, RelationalSchema.Current);
    }

    /// <summary>
    /// The history tables are created by EF Core before a module's first migration runs, so a table created
    /// after the role's default privileges were set gives the role rights it must not have. Only the migrator
    /// reads them.
    /// </summary>
    private async Task RestrictHistoryTablesAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        foreach (var target in _targets)
        {
            var table = MigrationsHistory.TableFor(target.Module);
            var command = new NpgsqlCommand(
                $"""
                DO $restrict$
                BEGIN
                    IF EXISTS (SELECT FROM pg_roles WHERE rolname = '{DatabaseRoles.Application}') AND to_regclass('"{table}"') IS NOT NULL THEN
                        REVOKE ALL ON TABLE "{table}" FROM {DatabaseRoles.Application};
                    END IF;
                END
                $restrict$
                """,
                connection);
            await using (command.ConfigureAwait(false))
            {
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "{Module}: {Count} migration(s) pending; dry run, nothing applied")]
    private static partial void LogPending(ILogger logger, string module, int count);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "{Module}: applying {Count} migration(s)")]
    private static partial void LogApplying(ILogger logger, string module, int count);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "{Module}: moving to {Migration}, as asked; for development only")]
    private static partial void LogTarget(ILogger logger, string module, string migration);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Recorded relational schema version {Version}")]
    private static partial void LogRecorded(ILogger logger, SchemaVersion version);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "A module was moved to a chosen migration, so no schema version is recorded; hosts will refuse to start until the migrator runs without a target")]
    private static partial void LogNotRecorded(ILogger logger);
}

/// <summary>The modules whose migrations the migrator applies, in order.</summary>
internal static class MigrationTargets
{
    /// <summary>Every module, on the given database.</summary>
    public static IReadOnlyList<MigrationTarget> All(string connectionString) =>
    [
        new(InfrastructureModule.Name, 0, () => new InfrastructureDbContext(OptionsFor<InfrastructureDbContext>(connectionString))),
    ];

    private static DbContextOptions<TContext> OptionsFor<TContext>(string connectionString)
        where TContext : PrismRagDbContext =>
        (DbContextOptions<TContext>)new DbContextOptionsBuilder<TContext>()
            .UsePrismRagPostgres<TContext>(connectionString, MigrationsAssembly.Name)
            .Options;
}
