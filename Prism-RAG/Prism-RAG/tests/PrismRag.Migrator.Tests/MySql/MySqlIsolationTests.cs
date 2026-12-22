using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using PrismRag.Infrastructure.Migrations.MySql;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Migrator.Tests.MySql;

/// <summary>
/// The isolation suite on MySQL (WP-10.3), which has no row-level security. Three layers keep a workspace's rows to it:
/// the query filter keeps reads to the current workspace, the save-time guard refuses to write another's entity, and the
/// triggers of every workspace-owned table refuse, in the database, a write of a row of a workspace other than the
/// session's, from any statement, hand-written SQL included, and from a session that set no scope. The application role
/// cannot remove the triggers.
/// </summary>
[Trait("Category", "Security")]
[Collection(MySqlDatabaseCollection.Name)]
public sealed class MySqlIsolationTests(MySqlFixture server)
{
    private const string Refused = MySqlDialect.RefusedState;

    private static readonly WorkspaceId _a = WorkspaceId.New();
    private static readonly WorkspaceId _b = WorkspaceId.New();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reads__a_scope__sees_its_workspace_rows_only_and_none_outside_a_scope()
    {
        var database = await NotesDatabaseAsync();
        using (System())
        {
            await using var context = Notes(database);
            context.Notes.AddRange(new Note(_a, "a1"), new Note(_a, "a2"), new Note(_b, "b1"));
            await context.SaveChangesAsync(Cancellation);
        }

        List<string> inA, inB, outside;
        using (WorkspaceScope.Begin(_a))
        {
            await using var context = Notes(database);
            inA = await context.Notes.Select(note => note.Text).OrderBy(text => text).ToListAsync(Cancellation);
        }

        using (WorkspaceScope.Begin(_b))
        {
            await using var context = Notes(database);
            inB = await context.Notes.Select(note => note.Text).ToListAsync(Cancellation);
        }

        await using (var context = Notes(database))
        {
            outside = await context.Notes.Select(note => note.Text).ToListAsync(Cancellation);
        }

        inA.Should().Equal("a1", "a2");
        inB.Should().Equal("b1");
        outside.Should().BeEmpty();
    }

    [Fact]
    public async Task Writes__an_entity_of_another_workspace__is_refused_before_it_reaches_the_database()
    {
        var database = await NotesDatabaseAsync();
        Note note;
        using (WorkspaceScope.Begin(_a))
        {
            await using var context = Notes(database);
            note = new Note(default, "stamped");
            context.Notes.Add(note);
            await context.SaveChangesAsync(Cancellation);
        }

        using (WorkspaceScope.Begin(_b))
        {
            await using var context = Notes(database);
            context.Notes.Attach(note);
            note.Text = "changed from b";
            var act = () => context.SaveChangesAsync(Cancellation);

            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*belongs to workspace*");
        }

        note.WorkspaceId.Should().Be(_a, "an entity added without a workspace is stamped with the current one");
    }

    [Fact]
    public async Task Writes__set_based_update_in_another_workspace__changes_none_of_its_rows()
    {
        var database = await NotesDatabaseAsync();
        using (System())
        {
            await using var context = Notes(database);
            context.Notes.Add(new Note(_a, "kept"));
            await context.SaveChangesAsync(Cancellation);
        }

        int changed;
        using (WorkspaceScope.Begin(_b))
        {
            await using var context = Notes(database);
            changed = await context.Notes.ExecuteUpdateAsync(setters => setters.SetProperty(note => note.Text, "overwritten"), Cancellation);
        }

        changed.Should().Be(0);
        (await MySqlFixture.ScalarAsync(database, "SELECT text FROM notes", Cancellation)).Should().Be("kept");
    }

