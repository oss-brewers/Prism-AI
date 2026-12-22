using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using Npgsql;
using PrismRag.Infrastructure.Migrations.MySql;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Plugins.Queue.Postgres;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Search.Postgres;
using PrismRag.Plugins.Secrets.DataProtection;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;

namespace PrismRag.Migrator;

/// <summary>
/// A part of the schema the migrator applies: a module's EF Core migrations, or the SQL scripts of a plugin that
/// keeps tables in the platform's database. Each has a history table of its own.
/// </summary>
/// <param name="Module">The module's or the plugin schema's name, as in its history table.</param>
/// <param name="Order">Lower first. The infrastructure module, which creates what the others need, is 0.</param>
/// <param name="CreateContext">Makes the module's context on the database, with the migrations assembly set; null for a plugin's scripts.</param>
internal sealed record MigrationTarget(string Module, int Order, Func<DbContext>? CreateContext)
{
    /// <summary>The scripts of a plugin's schema; null for a module.</summary>
    public IReadOnlyList<PluginSchemaScript>? Scripts { get; init; }

    /// <summary>The target of a plugin's schema.</summary>
    public static MigrationTarget ForPlugin(PluginSchema schema, int order)
    {
        ArgumentNullException.ThrowIfNull(schema);
        return new(schema.Component, order, CreateContext: null) { Scripts = schema.Scripts };
    }
}

/// <summary>Data the platform needs in every database, applied after the migrations on every run. A seed must be idempotent.</summary>
internal interface ISeed
{
    /// <summary>The seed's name, for the report.</summary>
    string Name { get; }

    /// <summary>Lower first.</summary>
    int Order { get; }

    /// <summary>Applies the seed. Applying it again changes nothing.</summary>
    /// <param name="connection">An open connection to the database: PostgreSQL's or, with the relational tier 2, MySQL's.</param>
    /// <param name="cancellationToken">Cancels the seed.</param>
    Task ApplyAsync(DbConnection connection, CancellationToken cancellationToken);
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
/// <param name="RecordedVersion">The schema version recorded, or null when none was (a dry run, a run with a target, or a database a newer release migrated).</param>
internal sealed record MigrationReport(IReadOnlyList<ModuleOutcome> Modules, IReadOnlyList<string> Seeds, SchemaVersion? RecordedVersion)
{
    /// <summary>
    /// The newer minor version of this release's major version the database was at, which the run kept rather than
    /// lower (WP-9.12); null when the database was at this release's version or older.
    /// </summary>
    public SchemaVersion? KeptVersion { get; init; }
}

/// <summary>
/// Applies the migrations of every module in order, then the seeds, then records the schema version in
/// <c>schema_info</c> and takes from the application role what it must not have (ADR-015; design document 02,
/// section 10). Running it again when nothing is pending applies nothing. A database a newer release migrated is never
/// lowered (WP-9.12, FR-ADM-011): one at a newer major version is refused before anything is read or changed, and one at
/// a newer minor version of this release's major version keeps its version, since it already holds every migration this
/// release knows. On MySQL (the relational tier 2, WP-10.3) the same steps run with MySQL's statements; there are no
/// plugin scripts and no history tables to take back from the application role, whose rights are granted on the database.
/// </summary>
internal sealed partial class MigrationRunner(
    string connectionString,
    IEnumerable<MigrationTarget> targets,
    IEnumerable<ISeed> seeds,
    TimeProvider timeProvider,
    ILogger<MigrationRunner> logger,
    RelationalProvider provider = RelationalProvider.Postgres)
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

        if (options.TargetModule is { } scripted && _targets.Single(target => target.Module == scripted).Scripts is not null)
        {
            throw new ArgumentException($"'{scripted}' is the schema of a plugin. Its scripts are applied in order and cannot be moved to a chosen step.", nameof(options));
        }

        var found = await SchemaReaders.For(provider, connectionString).ReadAsync(RelationalSchema.Component, cancellationToken).ConfigureAwait(false);
        if (found is { } newer && newer.Major > RelationalSchema.Current.Major)
        {
            throw new SchemaVersionMismatchException(
                $"The database schema is at {newer}, from a newer release; this migrator applies {RelationalSchema.Current} and changes nothing in a newer major version. Run the migrator of the release that migrated the database, or of a later one.");
        }

