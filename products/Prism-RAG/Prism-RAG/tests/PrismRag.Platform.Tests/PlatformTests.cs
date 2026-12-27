using PrismRag.Abstractions.Operations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Platform.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Platform.Tests;

[CollectionDefinition(Name)]
public sealed class PlatformDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Platform database";
}

/// <summary>The Platform module on a database migrated as the migrator migrates it, with a fake clock and the tests' settings.</summary>
internal sealed class PlatformHarness : IAsyncDisposable
{
    public static readonly SettingKey<int> Limit = new("tests.limit", 5, SettingScope.Both, "A limit for the tests.", value => value > 0 ? null : "Choose a positive number.");

    public static readonly SettingKey<string> PlatformOnly = new("tests.platform_only", "a", SettingScope.Platform, "A setting only the platform has.");

    private PlatformHarness(string database, ServiceProvider services, FakeTimeProvider time)
    {
        Database = database;
        Services = services;
        Time = time;
    }

    public string Database { get; }

    public ServiceProvider Services { get; }

    public FakeTimeProvider Time { get; }

    public SettingsService Settings => Services.GetRequiredService<SettingsService>();

    public static async Task<string> MigratedDatabaseAsync(PostgresFixture server)
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using (var infrastructure = new InfrastructureDbContext((DbContextOptions<InfrastructureDbContext>)new DbContextOptionsBuilder<InfrastructureDbContext>().UsePrismRagPostgres<InfrastructureDbContext>(database, MigrationsAssembly.Name).Options))
        {
            await infrastructure.Database.MigrateAsync(TestContext.Current.CancellationToken);
        }

        await using (var platform = ModuleContexts.Platform(database))
        {
            await platform.Database.MigrateAsync(TestContext.Current.CancellationToken);
        }

        return database;
    }

    public static async Task<PlatformHarness> CreateAsync(PostgresFixture server) => ForDatabase(await MigratedDatabaseAsync(server));

    public static PlatformHarness ForDatabase(string database, Action<IServiceCollection>? configure = null)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 26, 9, 0, 0, TimeSpan.Zero));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:prismrag"] = database }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(time);
        services.AddPrismRagTenancy();
        services.AddPrismRagPersistence(configuration, checkSchemaVersion: false);
        services.AddPlatformModule();
        services.AddSetting(Limit);
        services.AddSetting(PlatformOnly);
        configure?.Invoke(services);
        return new PlatformHarness(database, services.BuildServiceProvider(), time);
    }

    public async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Runs a statement as the database's owner, who is not the application role.</summary>
    public async Task<string?> OwnerExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        try
        {
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            return null;
        }
        catch (PostgresException exception)
        {
            return exception.SqlState;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        using var connection = new NpgsqlConnection(Database);
        NpgsqlConnection.ClearPool(connection);
    }
}

