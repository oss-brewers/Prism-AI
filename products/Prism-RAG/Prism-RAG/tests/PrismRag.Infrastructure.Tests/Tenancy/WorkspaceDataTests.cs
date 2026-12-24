using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Infrastructure.Tests.Persistence;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Infrastructure.Tests.Tenancy;

/// <summary>Set-up shared by the tenancy tests: a database with notes of two workspaces.</summary>
internal static class TenancyDatabase
{
    public static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static async Task<string> CreateAsync(PostgresFixture server, bool rowLevelSecurity)
    {
        var database = await TestDatabases.CreateAsync(server);
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Cancellation);
        var statements = new List<string>
        {
            // The migration creates the role; these tests build their tables without migrations.
            $"DO $$ BEGIN CREATE ROLE {DatabaseRoles.Application} NOLOGIN; EXCEPTION WHEN duplicate_object OR unique_violation THEN NULL; END $$",
            $"GRANT USAGE ON SCHEMA public TO {DatabaseRoles.Application}",
            $"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {DatabaseRoles.Application}",
        };
        if (rowLevelSecurity)
        {
            statements.AddRange(PostgresDialect.Instance.EnableWorkspaceRowLevelSecurity("notes"));
        }

        foreach (var statement in statements)
        {
            await using var command = new NpgsqlCommand(statement, connection);
            await command.ExecuteNonQueryAsync(Cancellation);
        }

        return database;
    }

    /// <summary>Writes a note of each workspace directly, as the owner, past every layer.</summary>
    public static async Task SeedAsync(string database, WorkspaceId a, WorkspaceId b)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand("INSERT INTO notes (id, text, workspace_id) VALUES (gen_random_uuid(), 'of a', @a), (gen_random_uuid(), 'of b', @b)", connection);
        command.Parameters.AddWithValue("a", a.Value);
        command.Parameters.AddWithValue("b", b.Value);
        await command.ExecuteNonQueryAsync(Cancellation);
    }

    public static TestDbContext Context(string database, bool rowLevelSecurity) =>
        rowLevelSecurity
            ? TestDbContext.Create(database, new WorkspaceStampInterceptor(), new RlsConnectionInterceptor(new PersistenceOptions { ConnectionString = database }))
            : TestDbContext.Create(database, new WorkspaceStampInterceptor());
}