    [Fact]
    public async Task Writes__hand_written_sql_in_another_workspace__is_refused_by_the_database()
    {
        var database = await NotesDatabaseAsync();
        var id = IdFactory.System.NewGuid();
        using (System())
        {
            await using var context = Notes(database);
            await context.Database.ExecuteSqlAsync($"INSERT INTO notes (id, workspace_id, text, row_version) VALUES ({id}, {_a.Value}, {"a"}, 1)", Cancellation);
        }

        using (WorkspaceScope.Begin(_b))
        {
            await using var context = Notes(database);
            var update = () => context.Database.ExecuteSqlAsync($"UPDATE notes SET text = 'from b' WHERE id = {id}", Cancellation);
            var delete = () => context.Database.ExecuteSqlAsync($"DELETE FROM notes WHERE id = {id}", Cancellation);
            var insert = () => context.Database.ExecuteSqlAsync($"INSERT INTO notes (id, workspace_id, text, row_version) VALUES ({IdFactory.System.NewGuid()}, {_a.Value}, {"planted"}, 1)", Cancellation);
            var move = () => context.Database.ExecuteSqlAsync($"UPDATE notes SET workspace_id = {_b.Value} WHERE id = {id}", Cancellation);

            (await update.Should().ThrowAsync<MySqlException>()).Which.SqlState.Should().Be(Refused);
            (await delete.Should().ThrowAsync<MySqlException>()).Which.SqlState.Should().Be(Refused);
            (await insert.Should().ThrowAsync<MySqlException>()).Which.SqlState.Should().Be(Refused);
            (await move.Should().ThrowAsync<MySqlException>()).Which.SqlState.Should().Be(Refused);
        }

        (await MySqlFixture.ScalarAsync(database, "SELECT concat(count(*), ':', min(text), ':', min(workspace_id)) FROM notes", Cancellation)).Should().Be($"1:a:{_a.Value}");
    }

    [Fact]
    public async Task Writes__a_row_moved_into_the_session_workspace__is_refused()
    {
        var database = await NotesDatabaseAsync();
        var id = IdFactory.System.NewGuid();
        using (System())
        {
            await using var context = Notes(database);
            await context.Database.ExecuteSqlAsync($"INSERT INTO notes (id, workspace_id, text, row_version) VALUES ({id}, {_a.Value}, {"a"}, 1)", Cancellation);
        }

        await using var connection = await MySqlFixture.OpenAsync(database, Cancellation);
        await MySqlFixture.SqlStateOfAsync(connection, $"SET @prismrag_workspace_id = '{_b.Value}', @prismrag_scope = ''", Cancellation);

        (await MySqlFixture.SqlStateOfAsync(connection, $"UPDATE notes SET workspace_id = '{_b.Value}' WHERE id = '{id}'", Cancellation)).Should().Be(Refused);
    }

    [Fact]
    public async Task Writes__a_session_that_set_no_scope__writes_nothing_and_the_system_scope_writes_anywhere()
    {
        var database = await server.MigratedDatabaseAsync(Cancellation);
        var workspace = IdFactory.System.NewGuid();
        await using var connection = await MySqlFixture.OpenAsync(database, Cancellation);

        var unset = await MySqlFixture.SqlStateOfAsync(connection, Setting(workspace, "unset"), Cancellation);
        await MySqlFixture.SqlStateOfAsync(connection, "SET @prismrag_workspace_id = '', @prismrag_scope = ''", Cancellation);
        var empty = await MySqlFixture.SqlStateOfAsync(connection, Setting(workspace, "empty"), Cancellation);
        await MySqlFixture.SqlStateOfAsync(connection, $"SET @prismrag_workspace_id = '{workspace}', @prismrag_scope = ''", Cancellation);
        var own = await MySqlFixture.SqlStateOfAsync(connection, Setting(workspace, "own"), Cancellation);
        var other = await MySqlFixture.SqlStateOfAsync(connection, Setting(IdFactory.System.NewGuid(), "other"), Cancellation);
        await MySqlFixture.SqlStateOfAsync(connection, "SET @prismrag_workspace_id = '', @prismrag_scope = 'system'", Cancellation);
        var system = await MySqlFixture.SqlStateOfAsync(connection, Setting(IdFactory.System.NewGuid(), "system"), Cancellation);

        unset.Should().Be(Refused, "a session that never set its workspace is refused, not admitted");
        empty.Should().Be(Refused);
        own.Should().BeNull();
        other.Should().Be(Refused);
        system.Should().BeNull();
    }

