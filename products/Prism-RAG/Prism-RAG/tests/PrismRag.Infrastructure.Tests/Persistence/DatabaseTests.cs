using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Infrastructure.Tests.Persistence;

[Trait("Category", "Component")]
[Collection(PersistenceDatabaseCollection.Name)]
public sealed class AuditingInterceptorTests(PostgresFixture server)
{
    private static readonly DateTimeOffset _start = new(2026, 11, 25, 9, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _clock = new(_start);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Insert__auditable_entity__sets_created_and_updated_fields_from_the_fake_clock()
    {
        var database = await TestDatabases.CreateAsync(server);
        var widget = new Widget(WidgetId.New(), "first");

        await using (var context = TestDbContext.Create(database, new AuditingInterceptor(_clock, new FixedActor("user:alice"))))
        {
            context.Widgets.Add(widget);
            await context.SaveChangesAsync(Cancellation);
        }

        await using var reader = TestDbContext.Create(database);
        var stored = await reader.Widgets.SingleAsync(Cancellation);
        stored.CreatedAt.Should().Be(_start);
        stored.UpdatedAt.Should().Be(_start);
        stored.CreatedBy.Should().Be("user:alice");
        stored.UpdatedBy.Should().Be("user:alice");
    }

    [Fact]
    public async Task Update__auditable_entity__sets_updated_fields_and_keeps_created_fields()
    {
        var database = await TestDatabases.CreateAsync(server);
        var id = WidgetId.New();
        await using (var context = TestDbContext.Create(database, new AuditingInterceptor(_clock, new FixedActor("user:alice"))))
        {
            context.Widgets.Add(new Widget(id, "first"));
            await context.SaveChangesAsync(Cancellation);
        }

        _clock.Advance(TimeSpan.FromHours(2));
        await using (var context = TestDbContext.Create(database, new AuditingInterceptor(_clock, new FixedActor("user:bob"))))
        {
            var widget = await context.Widgets.SingleAsync(Cancellation);
            widget.Rename("second", _clock.GetUtcNow());
            await context.SaveChangesAsync(Cancellation);
        }

        await using var reader = TestDbContext.Create(database);
        var stored = await reader.Widgets.SingleAsync(Cancellation);
        stored.Name.Should().Be("second");
        stored.CreatedAt.Should().Be(_start);
        stored.CreatedBy.Should().Be("user:alice");
        stored.UpdatedAt.Should().Be(_start.AddHours(2));
        stored.UpdatedBy.Should().Be("user:bob");
    }

    [Fact]
    public async Task Update__created_fields_changed_in_memory__are_not_written()
    {
        var database = await TestDatabases.CreateAsync(server);
        await using (var context = TestDbContext.Create(database, new AuditingInterceptor(_clock, new FixedActor("user:alice"))))
        {
            context.Widgets.Add(new Widget(WidgetId.New(), "first"));
            await context.SaveChangesAsync(Cancellation);
        }

        await using (var context = TestDbContext.Create(database, new AuditingInterceptor(_clock, new FixedActor("user:mallory"))))
        {
            var widget = await context.Widgets.SingleAsync(Cancellation);
            var entry = context.Entry(widget);
            entry.Property(nameof(Widget.CreatedBy)).CurrentValue = "user:mallory";
            entry.Property(nameof(Widget.CreatedAt)).CurrentValue = _start.AddYears(-10);
            widget.Rename("second", _clock.GetUtcNow());
            await context.SaveChangesAsync(Cancellation);
        }

        await using var reader = TestDbContext.Create(database);
        var stored = await reader.Widgets.SingleAsync(Cancellation);
        stored.CreatedBy.Should().Be("user:alice");
        stored.CreatedAt.Should().Be(_start);
    }

    [Fact]
    public async Task Save__synchronous__stamps_the_same_way()
    {
        var database = await TestDatabases.CreateAsync(server);

        SaveSynchronously(database, new AuditingInterceptor(_clock, new SystemActor()));

        await using var reader = TestDbContext.Create(database);
        var stored = await reader.Widgets.SingleAsync(Cancellation);
        stored.CreatedBy.Should().Be(SystemActor.Identifier);
        stored.CreatedAt.Should().Be(_start);
    }

    // The synchronous save is what this test is about, so it is made outside an async method.
    private static void SaveSynchronously(string database, AuditingInterceptor interceptor)
    {
        using var context = TestDbContext.Create(database, interceptor);
        context.Widgets.Add(new Widget(WidgetId.New(), "first"));
        context.SaveChanges();
    }
}

[Trait("Category", "Component")]
[Collection(PersistenceDatabaseCollection.Name)]
public sealed class ConcurrencyTokenTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Save__stale_update__throws_a_concurrency_exception()
    {
        var database = await SeededAsync();
        await using var first = TestDbContext.Create(database);
        await using var second = TestDbContext.Create(database);
        var mine = await first.Widgets.SingleAsync(Cancellation);
        var theirs = await second.Widgets.SingleAsync(Cancellation);