/// <summary>The application layer on its own: the table has no row-level security, so the filter and the stamping are all there is.</summary>
[Trait("Category", "Component")]
[Collection(PersistenceDatabaseCollection.Name)]
public sealed class WorkspaceFilterTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TenancyDatabase.Cancellation;

    private readonly WorkspaceId _a = WorkspaceId.New();
    private readonly WorkspaceId _b = WorkspaceId.New();

    [Fact]
    public async Task Query__in_a_scope__returns_only_the_current_workspace_rows()
    {
        var database = await SeededAsync();
        await using var context = TenancyDatabase.Context(database, rowLevelSecurity: false);

        using (WorkspaceScope.Begin(_a))
        {
            (await context.Notes.Select(note => note.Text).ToListAsync(Cancellation)).Should().Equal("of a");
        }

        using (WorkspaceScope.Begin(_b))
        {
            (await context.Notes.Select(note => note.Text).ToListAsync(Cancellation)).Should().ContainSingle().Which.Should().Be("of b", "the filter reads the workspace when the query runs, not when the model was built");
        }
    }

    [Fact]
    public async Task Query__no_scope__returns_nothing()
    {
        var database = await SeededAsync();
        await using var context = TenancyDatabase.Context(database, rowLevelSecurity: false);

        (await context.Notes.CountAsync(Cancellation)).Should().Be(0);
    }

    [Fact]
    public async Task AcrossWorkspaces__outside_a_system_scope__throws()
    {
        var database = await SeededAsync();
        await using var context = TenancyDatabase.Context(database, rowLevelSecurity: false);
        using var scope = WorkspaceScope.Begin(_a);

        var act = () => context.Notes.AcrossWorkspaces();

        act.Should().Throw<InvalidOperationException>().WithMessage("*system scope*");
    }

    [Fact]
    public async Task AcrossWorkspaces__in_a_system_scope__returns_every_workspace_rows()
    {
        var database = await SeededAsync();
        await using var context = TenancyDatabase.Context(database, rowLevelSecurity: false);
        using var scope = new SystemScope(new LoggingSystemScopeAuditor(NullLogger<LoggingSystemScopeAuditor>.Instance), TimeProvider.System).Begin("test");

        (await context.Notes.CountAsync(Cancellation)).Should().Be(0, "a system scope does not drop the filter on its own");
        (await context.Notes.AcrossWorkspaces().CountAsync(Cancellation)).Should().Be(2);
    }

    [Fact]
    public void IgnoreQueryFilters__is_a_banned_api()
    {
        var banned = File.ReadAllText(Path.Combine(SolutionRoot(), "build", "analyzers", "BannedSymbols.txt"));

        banned.Should().Contain("M:Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters``1(System.Linq.IQueryable{``0});")
            .And.Contain("M:Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters``1(System.Linq.IQueryable{``0},System.Collections.Generic.IReadOnlyCollection{System.String});");
    }

    [Fact]
    public async Task Insert__in_a_scope__stamps_the_workspace()
    {
        var database = await TenancyDatabase.CreateAsync(server, rowLevelSecurity: false);
        await using var context = TenancyDatabase.Context(database, rowLevelSecurity: false);
        var note = new Note(IdFactory.System.NewGuid(), "new");

        using (WorkspaceScope.Begin(_a))
        {
            context.Notes.Add(note);
            await context.SaveChangesAsync(Cancellation);
        }

        note.WorkspaceId.Should().Be(_a);
    }

    [Fact]
    public async Task Insert__no_scope__throws()
    {
        var database = await TenancyDatabase.CreateAsync(server, rowLevelSecurity: false);
        await using var context = TenancyDatabase.Context(database, rowLevelSecurity: false);
        context.Notes.Add(new Note(IdFactory.System.NewGuid(), "orphan"));

        var act = () => context.SaveChangesAsync(Cancellation);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*no workspace scope is open*");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Save__entity_of_another_workspace__throws(bool modify)
    {
        var database = await TenancyDatabase.CreateAsync(server, rowLevelSecurity: false);
        await using var context = TenancyDatabase.Context(database, rowLevelSecurity: false);
        using var scope = WorkspaceScope.Begin(_a);
        var foreign = new Note(IdFactory.System.NewGuid(), "of b") { WorkspaceId = _b };
        if (modify)
        {
            context.Notes.Attach(foreign);
            foreign.Text = "changed";
        }
        else
        {
            context.Notes.Add(foreign);
        }

        var act = () => context.SaveChangesAsync(Cancellation);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage($"*belongs to workspace {_b}*current workspace is {_a}*");
    }

    [Fact]
    public async Task Save__entity_without_a_scope_but_with_a_workspace__throws()
    {
        var database = await TenancyDatabase.CreateAsync(server, rowLevelSecurity: false);
        await using var context = TenancyDatabase.Context(database, rowLevelSecurity: false);
        context.Notes.Add(new Note(IdFactory.System.NewGuid(), "of b") { WorkspaceId = _b });

        var act = () => context.SaveChangesAsync(Cancellation);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*no workspace scope is open*");
    }

    [Fact]
    public async Task Save__in_a_system_scope__may_write_any_workspace_it_names()
    {
        var database = await TenancyDatabase.CreateAsync(server, rowLevelSecurity: false);
        await using var context = TenancyDatabase.Context(database, rowLevelSecurity: false);
        using var scope = new SystemScope(new LoggingSystemScopeAuditor(NullLogger<LoggingSystemScopeAuditor>.Instance), TimeProvider.System).Begin("test");
        context.Notes.Add(new Note(IdFactory.System.NewGuid(), "of b") { WorkspaceId = _b });

        await context.SaveChangesAsync(Cancellation);

        (await context.Notes.AcrossWorkspaces().SingleAsync(Cancellation)).WorkspaceId.Should().Be(_b);
    }

    [Fact]
    public async Task Save__synchronous__checks_the_same_way()
    {
        var database = await TenancyDatabase.CreateAsync(server, rowLevelSecurity: false);
        await using var context = TenancyDatabase.Context(database, rowLevelSecurity: false);
        using var scope = WorkspaceScope.Begin(_a);
        context.Notes.Add(new Note(IdFactory.System.NewGuid(), "of b") { WorkspaceId = _b });

        var act = () => SaveSynchronously(context);

        act.Should().Throw<InvalidOperationException>().WithMessage($"*belongs to workspace {_b}*");
    }

    // The synchronous save is what the test is about, so it is made outside an async method.
    private static void SaveSynchronously(TestDbContext context) => context.SaveChanges();

    private async Task<string> SeededAsync()
    {
        var database = await TenancyDatabase.CreateAsync(server, rowLevelSecurity: false);
        await TenancyDatabase.SeedAsync(database, _a, _b);
        return database;
    }

    private static string SolutionRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "PrismRag.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The solution root was not found.");
    }
}

