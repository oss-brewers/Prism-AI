using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Infrastructure;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Testing.Infrastructure;

namespace Prism.Studio.Identity.Tests;

[CollectionDefinition(Name)]
public sealed class IdentityDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Identity database";
}

/// <summary>An email sender that keeps what it is asked to send.</summary>
internal sealed class RecordingEmailSender(bool configured = true) : IEmailSender
{
    public ConcurrentQueue<EmailMessage> Sent { get; } = new();

    /// <summary>Whether the sender says it can send; a test may turn it off.</summary>
    public bool Configured { get; set; } = configured;

    public bool IsConfigured => Configured;

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        Sent.Enqueue(message);
        return Task.CompletedTask;
    }

    /// <summary>The token in the link of the last email, which ends at the first white space after it.</summary>
    public string LastToken => Uri.UnescapeDataString(Sent.Last().Body.Split("token=")[1].Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries)[0]);
}

/// <summary>A hasher that counts its verifications, over the real one.</summary>
internal sealed class CountingHasher(IPasswordHasher inner) : IPasswordHasher
{
    private int _verifications;

    public int Verifications => Volatile.Read(ref _verifications);

    public string Hash(string password) => inner.Hash(password);

    public PasswordCheck Verify(string hash, string password)
    {
        Interlocked.Increment(ref _verifications);
        return inner.Verify(hash, password);
    }
}

internal sealed class TestEnvironment(string name = "Test") : IHostEnvironment
{
    public string EnvironmentName { get; set; } = name;

    public string ApplicationName { get; set; } = "Prism.Studio.Identity.Tests";

    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

/// <summary>
/// A database migrated as the migrator migrates it (the infrastructure and the identity module), and the identity
/// module registered on it as a host registers it, with a fake clock, a recording email sender and a counting hasher.
/// </summary>
internal sealed class IdentityHarness : IAsyncDisposable
{
    private readonly HashSet<Guid> _delivered = [];

    private IdentityHarness(string database, ServiceProvider services, FakeTimeProvider time, RecordingEmailSender email, CountingHasher hasher)
    {
        Database = database;
        Services = services;
        Time = time;
        Email = email;
        Hasher = hasher;
    }

    public string Database { get; }

    public ServiceProvider Services { get; }

    public FakeTimeProvider Time { get; }

    public RecordingEmailSender Email { get; }

    public CountingHasher Hasher { get; }

    public static async Task<string> MigratedDatabaseAsync(PostgresFixture server)
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using (var infrastructure = new InfrastructureDbContext((DbContextOptions<InfrastructureDbContext>)new DbContextOptionsBuilder<InfrastructureDbContext>().UsePrismRagPostgres<InfrastructureDbContext>(database, MigrationsAssembly.Name).Options))
        {
            await infrastructure.Database.MigrateAsync(TestContext.Current.CancellationToken);
        }

        await using (var identity = ModuleContexts.Identity(database))
        {
            await identity.Database.MigrateAsync(TestContext.Current.CancellationToken);
        }

        return database;
    }

    public static async Task<IdentityHarness> CreateAsync(PostgresFixture server, params (string Key, string? Value)[] settings) =>
        await ForDatabaseAsync(await MigratedDatabaseAsync(server), settings);

    /// <summary>A host with a secret store in memory, for the second factors (WP-10.1).</summary>
    public static async Task<IdentityHarness> WithSecretsAsync(PostgresFixture server, params (string Key, string? Value)[] settings) =>
        await ForDatabaseAsync(await MigratedDatabaseAsync(server), services => services.AddSingleton<PrismRag.Abstractions.Security.ISecretStore>(new PrismRag.Testing.Plugins.InMemorySecretStore()), settings);

    /// <summary>Another host on a database that is migrated already, with services of its own.</summary>
    public static Task<IdentityHarness> ForDatabaseAsync(string database, params (string Key, string? Value)[] settings) =>
        ForDatabaseAsync(database, null, settings);

    /// <summary>Another host on a database that is migrated already, with services of its own and those the test adds.</summary>
    public static Task<IdentityHarness> ForDatabaseAsync(string database, Action<IServiceCollection>? configure, params (string Key, string? Value)[] settings)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 26, 9, 0, 0, TimeSpan.Zero));
        var email = new RecordingEmailSender();
        var hasher = new CountingHasher(new Argon2PasswordHasher());
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["ConnectionStrings:prismrag"] = database };
        foreach (var (key, value) in settings)
        {
            values[key] = value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(time);
        services.AddPrismRagTenancy();
        services.AddPrismRagPersistence(configuration, checkSchemaVersion: false);
        services.AddIdentityModule(configuration, new TestEnvironment());
        services.Replace(ServiceDescriptor.Singleton<IEmailSender>(email));
        services.Replace(ServiceDescriptor.Singleton<IPasswordHasher>(hasher));
        configure?.Invoke(services);
        return Task.FromResult(new IdentityHarness(database, services.BuildServiceProvider(), time, email, hasher));
    }

    /// <summary>Delivers the outbox's new events to the module's consumers, as a host's dispatcher and subscriptions do.</summary>
    public Task<int> DeliverEventsAsync() => EventDelivery.DeliverAsync(Services, Time, _delivered);

    /// <summary>Runs work with the services of a scope of its own.</summary>
    public async Task<T> WithScopeAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    /// <summary>Sends a command or query in a scope of its own, as a request does.</summary>
    public async Task<PrismRag.SharedKernel.Result<T>> SendAsync<T>(ICommand<T> command)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(command, TestContext.Current.CancellationToken);
    }

    public async Task<PrismRag.SharedKernel.Result<T>> QueryAsync<T>(IQuery<T> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IDispatcher>().QueryAsync(query, TestContext.Current.CancellationToken);
    }

    /// <summary>Runs work on the module's context, in a scope of its own.</summary>
    public async Task<T> WithContextAsync<T>(Func<IdentityDbContext, Task<T>> work)
    {
        await using var scope = Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<IdentityDbContext>());
    }

    public async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();

        // Each test has a database of its own: its idle connections would otherwise stay open until the server has no more.
        using var connection = new NpgsqlConnection(Database);
        NpgsqlConnection.ClearPool(connection);
    }
}

/// <summary>
/// Holds the next save of the identity context at its start until the test lets it go, so that a test can make
/// another request write the same row in between: the interleaving of two requests on one session, made
/// deterministic. Counts the saves that wrote something.
/// </summary>
internal sealed class SaveGate : SaveChangesInterceptor, IModuleInterceptor<IdentityDbContext>
{
    private Hold? _next;
    private int _saved;

    public int Saved => Volatile.Read(ref _saved);

    /// <summary>Holds the next save; <see cref="Hold.Reached"/> completes when it waits, and it goes on at <see cref="Hold.Release"/>.</summary>
    public Hold HoldNext()
    {
        var hold = new Hold();
        Interlocked.Exchange(ref _next, hold).Should().BeNull("one save is held at a time");
        return hold;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _next, null) is { } hold)
        {
            hold.Arrive();
            await hold.Released.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (result > 0)
        {
            Interlocked.Increment(ref _saved);
        }

        return ValueTask.FromResult(result);
    }

    public sealed class Hold
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Reached => _reached.Task.WaitAsync(TimeSpan.FromSeconds(30));

        internal Task Released => _released.Task;

        public void Release() => _released.TrySetResult();

        internal void Arrive() => _reached.TrySetResult();
    }
}