        theirs.Rename("theirs", TimeProvider.System.GetUtcNow());
        await second.SaveChangesAsync(Cancellation);
        mine.Rename("mine", TimeProvider.System.GetUtcNow());
        var act = () => first.SaveChangesAsync(Cancellation);

        await act.Should().ThrowAsync<DbUpdateConcurrencyException>();
    }

    [Fact]
    public async Task UnitOfWork__stale_update__is_a_precondition_failed_error()
    {
        var database = await SeededAsync();
        await using var first = TestDbContext.Create(database);
        await using var second = TestDbContext.Create(database);
        var mine = await first.Widgets.SingleAsync(Cancellation);
        var theirs = await second.Widgets.SingleAsync(Cancellation);
        theirs.Rename("theirs", TimeProvider.System.GetUtcNow());
        await second.SaveChangesAsync(Cancellation);

        mine.Rename("mine", TimeProvider.System.GetUtcNow());
        var result = await new UnitOfWork<TestDbContext>(first).SaveChangesAsync(Cancellation);

        result.IsFailure.Should().BeTrue();
        result.Error.Kind.Should().Be(ErrorKind.PreconditionFailed);
        result.Error.Code.Should().Be(PersistenceErrors.StaleCode);
        result.Error.Message.Should().Contain(nameof(Widget)).And.Contain("Read it again");
    }

    [Fact]
    public async Task Token__each_update__changes_it()
    {
        var database = await SeededAsync();
        await using var context = TestDbContext.Create(database);
        var widget = await context.Widgets.SingleAsync(Cancellation);
        var before = ConcurrencyToken.Of(context, widget);

        widget.Rename("renamed", TimeProvider.System.GetUtcNow());
        await context.SaveChangesAsync(Cancellation);
        var after = ConcurrencyToken.Of(context, widget);

        before.Should().NotBeNull().And.NotBe(0u);
        after.Should().NotBe(before);
    }

    private async Task<string> SeededAsync()
    {
        var database = await TestDatabases.CreateAsync(server);
        await using var context = TestDbContext.Create(database);
        context.Widgets.Add(new Widget(WidgetId.New(), "original"));
        await context.SaveChangesAsync(Cancellation);
        return database;
    }
}