/// <summary>
/// The database layer on its own: raw SQL, which no query filter touches, against a table with row-level
/// security, on a connection that has taken the application role.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PersistenceDatabaseCollection.Name)]
public sealed class RowLevelSecurityTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TenancyDatabase.Cancellation;

    private readonly WorkspaceId _a = WorkspaceId.New();
    private readonly WorkspaceId _b = WorkspaceId.New();

    [Fact]
    public async Task RawSql__without_the_session_setting__returns_zero_rows()
    {
        var database = await SeededAsync();
        await using var connection = await AsApplicationAsync(database, workspace: null);

        (await ScalarAsync(connection, "SELECT count(*) FROM notes")).Should().Be(0L);
    }

    [Fact]
    public async Task RawSql__with_workspace_a__cannot_read_or_update_b_rows()
    {
        var database = await SeededAsync();
        await using var connection = await AsApplicationAsync(database, _a);

        (await ScalarAsync(connection, "SELECT count(*) FROM notes")).Should().Be(1L);
        (await ScalarAsync(connection, $"SELECT count(*) FROM notes WHERE workspace_id = '{_b.Value}'")).Should().Be(0L);
        (await ExecuteAsync(connection, $"UPDATE notes SET text = 'stolen' WHERE workspace_id = '{_b.Value}'")).Should().Be(0);
        (await ExecuteAsync(connection, "DELETE FROM notes WHERE text = 'of b'")).Should().Be(0);
    }

    [Fact]
    public async Task Insert__with_a_mismatched_workspace__is_rejected_by_the_policy()
    {
        var database = await SeededAsync();
        await using var connection = await AsApplicationAsync(database, _a);

        var state = await SqlStateOfAsync(connection, $"INSERT INTO notes (id, text, workspace_id) VALUES (gen_random_uuid(), 'planted', '{_b.Value}')");

        state.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task ApplicationRole__cannot_disable_the_policy()
    {
        var database = await SeededAsync();
        await using var connection = await AsApplicationAsync(database, _a);

        (await SqlStateOfAsync(connection, "ALTER TABLE notes DISABLE ROW LEVEL SECURITY")).Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        (await SqlStateOfAsync(connection, "DROP POLICY workspace_isolation ON notes")).Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        await ExecuteAsync(connection, "SET row_security = off");
        (await SqlStateOfAsync(connection, "SELECT count(*) FROM notes")).Should().Be(PostgresErrorCodes.InsufficientPrivilege, "with row security off a query the policy would filter fails rather than seeing everything");
    }

    [Fact]
    public async Task EfQuery__through_the_interceptor__takes_the_role_and_the_workspace_of_the_scope()
    {
        var database = await SeededAsync();
        await using var context = TenancyDatabase.Context(database, rowLevelSecurity: true);

        using (WorkspaceScope.Begin(_a))
        {
            // Raw SQL skips the query filter: what comes back is what the database lets through.
            (await context.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM notes").SingleAsync(Cancellation)).Should().Be(1);
            (await context.Database.SqlQueryRaw<string>("SELECT current_user AS \"Value\"").SingleAsync(Cancellation)).Should().Be(DatabaseRoles.Application);
            (await context.Notes.Select(note => note.Text).ToListAsync(Cancellation)).Should().Equal("of a");
        }

        (await context.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM notes").SingleAsync(Cancellation)).Should().Be(0, "outside a scope the session admits no workspace");
    }

    [Fact]
    public async Task SystemScope__session__can_read_across_workspaces_and_is_audited()
    {
        var database = await SeededAsync();
        await using var context = TenancyDatabase.Context(database, rowLevelSecurity: true);
        var auditor = new CountingAuditor();

        using (new SystemScope(auditor, TimeProvider.System).Begin("reindex everything"))
        {
            (await context.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM notes").SingleAsync(Cancellation)).Should().Be(2);
            (await context.Notes.AcrossWorkspaces().CountAsync(Cancellation)).Should().Be(2);
        }

        auditor.Reasons.Should().Equal("reindex everything");
    }

    [Fact]
    public async Task Interceptor__no_role_configured__keeps_the_login()
    {
        var database = await SeededAsync();
        await using var context = TestDbContext.Create(database, new RlsConnectionInterceptor(new PersistenceOptions { ConnectionString = database, ApplicationRole = null }));

        (await context.Database.SqlQueryRaw<string>("SELECT current_user AS \"Value\"").SingleAsync(Cancellation)).Should().NotBe(DatabaseRoles.Application);
    }

    [Fact]
    public async Task Interceptor__synchronous_open__sets_the_session_too()
    {
        var database = await SeededAsync();
        await using var context = TenancyDatabase.Context(database, rowLevelSecurity: true);
        using var scope = WorkspaceScope.Begin(_a);

        CountSynchronously(context).Should().Be(1);
    }

    private static int CountSynchronously(TestDbContext context) => context.Notes.Count();

    private async Task<string> SeededAsync()
    {
        var database = await TenancyDatabase.CreateAsync(server, rowLevelSecurity: true);
        await TenancyDatabase.SeedAsync(database, _a, _b);
        return database;
    }

    private static async Task<NpgsqlConnection> AsApplicationAsync(string database, WorkspaceId? workspace)
    {
        var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(PostgresDialect.Instance.SessionScope(DatabaseRoles.Application, "workspace", "scope"), connection);
        command.Parameters.AddWithValue("workspace", workspace?.Value.ToString() ?? string.Empty);
        command.Parameters.AddWithValue("scope", string.Empty);
        await command.ExecuteNonQueryAsync(Cancellation);
        return connection;
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Cancellation);
    }

    private static async Task<int> ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteNonQueryAsync(Cancellation);
    }

    private static async Task<string?> SqlStateOfAsync(NpgsqlConnection connection, string sql)
    {
        try
        {
            await ExecuteAsync(connection, sql);
            return null;
        }
        catch (PostgresException exception)
        {
            return exception.SqlState;
        }
    }

    private sealed class CountingAuditor : ISystemScopeAuditor
    {
        public List<string> Reasons { get; } = [];

        public void Opened(string reason, WorkspaceId? workspace, UserId? user, DateTimeOffset at) => Reasons.Add(reason);
    }
}