        var kept = found is { } recorded && recorded > RelationalSchema.Current ? recorded : (SchemaVersion?)null;
        var outcomes = new List<ModuleOutcome>();
        foreach (var target in _targets)
        {
            if (target.Scripts is { } scripts)
            {
                outcomes.Add(await ApplyScriptsAsync(target.Module, scripts, options.DryRun, cancellationToken).ConfigureAwait(false));
                continue;
            }

            var context = target.CreateContext!();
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

        var connection = OpenConnection();
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            var applied = new List<string>();
            foreach (var seed in _seeds)
            {
                await seed.ApplyAsync(connection, cancellationToken).ConfigureAwait(false);
                applied.Add(seed.Name);
            }

            if (connection is NpgsqlConnection postgres)
            {
                await RestrictHistoryTablesAsync(postgres, cancellationToken).ConfigureAwait(false);
            }

            if (options.TargetModule is not null)
            {
                // A module moved to a chosen migration is not at the version this release expects.
                LogNotRecorded(logger);
                return new MigrationReport(outcomes, applied, RecordedVersion: null);
            }

            if (kept is { } newerMinor)
            {
                // A later release of this major version migrated the database: what this release knows is there, and
                // recording this release's version would make the newer hosts refuse to start.
                LogKept(logger, newerMinor, RelationalSchema.Current);
                return new MigrationReport(outcomes, applied, RecordedVersion: null) { KeptVersion = newerMinor };
            }

            await RecordVersionAsync(connection, cancellationToken).ConfigureAwait(false);
            return new MigrationReport(outcomes, applied, RelationalSchema.Current);
        }
    }

    /// <summary>
    /// Applies the scripts of a plugin's schema that its history table does not list, each in a transaction of its
    /// own that also records it. A transaction-scoped advisory lock keeps two migrators from applying one script twice.
    /// </summary>
    private async Task<ModuleOutcome> ApplyScriptsAsync(string module, IReadOnlyList<PluginSchemaScript> scripts, bool dryRun, CancellationToken cancellationToken)
    {
        var history = MigrationsHistory.TableFor(module);
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var exists = await ScalarAsync(connection, null, $"SELECT to_regclass('\"{history}\"') IS NOT NULL", cancellationToken).ConfigureAwait(false) is true;
            var applied = exists ? await AppliedAsync(connection, null, history, cancellationToken).ConfigureAwait(false) : [];
            var pending = scripts.Select(script => script.Id).Where(id => !applied.Contains(id)).ToList();
            if (dryRun)
            {
                LogPending(logger, module, pending.Count);
                return new ModuleOutcome(module, pending, Applied: false);
            }

            if (pending.Count == 0)
            {
                return new ModuleOutcome(module, pending, Applied: false);
            }

            LogApplying(logger, module, pending.Count);
            await ExecuteAsync(connection, null, $"CREATE TABLE IF NOT EXISTS \"{history}\" (migration_id varchar(150) PRIMARY KEY, product_version varchar(32) NOT NULL)", cancellationToken).ConfigureAwait(false);
            foreach (var script in scripts.Where(script => pending.Contains(script.Id)))
            {
                var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    await ExecuteAsync(connection, transaction, $"SELECT pg_advisory_xact_lock(hashtext('{history}'))", cancellationToken).ConfigureAwait(false);
                    if ((await AppliedAsync(connection, transaction, history, cancellationToken).ConfigureAwait(false)).Contains(script.Id))
                    {
                        continue;
                    }

                    await ExecuteAsync(connection, transaction, script.Sql, cancellationToken).ConfigureAwait(false);
                    var record = new NpgsqlCommand($"INSERT INTO \"{history}\" (migration_id, product_version) VALUES (@id, 'plugin')", connection, transaction);
                    await using (record.ConfigureAwait(false))
                    {
                        record.Parameters.AddWithValue("id", script.Id);
                        await record.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }

                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            return new ModuleOutcome(module, pending, Applied: true);
        }
    }

    private static async Task<HashSet<string>> AppliedAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string history, CancellationToken cancellationToken)
    {
        var command = new NpgsqlCommand($"SELECT migration_id FROM \"{history}\"", connection, transaction);
        await using (command.ConfigureAwait(false))
        {
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                var ids = new HashSet<string>(StringComparer.Ordinal);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    ids.Add(reader.GetString(0));
                }

                return ids;
            }
        }
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, CancellationToken cancellationToken)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        await using (command.ConfigureAwait(false))
        {
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, CancellationToken cancellationToken)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        await using (command.ConfigureAwait(false))
        {
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private DbConnection OpenConnection() => provider == RelationalProvider.MySql
        ? new MySqlConnection(MySqlRelational.ConnectionString(connectionString))
        : new NpgsqlConnection(connectionString);

    private async Task RecordVersionAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            // MySQL keeps no row version of its own: the row's is raised here as the application raises it (MySqlRowVersionInterceptor).
            command.CommandText = provider == RelationalProvider.MySql
                ? """
                  INSERT INTO schema_info (component, version, applied_at, row_version) VALUES (@component, @version, @applied_at, 1)
                  ON DUPLICATE KEY UPDATE version = VALUES(version), applied_at = VALUES(applied_at), row_version = row_version + 1
                  """
                : """
                  INSERT INTO schema_info (component, version, applied_at) VALUES (@component, @version, @applied_at)
                  ON CONFLICT (component) DO UPDATE SET version = EXCLUDED.version, applied_at = EXCLUDED.applied_at
                  """;
            AddParameter(command, "component", RelationalSchema.Component);
            AddParameter(command, "version", RelationalSchema.Current.ToString());
            AddParameter(command, "applied_at", timeProvider.GetUtcNow());
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        LogRecorded(logger, RelationalSchema.Current);
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@" + name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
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

    [LoggerMessage(EventId = 6, Level = LogLevel.Information, Message = "The database schema is at {Found}, from a newer release of this major version; this release's {Current} is not recorded over it")]
    private static partial void LogKept(ILogger logger, SchemaVersion found, SchemaVersion current);
}