[Trait("Category", "Component")]
[Collection(PersistenceDatabaseCollection.Name)]
public sealed class JsonColumnTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Document__typed_owned_object__round_trips_through_jsonb()
    {
        var database = await TestDatabases.CreateAsync(server);
        var parent = WidgetId.New();
        var workspace = WorkspaceId.New();
        await using (var context = TestDbContext.Create(database))
        {
            context.Widgets.Add(new Widget(WidgetId.New(), "with settings")
            {
                ParentId = parent,
                Workspace = workspace,
                Settings = new WidgetSettings { MaxItems = 7, DisplayColour = "teal", Limits = new WidgetLimits { HardCap = 99 } },
            });
            await context.SaveChangesAsync(Cancellation);
        }

        await using var reader = TestDbContext.Create(database);
        var stored = await reader.Widgets.SingleAsync(Cancellation);
        stored.ParentId.Should().Be(parent);
        stored.Workspace.Should().Be(workspace);
        stored.Settings.Should().BeEquivalentTo(new WidgetSettings { SchemaVersion = 2, MaxItems = 7, DisplayColour = "teal", Limits = new WidgetLimits { HardCap = 99 } });
    }

    [Fact]
    public async Task Document__stored__is_jsonb_with_schema_version_and_snake_case_keys()
    {
        var database = await TestDatabases.CreateAsync(server);
        await using var context = TestDbContext.Create(database);
        context.Widgets.Add(new Widget(WidgetId.New(), "w") { Settings = new WidgetSettings { MaxItems = 3, Limits = new WidgetLimits { HardCap = 5 } } });
        await context.SaveChangesAsync(Cancellation);

        var type = await context.Database.SqlQueryRaw<string>("SELECT data_type AS \"Value\" FROM information_schema.columns WHERE table_name = 'widgets' AND column_name = 'settings'").SingleAsync(Cancellation);
        var document = await context.Database.SqlQueryRaw<string>("SELECT settings::text AS \"Value\" FROM widgets").SingleAsync(Cancellation);

        type.Should().Be("jsonb");
        document.Should().Contain("\"schema_version\": 2").And.Contain("\"max_items\": 3").And.Contain("\"limits\": {\"hard_cap\": 5}");
    }

    [Fact]
    public async Task Document__absent__is_null()
    {
        var database = await TestDatabases.CreateAsync(server);
        await using (var context = TestDbContext.Create(database))
        {
            context.Widgets.Add(new Widget(WidgetId.New(), "plain"));
            await context.SaveChangesAsync(Cancellation);
        }

        await using var reader = TestDbContext.Create(database);
        (await reader.Widgets.SingleAsync(Cancellation)).Settings.Should().BeNull();
    }
}

[Trait("Category", "Component")]
[Collection(PersistenceDatabaseCollection.Name)]
public sealed class UnitOfWorkTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Save__pending_change__is_saved_and_nothing_is_left_pending()
    {
        var database = await TestDatabases.CreateAsync(server);
        await using var context = TestDbContext.Create(database);
        var unit = new UnitOfWork<TestDbContext>(context);
        context.Widgets.Add(new Widget(WidgetId.New(), "a"));
        var pendingBefore = unit.HasChanges;

        var result = await unit.SaveChangesAsync(Cancellation);

        result.IsSuccess.Should().BeTrue();
        pendingBefore.Should().BeTrue();
        unit.HasChanges.Should().BeFalse();
        await using var reader = TestDbContext.Create(database);
        (await reader.Widgets.CountAsync(Cancellation)).Should().Be(1);
    }

    [Fact]
    public async Task Discard__pending_change__is_forgotten_and_a_later_save_writes_nothing()
    {
        var database = await TestDatabases.CreateAsync(server);
        await using var context = TestDbContext.Create(database);
        var unit = new UnitOfWork<TestDbContext>(context);
        context.Widgets.Add(new Widget(WidgetId.New(), "a"));

        unit.DiscardChanges();
        await unit.SaveChangesAsync(Cancellation);

        unit.HasChanges.Should().BeFalse();
        await using var reader = TestDbContext.Create(database);
        (await reader.Widgets.CountAsync(Cancellation)).Should().Be(0);
    }
}