    [Fact]
    public async Task Writes__every_guarded_table_of_the_schema__refuses_a_delete_from_another_workspace()
    {
        var database = await server.MigratedDatabaseAsync(Cancellation);
        var tables = await MySqlFixture.ColumnAsync(database, "SELECT DISTINCT event_object_table FROM information_schema.triggers WHERE trigger_schema = DATABASE() AND trigger_name LIKE 'workspace\\_guard\\_delete\\_%' ORDER BY 1", Cancellation);
        var triggers = await MySqlFixture.ColumnAsync(database, "SELECT action_statement FROM information_schema.triggers WHERE trigger_schema = DATABASE() AND trigger_name LIKE 'workspace\\_guard\\_%'", Cancellation);

        tables.Should().HaveCountGreaterThan(60);
        triggers.Should().OnlyContain(body => body.Contains("SIGNAL SQLSTATE '45000'", StringComparison.Ordinal) && body.Contains("@prismrag_workspace_id", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Role__a_login_with_the_application_role__reads_and_writes_rows_but_cannot_remove_a_guard()
    {
        var database = await server.MigratedDatabaseAsync(Cancellation);
        var login = await MySqlFixture.ApplicationLoginAsync(database, "prismrag_isolation_app", Cancellation);
        var workspace = IdFactory.System.NewGuid();
        await using var connection = await MySqlFixture.OpenAsync(login, Cancellation);
        (await MySqlFixture.SqlStateOfAsync(connection, $"SET ROLE `{DatabaseRoles.Application}`; SET @prismrag_workspace_id = '{workspace}', @prismrag_scope = ''", Cancellation)).Should().BeNull();

        var write = await MySqlFixture.SqlStateOfAsync(connection, Setting(workspace, "by the app"), Cancellation);
        var dropTrigger = await MySqlFixture.SqlStateOfAsync(connection, $"DROP TRIGGER `{MySqlDialect.TriggerName("workspace_settings", "insert")}`", Cancellation);
        var alter = await MySqlFixture.SqlStateOfAsync(connection, "ALTER TABLE workspace_settings ADD COLUMN planted int NULL", Cancellation);
        var create = await MySqlFixture.SqlStateOfAsync(connection, "CREATE TABLE planted (id int PRIMARY KEY)", Cancellation);
        var other = await MySqlFixture.SqlStateOfAsync(connection, Setting(IdFactory.System.NewGuid(), "elsewhere"), Cancellation);

        write.Should().BeNull();
        dropTrigger.Should().Be("42000", "the role holds no TRIGGER privilege");
        alter.Should().Be("42000");
        create.Should().Be("42000");
        other.Should().Be(Refused);
    }

    private static IDisposable System() =>
        new SystemScope(new LoggingSystemScopeAuditor(NullLogger<LoggingSystemScopeAuditor>.Instance), TimeProvider.System).Begin("isolation test");

    private static string Setting(Guid workspace, string key) =>
        $"INSERT INTO workspace_settings (workspace_id, `key`, value, updated_at, row_version) VALUES ('{workspace}', '{key}', '{{}}', UTC_TIMESTAMP(6), 1)";

    private static NotesContext Notes(string database) =>
        new(MySqlRelational.OptionsFor<NotesContext>(
            database,
            new WorkspaceStampInterceptor(),
            new RlsConnectionInterceptor(new PersistenceOptions { ConnectionString = database, Provider = RelationalProvider.MySql, ApplicationRole = null })));

    /// <summary>A database with the notes table of <see cref="NotesContext"/>, under the workspace guard.</summary>
    private async Task<string> NotesDatabaseAsync()
    {
        var database = await server.CreateDatabaseAsync(Cancellation);
        await using (var context = Notes(database))
        {
            await context.Database.EnsureCreatedAsync(Cancellation);
        }

        foreach (var statement in MySqlDialect.Instance.EnableWorkspaceRowLevelSecurity("notes"))
        {
            await MySqlFixture.ExecuteAsync(database, statement, Cancellation);
        }

        return database;
    }
}

/// <summary>A module of the isolation suite: one workspace-owned table.</summary>
public sealed class NotesModule : IPersistenceModule
{
    /// <inheritdoc />
    public static string Name => "notes";
}

/// <summary>A workspace-owned entity of the isolation suite.</summary>
public sealed class Note : IWorkspaceOwned
{
    public Note(WorkspaceId workspaceId, string text)
    {
        Id = IdFactory.System.NewGuid();
        WorkspaceId = workspaceId;
        Text = text;
    }

    private Note()
    {
        Text = string.Empty;
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public string Text { get; set; }
}

/// <summary>The context of <see cref="NotesModule"/>, on MySQL with the platform's conventions, filters and interceptors.</summary>
public sealed class NotesContext(DbContextOptions<NotesContext> options) : ModuleDbContext<NotesModule>(options)
{
    public DbSet<Note> Notes => Set<Note>();
}

/// <summary>Maps <see cref="Note"/>.</summary>
public sealed class NoteConfiguration : IEntityTypeConfiguration<Note>
{
    public void Configure(EntityTypeBuilder<Note> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("notes");
        builder.HasKey(note => note.Id);
        builder.Property(note => note.Text).HasMaxLength(200);
    }
}