/// <summary>The modules whose migrations, and the plugin schemas whose scripts, the migrator applies, in order.</summary>
internal static class MigrationTargets
{
    /// <summary>
    /// Every module and every first-party plugin that keeps tables in the platform's database. A plugin's tables
    /// are created whether or not a host enables it, so that enabling it later needs no migration.
    /// </summary>
    public static IReadOnlyList<MigrationTarget> All(string connectionString) =>
    [
        new(InfrastructureModule.Name, 0, () => new InfrastructureDbContext(OptionsFor<InfrastructureDbContext>(connectionString))),
        new(ModuleContexts.IdentityModule, 10, () => ModuleContexts.Identity(connectionString)),
        new(ModuleContexts.PlatformModule, 20, () => ModuleContexts.Platform(connectionString)),
        new(ModuleContexts.ModelsModule, 30, () => ModuleContexts.Models(connectionString)),
        new(ModuleContexts.KnowledgeModule, 40, () => ModuleContexts.Knowledge(connectionString)),
        new(ModuleContexts.AiRuntimeModule, 50, () => ModuleContexts.AiRuntime(connectionString)),
        new(ModuleContexts.IngestionModule, 60, () => ModuleContexts.Ingestion(connectionString)),
        new(ModuleContexts.ConversationsModule, 70, () => ModuleContexts.Conversations(connectionString)),
        new(ModuleContexts.AgentsModule, 80, () => ModuleContexts.Agents(connectionString)),
        new(ModuleContexts.CompilationModule, 90, () => ModuleContexts.Compilation(connectionString)),
        new(ModuleContexts.MemoryModule, 95, () => ModuleContexts.Memory(connectionString)),
        new(ModuleContexts.RetrievalModule, 97, () => ModuleContexts.Retrieval(connectionString)),
        new(ModuleContexts.ConnectorsModule, 98, () => ModuleContexts.Connectors(connectionString)),
        new(ModuleContexts.ChannelsModule, 99, () => ModuleContexts.Channels(connectionString)),
        MigrationTarget.ForPlugin(QueuePostgresSchema.Schema, 100),
        MigrationTarget.ForPlugin(SecretsSchema.Schema, 110),
        MigrationTarget.ForPlugin(SearchPostgresSchema.Schema, 120),
        MigrationTarget.ForPlugin(PrismWorkflowSchema.Schema, 130),
    ];

    /// <summary>
    /// Every module on MySQL (the relational tier 2, WP-10.3), with the MySQL migrations assembly, in the same order. The
    /// plugins' scripts are PostgreSQL's: a MySQL deployment keeps the job queue, the secret store and the search index in
    /// plugins that bring their own store (design document 02, section 10).
    /// </summary>
    public static IReadOnlyList<MigrationTarget> MySql(string connectionString)
    {
        var orders = All(connectionString).ToDictionary(target => target.Module, target => target.Order, StringComparer.Ordinal);
        return [.. MySqlModuleContexts.All.Select(module => new MigrationTarget(module.Module, orders[module.Module], () => module.Create(connectionString)))];
    }

    /// <summary>The targets of a provider.</summary>
    public static IReadOnlyList<MigrationTarget> For(RelationalProvider provider, string connectionString) =>
        provider == RelationalProvider.MySql ? MySql(connectionString) : All(connectionString);

    private static DbContextOptions<TContext> OptionsFor<TContext>(string connectionString)
        where TContext : PrismRagDbContext =>
        (DbContextOptions<TContext>)new DbContextOptionsBuilder<TContext>()
            .UsePrismRagPostgres<TContext>(connectionString, PrismRag.Infrastructure.Migrations.Postgres.MigrationsAssembly.Name)
            .Options;
}

/// <summary>The schema version reader of each provider.</summary>
internal static class SchemaReaders
{
    /// <summary>The reader of a provider's database.</summary>
    public static ISchemaInfoReader For(RelationalProvider provider, string connectionString) => provider == RelationalProvider.MySql
        ? new MySqlSchemaInfoReader(connectionString)
        : new PostgresSchemaInfoReader(new PersistenceOptions { ConnectionString = connectionString });
}