[Trait("Category", "Component")]
[Collection(PersistenceDatabaseCollection.Name)]
public sealed class SchemaVersionGuardTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public async Task Start__same_major_at_or_after__starts(int minorsAfter)
    {
        var recorded = new SchemaVersion(RelationalSchema.Current.Major, RelationalSchema.Current.Minor + minorsAfter);
        var guard = await GuardAsync(recorded.ToString());

        await guard.StartingAsync(Cancellation);
    }

    [Fact]
    public async Task Start__older_database__fails_saying_run_the_migrator()
    {
        var guard = await GuardAsync("1.0", expected: new SchemaVersion(1, 2));

        var act = () => guard.StartingAsync(Cancellation);

        (await act.Should().ThrowAsync<SchemaVersionMismatchException>()).WithMessage("*at 1.0; this host needs 1.2. Run the migrator*");
    }

    [Fact]
    public async Task Start__newer_major__fails_saying_upgrade_the_host()
    {
        var guard = await GuardAsync("2.0");

        var act = () => guard.StartingAsync(Cancellation);

        (await act.Should().ThrowAsync<SchemaVersionMismatchException>()).WithMessage("*at 2.0, from a newer release*Upgrade the host*");
    }

    [Fact]
    public async Task Start__no_schema_info_table__fails_saying_run_the_migrator()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        var guard = new SchemaVersionGuard(new PostgresSchemaInfoReader(new PersistenceOptions { ConnectionString = database }), NullLogger<SchemaVersionGuard>.Instance);

        var act = () => guard.StartingAsync(Cancellation);

        (await act.Should().ThrowAsync<SchemaVersionMismatchException>()).WithMessage("*no schema version. Run the migrator*");
    }

    [Fact]
    public async Task Start__no_relational_row__fails_saying_run_the_migrator()
    {
        var guard = await GuardAsync(recorded: null);

        var act = () => guard.StartingAsync(Cancellation);

        await act.Should().ThrowAsync<SchemaVersionMismatchException>().WithMessage("*no schema version*");
    }

    [Fact]
    public async Task Lifecycle__other_steps__do_nothing()
    {
        var guard = await GuardAsync("1.0");

        await guard.StartAsync(Cancellation);
        await guard.StartedAsync(Cancellation);
        await guard.StoppingAsync(Cancellation);
        await guard.StopAsync(Cancellation);
        await guard.StoppedAsync(Cancellation);
    }

    [Fact]
    public async Task Start__a_database_too_busy_to_answer__is_asked_again__and_a_lasting_failure_stops_the_host()
    {
        // D-R1-36: hosts started side by side met the 5 s connect timeout of D-R1-03 on a busy server and stopped.
        var busy = new FlakyReader(failures: SchemaVersionGuard.Attempts - 1, RelationalSchema.Current);
        var lasting = new FlakyReader(failures: SchemaVersionGuard.Attempts, RelationalSchema.Current);
        SchemaVersionGuard Guard(ISchemaInfoReader reader) => new(reader, NullLogger<SchemaVersionGuard>.Instance) { RetryDelay = TimeSpan.Zero };

        await Guard(busy).StartingAsync(Cancellation);
        var act = () => Guard(lasting).StartingAsync(Cancellation);

        busy.Reads.Should().Be(SchemaVersionGuard.Attempts);
        await act.Should().ThrowAsync<NpgsqlException>();
        lasting.Reads.Should().Be(SchemaVersionGuard.Attempts);
    }

    [Fact]
    public void Exception__constructors__keep_message_and_cause()
    {
        var inner = new InvalidOperationException("inner");

        new SchemaVersionMismatchException().Message.Should().NotBeEmpty();
        new SchemaVersionMismatchException("m", inner).InnerException.Should().BeSameAs(inner);
    }

    private async Task<SchemaVersionGuard> GuardAsync(string? recorded, SchemaVersion? expected = null)
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        var connection = new NpgsqlConnection(database);
        await using (connection)
        {
            await connection.OpenAsync(Cancellation);
            await using var create = new NpgsqlCommand("CREATE TABLE schema_info (component varchar(100) PRIMARY KEY, version varchar(20) NOT NULL, applied_at timestamptz NOT NULL)", connection);
            await create.ExecuteNonQueryAsync(Cancellation);
            if (recorded is not null)
            {
                await using var insert = new NpgsqlCommand("INSERT INTO schema_info VALUES ('relational', @version, now())", connection);
                insert.Parameters.AddWithValue("version", recorded);
                await insert.ExecuteNonQueryAsync(Cancellation);
            }
        }

        return new SchemaVersionGuard(new PostgresSchemaInfoReader(new PersistenceOptions { ConnectionString = database }), NullLogger<SchemaVersionGuard>.Instance)
        {
            Expected = expected ?? RelationalSchema.Current,
        };
    }

    /// <summary>A reader whose first reads time out, as a busy server's do, and which then answers.</summary>
    private sealed class FlakyReader(int failures, SchemaVersion version) : ISchemaInfoReader
    {
        public int Reads { get; private set; }

        public Task<SchemaVersion?> ReadAsync(string component, CancellationToken cancellationToken) =>
            ++Reads <= failures
                ? throw new NpgsqlException("The operation has timed out", new TimeoutException())
                : Task.FromResult<SchemaVersion?>(version);
    }
}
