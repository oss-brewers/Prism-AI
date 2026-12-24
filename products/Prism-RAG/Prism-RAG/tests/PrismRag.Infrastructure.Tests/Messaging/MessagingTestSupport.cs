using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using PrismRag.Abstractions.Messaging;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tests.Persistence;
using PrismRag.Testing.Plugins;

namespace PrismRag.Infrastructure.Tests.Messaging;

/// <summary>An event bus that records what it is given, can fail on demand, and can take its time.</summary>
public sealed class RecordingBus : IEventBus
{
    private readonly ConcurrentQueue<IntegrationEvent> _published = new();

    /// <summary>Decides, per event, whether publishing it fails.</summary>
    public Func<IntegrationEvent, bool> Fails { get; set; } = _ => false;

    public TimeSpan Delay { get; set; }

    public TaskCompletionSource<IntegrationEvent> First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IReadOnlyList<IntegrationEvent> Published => [.. _published];

    public IReadOnlyList<string> Names => [.. _published.Select(NameOf)];

    public static string NameOf(IntegrationEvent integrationEvent) => System.Text.Json.JsonSerializer.Deserialize<WidgetWasRenamed>(integrationEvent.Payload, OutboxJson.Options)!.Name;

    public async Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken);
        }

        if (Fails(integrationEvent))
        {
            throw new IOException($"The bus refused {integrationEvent.Id}.");
        }

        _published.Enqueue(integrationEvent);
        First.TrySetResult(integrationEvent);
    }

    public IAsyncDisposable Subscribe(string subscription, Func<IntegrationEvent, CancellationToken, Task> handler) => throw new NotSupportedException();
}

/// <summary>Writes outbox rows the way a module does, and reads them back.</summary>
public sealed class OutboxScenario(string database, FakeTimeProvider clock)
{
    public string Database => database;

    public FakeTimeProvider Clock => clock;

    public static async Task<OutboxScenario> CreateAsync(Testing.Infrastructure.PostgresFixture server) =>
        new(await TestDatabases.CreateAsync(server), new FakeTimeProvider(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero)));

    public TestDbContext Context(params IIntegrationEventMapper[] mappers) =>
        TestDbContext.Create(database, new OutboxInterceptor(mappers.Length == 0 ? [new WidgetEventMapper()] : mappers, clock));

    /// <summary>Saves a new widget renamed once per name, in one save, and returns its id.</summary>
    public async Task<WidgetId> RenamedAsync(params string[] names)
    {
        var widget = new Widget(WidgetId.New(), "new");
        foreach (var name in names)
        {
            widget.Rename(name, clock.GetUtcNow());
        }

        await using var context = Context();
        context.Widgets.Add(widget);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        return widget.Id;
    }

    /// <summary>Renames a saved widget once more, in a save of its own.</summary>
    public async Task RenameAsync(WidgetId id, string name)
    {
        await using var context = Context();
        var widget = await context.Widgets.SingleAsync(w => w.Id == id, TestContext.Current.CancellationToken);
        widget.Rename(name, clock.GetUtcNow());
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    public OutboxDispatcher Dispatcher(IEventBus bus, IJobQueue? queue = null, OutboxOptions? options = null, TimeProvider? timeProvider = null) =>
        new(
            new PersistenceOptions { ConnectionString = database, ApplicationRole = null },
            bus,
            queue ?? new InMemoryJobQueue(clock),
            options ?? new OutboxOptions(),
            timeProvider ?? clock,
            NullLogger<OutboxDispatcher>.Instance);

    public async Task<List<OutboxMessage>> RowsAsync()
    {
        await using var context = TestDbContext.Create(database);
        return await context.Set<OutboxMessage>().OrderBy(message => message.Sequence).ToListAsync(TestContext.Current.CancellationToken);
    }

    public async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>A logger that counts the errors written to it.</summary>
public sealed class CountingLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
{
    private int _errors;

    public int Errors => Volatile.Read(ref _errors);

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

    public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (logLevel == Microsoft.Extensions.Logging.LogLevel.Error)
        {
            Interlocked.Increment(ref _errors);
        }
    }
}