[Collection(PlatformDatabaseCollection.Name)]
public sealed class SettingsTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Get__nothing_set__is_the_default()
    {
        await using var platform = await PlatformHarness.CreateAsync(server);

        (await platform.Settings.GetAsync(PlatformHarness.Limit, null, Cancellation)).Should().Be(5);
        (await platform.Settings.GetAsync(PlatformHarness.Limit, WorkspaceId.New(), Cancellation)).Should().Be(5);
    }

    [Fact]
    public async Task Set__then_get__is_the_value_set__and_the_platforms_value_is_listed()
    {
        await using var platform = await PlatformHarness.CreateAsync(server);

        (await platform.Settings.SetAsync(PlatformHarness.Limit, 7, null, Cancellation)).IsSuccess.Should().BeTrue();
        (await platform.Settings.SetAsync(PlatformHarness.Limit, 8, null, Cancellation)).IsSuccess.Should().BeTrue();

        (await platform.Settings.GetAsync(PlatformHarness.Limit, null, Cancellation)).Should().Be(8);
        (await platform.Settings.PlatformValueAsync(PlatformHarness.Limit.Name, Cancellation)).Should().Be("8");
    }

    [Fact]
    public async Task Workspace_value__wins_over_the_platforms__in_that_workspace_only()
    {
        await using var platform = await PlatformHarness.CreateAsync(server);
        var workspace = WorkspaceId.New();
        await platform.Settings.SetAsync(PlatformHarness.Limit, 7, null, Cancellation);

        (await platform.Settings.SetAsync(PlatformHarness.Limit, 9, workspace, Cancellation)).IsSuccess.Should().BeTrue();
        await platform.Settings.SetAsync(PlatformHarness.Limit, 10, workspace, Cancellation);

        (await platform.Settings.GetAsync(PlatformHarness.Limit, workspace, Cancellation)).Should().Be(10);
        (await platform.Settings.GetAsync(PlatformHarness.Limit, WorkspaceId.New(), Cancellation)).Should().Be(7);
        (await platform.CountAsync("SET ROLE prismrag_app; SELECT count(*) FROM tenant_settings")).Should().Be(0, "row-level security shows the application no workspace's rows without a workspace");
        (await platform.CountAsync("SELECT count(*) FROM tenant_settings")).Should().Be(1, "the owner sees the row");
    }

    [Fact]
    public async Task Change__evicts_the_cache_of_another_host()
    {
        await using var first = await PlatformHarness.CreateAsync(server);
        await using var second = PlatformHarness.ForDatabase(first.Database);
        var listener = second.Services.GetServices<IHostedService>().OfType<SettingsChangeListener>().Single();
        await listener.StartAsync(Cancellation);
        await listener.Listening.WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
        (await second.Settings.GetAsync(PlatformHarness.Limit, null, Cancellation)).Should().Be(5, "the default, now cached");

        await first.Settings.SetAsync(PlatformHarness.Limit, 42, null, Cancellation);

        await Eventually.BecomesTrueAsync(async () => await second.Settings.GetAsync(PlatformHarness.Limit, null, Cancellation) == 42, "the other host was notified", TimeSpan.FromSeconds(5), Cancellation);
        await listener.StopAsync(Cancellation);
    }

    [Fact]
    public async Task Cached_value__is_kept_for_five_minutes_without_a_notification()
    {
        await using var platform = await PlatformHarness.CreateAsync(server);
        await platform.Settings.GetAsync(PlatformHarness.Limit, null, Cancellation);
        await platform.OwnerExecuteAsync("INSERT INTO platform_settings (key, value, updated_at) VALUES ('tests.limit', '11', now())");

        var cached = await platform.Settings.GetAsync(PlatformHarness.Limit, null, Cancellation);
        platform.Time.Advance(TimeSpan.FromMinutes(5));
        var fresh = await platform.Settings.GetAsync(PlatformHarness.Limit, null, Cancellation);

        cached.Should().Be(5);
        fresh.Should().Be(11);
    }

    [Fact]
    public async Task Set__an_invalid_value_the_wrong_scope_or_an_unknown_setting__is_refused()
    {
        await using var platform = await PlatformHarness.CreateAsync(server);

        var invalid = await platform.Settings.SetAsync(PlatformHarness.Limit, 0, null, Cancellation);
        var scope = await platform.Settings.SetAsync(PlatformHarness.PlatformOnly, "b", WorkspaceId.New(), Cancellation);
        var unknown = await platform.Settings.SetAsync(new SettingKey<int>("tests.unknown", 1, SettingScope.Platform, "Not registered."), 2, null, Cancellation);

        invalid.Error.Should().BeOfType<ValidationError>().Which.Code.Should().Be(SettingErrorCodes.Invalid);
        scope.Error.Code.Should().Be(SettingErrorCodes.WrongScope);
        unknown.Error.Code.Should().Be(SettingErrorCodes.Unknown);
        (await platform.Settings.GetAsync(PlatformHarness.Limit, null, Cancellation)).Should().Be(5);
    }

    [Fact]
    public void Key__checks_values_of_its_type__and_parses_notification_payloads()
    {
        ISettingKey key = PlatformHarness.Limit;
        var workspace = WorkspaceId.New();

        key.Check(3).Should().BeNull();
        key.Check(-1).Should().NotBeNull();
        key.Check("three").Should().Contain("Int32");
        SettingsService.Parse(SettingsService.Payload("a.b", workspace)).Should().Be(("a.b", (WorkspaceId?)workspace));
        SettingsService.Parse(SettingsService.Payload("a.b", null)).Should().Be(("a.b", (WorkspaceId?)null));
    }
}

