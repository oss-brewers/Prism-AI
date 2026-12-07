using System.Collections;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PrismRag.Infrastructure.Migrations.MySql;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Migrator.Tests.MySql;

/// <summary>
/// The modules' data access through EF Core on a migrated MySQL database (WP-10.3): every entity of every module is read,
/// JSON documents and all, the row version keeps a stale write out, the platform's lock and auto-numbered columns work.
/// </summary>
[Trait("Category", "Integration")]
[Collection(MySqlDatabaseCollection.Name)]
public sealed class MySqlPersistenceTests(MySqlFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Queries__every_entity_of_every_module__translate_and_run()
    {
        var database = await server.MigratedDatabaseAsync(Cancellation);
        var read = new List<string>();
        using var system = new SystemScope(new LoggingSystemScopeAuditor(NullLogger<LoggingSystemScopeAuditor>.Instance), TimeProvider.System).Begin("read every table");

        foreach (var (module, create) in MySqlModuleContexts.All)
        {
            await using var context = create(database);
            foreach (var entityType in context.Model.GetEntityTypes().Where(type => !type.IsOwned() && type.GetTableName() is not null && !type.HasSharedClrType))
            {
                var set = (IQueryable)typeof(DbContext).GetMethod(nameof(DbContext.Set), Type.EmptyTypes)!.MakeGenericMethod(entityType.ClrType).Invoke(context, null)!;
                var query = typeof(IWorkspaceOwned).IsAssignableFrom(entityType.ClrType)
                    ? (IQueryable)typeof(WorkspaceFilter).GetMethod(nameof(WorkspaceFilter.AcrossWorkspaces))!.MakeGenericMethod(entityType.ClrType).Invoke(null, [set])!
                    : set;
                var take = typeof(Queryable).GetMethods().Single(method => method.Name == nameof(Queryable.Take) && method.GetParameters()[1].ParameterType == typeof(int)).MakeGenericMethod(entityType.ClrType);
                var limited = (IQueryable)take.Invoke(null, [query, 5])!;
                var rows = new List<object>();
                foreach (var row in (IEnumerable)limited)
                {
                    rows.Add(row);
                }

                read.Add($"{module}:{entityType.GetTableName()}");
            }
        }

        read.Should().HaveCountGreaterThan(90);
        read.Should().Contain("agents:agent_templates");
    }

    [Fact]
    public async Task RowVersion__a_stale_write__is_refused_and_each_save_raises_it()
    {
        var database = await server.CreateDatabaseAsync(Cancellation);
        await MySqlFixture.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);
        await using var first = (InfrastructureDbContext)MySqlModuleContexts.Infrastructure(database);
        await using var second = (InfrastructureDbContext)MySqlModuleContexts.Infrastructure(database);
        var mine = await first.SchemaInfo.SingleAsync(Cancellation);
        var theirs = await second.SchemaInfo.SingleAsync(Cancellation);

        mine.Update("9.1", TimeProvider.System.GetUtcNow());
        await first.SaveChangesAsync(Cancellation);
        theirs.Update("9.2", TimeProvider.System.GetUtcNow());
        var stale = () => second.SaveChangesAsync(Cancellation);

        await stale.Should().ThrowAsync<DbUpdateConcurrencyException>();
        (await MySqlFixture.ScalarAsync(database, "SELECT concat(version, '/', row_version) FROM schema_info", Cancellation)).Should().Be("9.1/2");
        ConcurrencyToken.Of(first, mine).Should().Be(2u);
    }

    [Fact]
    public async Task Lock__the_transaction_lock__holds_a_second_transaction_until_the_first_ends()
    {
        var database = await server.MigratedDatabaseAsync(Cancellation);
        var key = BitConverter.ToInt64(IdFactory.System.NewGuid().ToByteArray());
        var lockSql = MySqlDialect.Instance.AdvisoryTransactionLock("key").Replace("@key", key.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        await using var holder = await MySqlFixture.OpenAsync(database, Cancellation);
        await using var waiter = await MySqlFixture.OpenAsync(database, Cancellation);
        await MySqlFixture.SqlStateOfAsync(waiter, "SET SESSION innodb_lock_wait_timeout = 1", Cancellation);

        await MySqlFixture.SqlStateOfAsync(holder, "START TRANSACTION", Cancellation);
        (await MySqlFixture.SqlStateOfAsync(holder, lockSql, Cancellation)).Should().BeNull();
        await MySqlFixture.SqlStateOfAsync(waiter, "START TRANSACTION", Cancellation);
        var whileHeld = await MySqlFixture.SqlStateOfAsync(waiter, lockSql, Cancellation);
        await MySqlFixture.SqlStateOfAsync(waiter, "ROLLBACK", Cancellation);
        await MySqlFixture.SqlStateOfAsync(holder, "COMMIT", Cancellation);
        var afterwards = await MySqlFixture.SqlStateOfAsync(waiter, lockSql, Cancellation);

        whileHeld.Should().Be("HY000", "a lock wait timeout: the key's row is held until the first transaction ends");
        afterwards.Should().BeNull();
    }

    [Fact]
    public async Task Identity__an_identity_column_of_postgresql__is_numbered_by_mysql()
    {
        var database = await server.MigratedDatabaseAsync(Cancellation);

        var autoIncrement = await MySqlFixture.ColumnAsync(database, "SELECT concat(table_name, '.', column_name) FROM information_schema.columns WHERE table_schema = DATABASE() AND extra LIKE '%auto_increment%' ORDER BY 1", Cancellation);

        autoIncrement.Should().Contain(["outbox_messages.sequence", "ingestion_messages.sequence", "usage_events.id", "webhook_calls.id", "workflow_checkpoints.position", "audit_events.sequence"]);
    }

    [Fact]
    public async Task Email__compares_without_case_as_postgresql_citext_does()
    {
        var database = await server.MigratedDatabaseAsync(Cancellation);
        var lower = $"someone-{IdFactory.System.NewGuid():N}@example.test";
        await using var connection = await MySqlFixture.OpenAsync(database, Cancellation);

        var first = await MySqlFixture.SqlStateOfAsync(connection, User(lower), Cancellation);
        var upper = await MySqlFixture.SqlStateOfAsync(connection, User(lower.ToUpperInvariant()), Cancellation);
        var found = await MySqlFixture.ScalarAsync(database, $"SELECT count(*) FROM users WHERE email = '{lower.ToUpperInvariant()}'", Cancellation);

        first.Should().BeNull();
        upper.Should().Be("23000");
        found.Should().Be("1");
    }

    private static string User(string email) =>
        $"""
        INSERT INTO users (id, email, display_name, status, is_platform_admin, email_confirmed, locale, time_zone, theme, failed_sign_ins, created_at, mfa_state, row_version)
        VALUES ('{IdFactory.System.NewGuid()}', '{email}', 'Someone', 'Active', 0, 1, 'en', 'UTC', 'system', 0, UTC_TIMESTAMP(6), '{"{}"}', 1)
        """;
}