[Collection(PlatformDatabaseCollection.Name)]
public sealed class OperationTrackerTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Operation__is_started_reports_progress_and_completes()
    {
        await using var platform = await PlatformHarness.CreateAsync(server);
        var workspace = WorkspaceId.New();
        using var _ = WorkspaceScope.Begin(workspace, UserId.New());
        await using var scope = platform.Services.CreateAsyncScope();
        var tracker = scope.ServiceProvider.GetRequiredService<OperationTracker>();

        var id = await tracker.StartAsync("workspace.delete", "workspace:w1", Cancellation);
        await tracker.ReportAsync(id, 40, "Removing datasets", Cancellation);
        var running = await tracker.FindAsync(id, Cancellation);
        await tracker.CompleteAsync(id, "{\"removed\":3}", Cancellation);
        await tracker.ReportAsync(id, 10, "too late", Cancellation);
        var done = await tracker.FindAsync(id, Cancellation);

        running.Should().BeEquivalentTo(new { Status = "running", Progress = 40, Message = "Removing datasets", Resource = "workspace:w1" });
        done.Should().BeEquivalentTo(new { Status = "succeeded", Progress = 100, Message = "Removing datasets", Result = "{\"removed\": 3}" });
    }

    [Fact]
    public async Task Operation__that_fails__records_its_error()
    {
        await using var platform = await PlatformHarness.CreateAsync(server);
        using var _ = WorkspaceScope.Begin(WorkspaceId.New());
        await using var scope = platform.Services.CreateAsyncScope();
        var tracker = scope.ServiceProvider.GetRequiredService<IOperationTracker>();

        var id = await tracker.StartAsync("import", null, Cancellation);
        await tracker.FailAsync(id, Error.Conflict("import.duplicate", "The file was imported already."), Cancellation);
        await tracker.CompleteAsync(id, null, Cancellation);

        (await scope.ServiceProvider.GetRequiredService<OperationTracker>().FindAsync(id, Cancellation)).Should().BeEquivalentTo(new { Status = "failed", ErrorCode = "import.duplicate", ErrorMessage = "The file was imported already." });
    }

    [Fact]
    public async Task Operation__is_visible_only_in_its_workspace__and_needs_one_to_start()
    {
        await using var platform = await PlatformHarness.CreateAsync(server);
        Guid id;
        using (WorkspaceScope.Begin(WorkspaceId.New()))
        {
            await using var scope = platform.Services.CreateAsyncScope();
            id = await scope.ServiceProvider.GetRequiredService<IOperationTracker>().StartAsync("import", null, Cancellation);
        }

        OperationResponse? elsewhere;
        await using (var scope = platform.Services.CreateAsyncScope())
        {
            using (WorkspaceScope.Begin(WorkspaceId.New()))
            {
                elsewhere = await scope.ServiceProvider.GetRequiredService<OperationTracker>().FindAsync(id, Cancellation);
            }

            var outside = () => scope.ServiceProvider.GetRequiredService<IOperationTracker>().StartAsync("import", null, Cancellation);
            await outside.Should().ThrowAsync<InvalidOperationException>();
            var missing = () => scope.ServiceProvider.GetRequiredService<IOperationTracker>().ReportAsync(Guid.Empty, 1, null, Cancellation);
            await missing.Should().ThrowAsync<InvalidOperationException>();
        }

        elsewhere.Should().BeNull();
    }
}
