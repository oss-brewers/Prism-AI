using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PrismRag.Abstractions.Messaging;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Infrastructure.Tests.Persistence;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

namespace PrismRag.Infrastructure.Tests.Messaging;

[Trait("Category", "Component")]
[Collection(PersistenceDatabaseCollection.Name)]
public sealed class OutboxInterceptorTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Save__aggregate_with_events__writes_one_row_per_integration_event_with_the_change()
    {
        var scenario = await OutboxScenario.CreateAsync(server);

        var id = await scenario.RenamedAsync("b", "audited");

        var rows = await scenario.RowsAsync();
        rows.Select(row => row.Type).Should().Equal("test.widget_renamed", "test.widget_renamed", "test.widget_audited");
        rows.Should().AllSatisfy(row =>
        {
            row.Kind.Should().Be(OutboxMessage.EventKind);
            row.OrderingKey.Should().Be($"{nameof(Widget)}:{id}");
            row.OccurredAt.Should().Be(scenario.Clock.GetUtcNow());
            row.NextAttemptAt.Should().Be(row.OccurredAt);
            row.DispatchedAt.Should().BeNull();
        });
        JsonSerializer.Deserialize<WidgetWasRenamed>(rows[0].Payload, OutboxJson.Options).Should().Be(new WidgetWasRenamed("b"));
        rows.Select(row => row.Sequence).Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task Save__events__are_taken_from_the_aggregate()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        var widget = new Widget(WidgetId.New(), "a");
        widget.Rename("b", scenario.Clock.GetUtcNow());

        await using var context = scenario.Context();
        context.Widgets.Add(widget);
        await context.SaveChangesAsync(Cancellation);

        widget.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task Save__in_a_workspace_and_a_trace__rows_carry_both()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        var workspace = WorkspaceId.New();
        using var activity = new Activity("change").Start();
        using var scope = WorkspaceScope.Begin(workspace);

        await scenario.RenamedAsync("b");

        var row = (await scenario.RowsAsync()).Single();
        row.WorkspaceId.Should().Be(workspace);
        row.TraceParent.Should().Be(activity.Id);
    }

    [Fact]
    public async Task Save__fails__writes_no_rows()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        var id = await scenario.RenamedAsync();
        var duplicate = new Widget(id, "duplicate");
        duplicate.Rename("b", scenario.Clock.GetUtcNow());

        await using var context = scenario.Context();
        context.Widgets.Add(duplicate);
        var act = () => context.SaveChangesAsync(Cancellation);

        await act.Should().ThrowAsync<DbUpdateException>();
        (await scenario.RowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Save__events_no_mapper_maps__writes_no_rows()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        var widget = new Widget(WidgetId.New(), "a");
        widget.Rename("b", scenario.Clock.GetUtcNow());

        await using (var context = scenario.Context(new NothingMapper()))
        {
            context.Widgets.Add(widget);
            await context.SaveChangesAsync(Cancellation);
        }

        (await scenario.RowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Save__synchronous__writes_the_rows_too()
    {
        var scenario = await OutboxScenario.CreateAsync(server);

        SaveSynchronously(scenario);

        (await scenario.RowsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task Schedule__job__is_written_with_the_change_and_keeps_its_options()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        var job = new JobEnvelope { JobId = "job-1", Queue = "ingestion", JobType = "parse", Workspace = WorkspaceId.New() };
        var options = new EnqueueOptions { Priority = 3, DeduplicationKey = "doc-1" };

        await using (var context = scenario.Context())
        {
            new JobScheduler(scenario.Clock).Schedule(context, job, options);
            await context.SaveChangesAsync(Cancellation);
        }

        var row = (await scenario.RowsAsync()).Single();
        row.Kind.Should().Be(OutboxMessage.JobKind);
        row.Type.Should().Be("parse");
        row.Destination.Should().Be("ingestion");
        row.OrderingKey.Should().Be("job:job-1");
        row.WorkspaceId.Should().Be(job.Workspace);
        var scheduled = JsonSerializer.Deserialize<ScheduledJob>(row.Payload, OutboxJson.Options)!;
        scheduled.Job.Should().BeEquivalentTo(job);
        scheduled.Options.Should().Be(options);
    }

    [Fact]
    public async Task Save__with_messages__notifies_the_outbox_channel()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        await using var listener = new NpgsqlConnection(scenario.Database);
        await listener.OpenAsync(Cancellation);
        string? channel = null;
        listener.Notification += (_, notification) => channel = notification.Channel;
        await using (var listen = new NpgsqlCommand($"LISTEN {PlatformTables.OutboxChannel}", listener))
        {
            await listen.ExecuteNonQueryAsync(Cancellation);
        }

        await scenario.RenamedAsync("b");
        var notified = await listener.WaitAsync(TimeSpan.FromSeconds(5), Cancellation);

        notified.Should().BeTrue();
        channel.Should().Be(PlatformTables.OutboxChannel);
    }

    [Fact]
    public void Model__module_context__maps_the_outbox_but_leaves_it_out_of_its_migrations()
    {
        using var module = TestDbContext.Offline();
        var model = module.GetService<IDesignTimeModel>().Model;

        model.FindEntityType(typeof(OutboxMessage))!.IsTableExcludedFromMigrations().Should().BeTrue();
        model.FindEntityType(typeof(InboxMessage)).Should().BeNull();
    }

    private static void SaveSynchronously(OutboxScenario scenario)
    {
        var widget = new Widget(WidgetId.New(), "a");
        widget.Rename("b", scenario.Clock.GetUtcNow());
        using var context = scenario.Context();
        context.Widgets.Add(widget);
        context.SaveChanges();
    }

    private sealed class NothingMapper : IIntegrationEventMapper
    {
        public IEnumerable<OutgoingEvent> Map(IDomainEvent domainEvent) => [];
    }
}

[Trait("Category", "Integration")]
[Collection(PersistenceDatabaseCollection.Name)]
public sealed class OutboxDispatcherTests(PostgresFixture server)
{
    private const string Waiting = "SELECT count(*) FROM outbox_messages WHERE dispatched_at IS NULL AND dead_at IS NULL";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Dispatch__events_of_two_aggregates__leave_in_order_per_aggregate()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        var a = await scenario.RenamedAsync("a1", "a2");
        var b = await scenario.RenamedAsync("b1");
        await scenario.RenameAsync(a, "a3");
        await scenario.RenameAsync(b, "b2");
        var bus = new RecordingBus();

        await DrainAsync(scenario.Dispatcher(bus));

        bus.Names.Where(name => name.StartsWith('a', StringComparison.Ordinal)).Should().Equal("a1", "a2", "a3");
        bus.Names.Where(name => name.StartsWith('b', StringComparison.Ordinal)).Should().Equal("b1", "b2");
        (await scenario.CountAsync(Waiting)).Should().Be(0);
    }

    [Fact]
    public async Task Dispatch__event__is_published_with_the_rows_id_type_time_workspace_and_trace()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        var workspace = WorkspaceId.New();
        using (new Activity("change").Start())
        using (WorkspaceScope.Begin(workspace))
        {
            await scenario.RenamedAsync("b");
        }

        var row = (await scenario.RowsAsync()).Single();
        var bus = new RecordingBus();

        await scenario.Dispatcher(bus).DispatchOnceAsync(Cancellation);

        var published = bus.Published.Single();
        published.Id.Should().Be(row.Id.ToString());
        published.Type.Should().Be(row.Type);
        published.OccurredAt.Should().Be(row.OccurredAt);
        published.Workspace.Should().Be(workspace);
        published.TraceParent.Should().Be(row.TraceParent);
        (await scenario.RowsAsync()).Single().DispatchedAt.Should().Be(scenario.Clock.GetUtcNow());
    }

    [Fact]
    public async Task Dispatch__job__is_enqueued_with_its_options()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        var queue = new InMemoryJobQueue(scenario.Clock);
        await using (var context = scenario.Context())
        {
            new JobScheduler(scenario.Clock).Schedule(context, new JobEnvelope { JobId = "job-1", Queue = "ingestion", JobType = "parse" }, new EnqueueOptions { Delay = TimeSpan.FromMinutes(1) });
            await context.SaveChangesAsync(Cancellation);
        }

        await scenario.Dispatcher(new RecordingBus(), queue).DispatchOnceAsync(Cancellation);

        var stats = await queue.GetStatsAsync("ingestion", Cancellation);
        stats.Delayed.Should().Be(1);
        (await scenario.CountAsync(Waiting)).Should().Be(0);
    }

    [Fact]
    public async Task Dispatch__two_dispatchers_at_once__send_every_message_exactly_once()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        for (var i = 0; i < 30; i++)
        {
            await scenario.RenamedAsync($"w{i}");
        }

        var bus = new RecordingBus { Delay = TimeSpan.FromMilliseconds(5) };
        var options = new OutboxOptions { BatchSize = 4 };

        await Task.WhenAll(
            Task.Run(() => DrainAsync(scenario.Dispatcher(bus, options: options), scenario), Cancellation),
            Task.Run(() => DrainAsync(scenario.Dispatcher(bus, options: options), scenario), Cancellation));

        bus.Published.Should().HaveCount(30);
        bus.Published.Select(e => e.Id).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Dispatch__send_fails__backs_off_doubling_then_sends()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        await scenario.RenamedAsync("b");
        var failures = 2;
        var bus = new RecordingBus { Fails = _ => failures-- > 0 };
        var dispatcher = scenario.Dispatcher(bus);
        var start = scenario.Clock.GetUtcNow();

        await dispatcher.DispatchOnceAsync(Cancellation);
        var afterFirst = (await scenario.RowsAsync()).Single();
        var tooEarly = await dispatcher.DispatchOnceAsync(Cancellation);
        scenario.Clock.Advance(TimeSpan.FromSeconds(1));
        await dispatcher.DispatchOnceAsync(Cancellation);
        var afterSecond = (await scenario.RowsAsync()).Single();
        scenario.Clock.Advance(TimeSpan.FromSeconds(2));
        await dispatcher.DispatchOnceAsync(Cancellation);

        afterFirst.Attempts.Should().Be(1);
        afterFirst.NextAttemptAt.Should().Be(start.AddSeconds(1));
        afterFirst.LastError.Should().Contain("The bus refused");
        tooEarly.Should().Be(0);
        afterSecond.Attempts.Should().Be(2);
        afterSecond.NextAttemptAt.Should().Be(start.AddSeconds(3));
        bus.Names.Should().Equal("b");
        (await scenario.RowsAsync()).Single().Attempts.Should().Be(3);
    }

    [Fact]
    public async Task Dispatch__failed_head__holds_back_its_aggregate_but_not_others()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        await scenario.RenamedAsync("a1", "a2");
        await scenario.RenamedAsync("b1");
        var refused = 1;
        var bus = new RecordingBus { Fails = e => RecordingBus.NameOf(e) == "a1" && refused-- > 0 };
        var dispatcher = scenario.Dispatcher(bus);

        await dispatcher.DispatchOnceAsync(Cancellation);
        await dispatcher.DispatchOnceAsync(Cancellation);
        var whileHeld = bus.Names.ToList();
        scenario.Clock.Advance(TimeSpan.FromSeconds(1));
        await DrainAsync(dispatcher);

        whileHeld.Should().Equal("b1");
        bus.Names.Should().Equal("b1", "a1", "a2");
    }

    [Fact]
    public async Task Dispatch__fails_every_time__is_set_aside_as_dead_and_stops_holding_back_its_aggregate()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        await scenario.RenamedAsync("a1", "a2");
        var bus = new RecordingBus { Fails = e => RecordingBus.NameOf(e) == "a1" };
        var dispatcher = scenario.Dispatcher(bus, options: new OutboxOptions { MaximumAttempts = 2 });

        await dispatcher.DispatchOnceAsync(Cancellation);
        scenario.Clock.Advance(TimeSpan.FromSeconds(1));
        await dispatcher.DispatchOnceAsync(Cancellation);
        scenario.Clock.Advance(TimeSpan.FromMinutes(10));
        await DrainAsync(dispatcher);

        var rows = await scenario.RowsAsync();
        rows[0].DeadAt.Should().NotBeNull();
        rows[0].Attempts.Should().Be(2);
        bus.Names.Should().Equal("a2");
    }

    [Fact]
    public async Task Dispatch__retry_delay__never_exceeds_the_maximum()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        await scenario.RenamedAsync("b");
        var bus = new RecordingBus { Fails = _ => true };
        var dispatcher = scenario.Dispatcher(bus, options: new OutboxOptions { RetryDelay = TimeSpan.FromMinutes(1), MaximumRetryDelay = TimeSpan.FromMinutes(3) });

        for (var attempt = 0; attempt < 4; attempt++)
        {
            await dispatcher.DispatchOnceAsync(Cancellation);
            scenario.Clock.Advance(TimeSpan.FromMinutes(5));
        }

        var row = (await scenario.RowsAsync()).Single();
        (row.NextAttemptAt - scenario.Clock.GetUtcNow().AddMinutes(-5)).Should().Be(TimeSpan.FromMinutes(3));
    }

    // The kill test of the work package. A process that dies after the save and before any dispatch leaves the
    // rows waiting; one that dies after sending and before marking leaves its transaction uncommitted, which the
    // database rolls back exactly as it does for a lost connection. The next dispatcher sends again, and the
    // consumer's inbox keeps the effect single.
    [Fact]
    public async Task Kill__after_save_and_after_send__loses_nothing_and_the_consumer_acts_once()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        await scenario.RenamedAsync("b");
        var bus = new InMemoryEventBus();
        await using var consumer = Consumers.Build(scenario.Database, bus);
        await consumer.Host.StartAsync(Cancellation);
        var dying = scenario.Dispatcher(bus);
        dying.AfterSend = _ => throw new IOException("The process died.");

        var crash = () => dying.DispatchOnceAsync(Cancellation);
        await crash.Should().ThrowAsync<IOException>();
        var waitingAfterCrash = await scenario.CountAsync(Waiting);
        await scenario.Dispatcher(bus).DispatchOnceAsync(Cancellation);

        waitingAfterCrash.Should().Be(1);
        bus.Published.Should().HaveCount(2);
        bus.Published.Select(e => e.Id).Distinct().Should().ContainSingle();
        (await scenario.CountAsync("SELECT count(*) FROM log")).Should().Be(1);
        (await scenario.CountAsync(Waiting)).Should().Be(0);
    }

    [Fact]
    public async Task Run__notification__wakes_the_dispatcher_within_a_second()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        var bus = new RecordingBus();
        using var dispatcher = scenario.Dispatcher(bus, options: new OutboxOptions { PollInterval = TimeSpan.FromMinutes(5) }, timeProvider: TimeProvider.System);
        await dispatcher.StartAsync(Cancellation);
        try
        {
            // Long enough for the dispatcher to listen and finish its first look at the empty outbox.
            await Task.Delay(TimeSpan.FromSeconds(1), Cancellation);
            var widget = new Widget(WidgetId.New(), "a");
            widget.Rename("b", TimeProvider.System.GetUtcNow());
            await using (var context = TestDbContext.Create(scenario.Database, new OutboxInterceptor([new WidgetEventMapper()], TimeProvider.System)))
            {
                context.Widgets.Add(widget);
                await context.SaveChangesAsync(Cancellation);
            }

            var watch = Stopwatch.StartNew();
            await bus.First.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);

            watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1));
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run__database_unreachable__keeps_trying_and_stops_cleanly(bool stopWhileWaiting)
    {
        // The dispatcher waits on the fake clock between tries: advanced once, it tries a second time, then it
        // waits until it is stopped.
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var logger = new CountingLogger<OutboxDispatcher>();
        using var dispatcher = new OutboxDispatcher(
            new PersistenceOptions { ConnectionString = "Host=127.0.0.1;Port=1;Database=none;Timeout=1", ApplicationRole = null },
            new RecordingBus(),
            new InMemoryJobQueue(),
            new OutboxOptions(),
            clock,
            logger);

        await dispatcher.StartAsync(Cancellation);
        if (stopWhileWaiting)
        {
            await ErrorsAsync(logger, 1);
            await ErrorsAsync(logger, 2, () => clock.Advance(new OutboxOptions().PollInterval));
        }

        await dispatcher.StopAsync(Cancellation);

        dispatcher.ExecuteTask!.Status.Should().Be(TaskStatus.RanToCompletion);
        if (stopWhileWaiting)
        {
            logger.Errors.Should().BeGreaterThanOrEqualTo(2);
        }
    }

    // Waits for the errors, doing the step on every look: the clock may be advanced before the dispatcher has
    // begun its wait, which would then never end.
    private static async Task ErrorsAsync(CountingLogger<OutboxDispatcher> logger, int count, Action? step = null)
    {
        var waited = Stopwatch.StartNew();
        while (logger.Errors < count && waited.Elapsed < TimeSpan.FromSeconds(20))
        {
            step?.Invoke();
            await Task.Delay(TimeSpan.FromMilliseconds(20), Cancellation);
        }
    }

    private static async Task DrainAsync(OutboxDispatcher dispatcher, OutboxScenario? until = null)
    {
        for (var round = 0; round < 200; round++)
        {
            var claimed = await dispatcher.DispatchOnceAsync(Cancellation);
            if (until is null ? claimed == 0 : await until.CountAsync(Waiting) == 0)
            {
                return;
            }
        }

        throw new InvalidOperationException("The outbox did not drain.");
    }
}

[Trait("Category", "Component")]
[Collection(PersistenceDatabaseCollection.Name)]
public sealed class InboxGuardTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Begin__first_time__is_true_then_false_for_the_same_consumer_only()
    {
        var database = await TestDatabases.CreateAsync(server);
        await using var context = TestDbContext.Create(database);
        await using var transaction = await context.Database.BeginTransactionAsync(Cancellation);
        var now = TimeProvider.System.GetUtcNow();

        var first = await InboxGuard.TryBeginAsync(context, "search", "m-1", now, Cancellation);
        var repeat = await InboxGuard.TryBeginAsync(context, "search", "m-1", now, Cancellation);
        var other = await InboxGuard.TryBeginAsync(context, "audit", "m-1", now, Cancellation);

        first.Should().BeTrue();
        repeat.Should().BeFalse();
        other.Should().BeTrue();
    }

    [Fact]
    public async Task Begin__effect_and_record__commit_or_roll_back_together()
    {
        var database = await TestDatabases.CreateAsync(server);
        await using var context = TestDbContext.Create(database);
        await using (var transaction = await context.Database.BeginTransactionAsync(Cancellation))
        {
            await InboxGuard.TryBeginAsync(context, "search", "m-1", TimeProvider.System.GetUtcNow(), Cancellation);
            context.Log.Add(new WidgetLogEntry(IdFactory.System.NewGuid(), "rolled back"));
            await context.SaveChangesAsync(Cancellation);
            await transaction.RollbackAsync(Cancellation);
        }

        context.ChangeTracker.Clear();
        await using (var transaction = await context.Database.BeginTransactionAsync(Cancellation))
        {
            (await InboxGuard.TryBeginAsync(context, "search", "m-1", TimeProvider.System.GetUtcNow(), Cancellation)).Should().BeTrue();
            context.Log.Add(new WidgetLogEntry(IdFactory.System.NewGuid(), "committed"));
            await context.SaveChangesAsync(Cancellation);
            await transaction.CommitAsync(Cancellation);
        }

        await using var reader = TestDbContext.Create(database);
        (await reader.Log.Select(entry => entry.Text).ToListAsync(Cancellation)).Should().Equal("committed");
    }

    [Fact]
    public async Task Begin__without_a_transaction__throws()
    {
        var database = await TestDatabases.CreateAsync(server);
        await using var context = TestDbContext.Create(database);

        var act = async () => await InboxGuard.TryBeginAsync(context, "search", "m-1", TimeProvider.System.GetUtcNow(), Cancellation);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*transaction of the effect*");
    }
}

/// <summary>What the test consumer saw.</summary>
public sealed class ConsumerProbe
{
    public ConcurrentQueue<WorkspaceId?> Workspaces { get; } = new();

    public int FailuresLeft { get; set; }

    public ConcurrentQueue<string?> TraceIds { get; } = new();
}

/// <summary>Logs every rename it is told of, in the consumer's context.</summary>
public sealed class LogRename(TestDbContext log, ConsumerProbe probe) : IIntegrationEventHandler<WidgetWasRenamed>
{
    public Task<SharedKernel.Result> HandleAsync(WidgetWasRenamed integrationEvent, IntegrationEventContext context, CancellationToken cancellationToken)
    {
        probe.Workspaces.Enqueue(WorkspaceScope.CurrentWorkspace);
        probe.TraceIds.Enqueue(Activity.Current?.TraceId.ToString());
        log.Log.Add(new WidgetLogEntry(IdFactory.System.NewGuid(), integrationEvent.Name));
        if (probe.FailuresLeft > 0)
        {
            probe.FailuresLeft--;
            return Task.FromResult(SharedKernel.Result.Failure(SharedKernel.Error.Unexpected("log.failed", "Not now.")));
        }

        return Task.FromResult(SharedKernel.Result.Success());
    }
}

/// <summary>A host with one consumer, "test.log", subscribed to renames.</summary>
public sealed class Consumers(ServiceProvider services, EventSubscriptionHost host) : IAsyncDisposable
{
    public const string Name = "test.log";

    public EventSubscriptionHost Host => host;

    public ConsumerProbe Probe => services.GetRequiredService<ConsumerProbe>();

    public static Consumers Build(string database, IEventBus bus)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(bus);
        services.AddSingleton<ConsumerProbe>();
        services.AddDbContext<TestDbContext>(options => options.UsePrismRagPostgres<TestDbContext>(database));
        services.AddIntegrationEventHandler<WidgetWasRenamed, LogRename, TestDbContext>(Name);
        services.AddSingleton<EventSubscriptionHost>();
        var provider = services.BuildServiceProvider();
        return new Consumers(provider, provider.GetRequiredService<EventSubscriptionHost>());
    }

    public async ValueTask DisposeAsync()
    {
        await host.StopAsync(CancellationToken.None);
        await services.DisposeAsync();
    }
}

[Trait("Category", "Component")]
[Collection(PersistenceDatabaseCollection.Name)]
public sealed class EventSubscriptionHostTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Publish__event__handler_runs_in_its_workspace_and_saves_with_the_inbox_record()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        var bus = new InMemoryEventBus();
        await using var consumers = Consumers.Build(scenario.Database, bus);
        await consumers.Host.StartAsync(Cancellation);
        var workspace = WorkspaceId.New();

        await bus.PublishAsync(Renamed("m-1", "b", workspace), Cancellation);

        consumers.Probe.Workspaces.Should().Equal(workspace);
        (await scenario.CountAsync("SELECT count(*) FROM log WHERE text = 'b'")).Should().Be(1);
        (await scenario.CountAsync($"SELECT count(*) FROM inbox_messages WHERE consumer = '{Consumers.Name}' AND message_id = 'm-1'")).Should().Be(1);
        WorkspaceScope.CurrentWorkspace.Should().BeNull();
    }

    [Fact]
    public async Task Publish__same_event_twice__acts_once()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        var bus = new InMemoryEventBus();
        await using var consumers = Consumers.Build(scenario.Database, bus);
        await consumers.Host.StartAsync(Cancellation);

        await bus.PublishAsync(Renamed("m-1", "b"), Cancellation);
        await bus.PublishAsync(Renamed("m-1", "b"), Cancellation);

        (await scenario.CountAsync("SELECT count(*) FROM log")).Should().Be(1);
    }

    [Fact]
    public async Task Publish__handler_fails__nothing_is_saved_and_the_redelivery_acts_once()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        var bus = new InMemoryEventBus();
        await using var consumers = Consumers.Build(scenario.Database, bus);
        consumers.Probe.FailuresLeft = 2;
        await consumers.Host.StartAsync(Cancellation);

        await bus.PublishAsync(Renamed("m-1", "b"), Cancellation);

        consumers.Probe.Workspaces.Should().HaveCount(3);
        bus.Undelivered.Should().BeEmpty();
        (await scenario.CountAsync("SELECT count(*) FROM log")).Should().Be(1);
        (await scenario.CountAsync("SELECT count(*) FROM inbox_messages")).Should().Be(1);
    }

    [Fact]
    public async Task Publish__handler_always_fails__leaves_no_trace_and_the_event_undelivered()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        var bus = new InMemoryEventBus { MaximumDeliveryAttempts = 2 };
        await using var consumers = Consumers.Build(scenario.Database, bus);
        consumers.Probe.FailuresLeft = int.MaxValue;
        await consumers.Host.StartAsync(Cancellation);

        await bus.PublishAsync(Renamed("m-1", "b"), Cancellation);

        bus.Undelivered.Should().ContainSingle();
        (await scenario.CountAsync("SELECT count(*) FROM log")).Should().Be(0);
        (await scenario.CountAsync("SELECT count(*) FROM inbox_messages")).Should().Be(0);
    }

    [Fact]
    public async Task Publish__type_without_a_handler__is_ignored()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        var bus = new InMemoryEventBus();
        await using var consumers = Consumers.Build(scenario.Database, bus);
        await consumers.Host.StartAsync(Cancellation);

        await bus.PublishAsync(Renamed("m-1", "b") with { Type = WidgetWasAudited.EventType }, Cancellation);

        consumers.Probe.Workspaces.Should().BeEmpty();
        (await scenario.CountAsync("SELECT count(*) FROM inbox_messages")).Should().Be(0);
    }

    [Fact]
    public async Task Publish__with_a_trace__the_handler_continues_it()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        var bus = new InMemoryEventBus();
        await using var consumers = Consumers.Build(scenario.Database, bus);
        await consumers.Host.StartAsync(Cancellation);
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == EventSubscriptionHost.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        var trace = ActivityTraceId.CreateRandom();

        await bus.PublishAsync(Renamed("m-1", "b") with { TraceParent = $"00-{trace}-{ActivitySpanId.CreateRandom()}-01" }, Cancellation);

        consumers.Probe.TraceIds.Should().Equal(trace.ToString());
    }

    [Fact]
    public async Task Stop__ends_the_subscriptions()
    {
        var scenario = await OutboxScenario.CreateAsync(server);
        var bus = new InMemoryEventBus();
        await using var consumers = Consumers.Build(scenario.Database, bus);
        await consumers.Host.StartAsync(Cancellation);

        await consumers.Host.StopAsync(Cancellation);
        await bus.PublishAsync(Renamed("m-1", "b"), Cancellation);

        consumers.Probe.Workspaces.Should().BeEmpty();
    }

    private static IntegrationEvent Renamed(string id, string name, WorkspaceId? workspace = null) => new()
    {
        Id = id,
        Type = WidgetWasRenamed.EventType,
        OccurredAt = TimeProvider.System.GetUtcNow(),
        Payload = JsonSerializer.Serialize(new WidgetWasRenamed(name), OutboxJson.Options),
        Workspace = workspace,
    };
}

[Trait("Category", "Unit")]
public sealed class MessagingRegistrationTests
{
    [Fact]
    public void Subscriptions__two_handlers_for_one_type_in_one_consumer__are_refused()
    {
        var services = new ServiceCollection();
        services.AddIntegrationEventHandler<WidgetWasRenamed, LogRename, TestDbContext>("one");
        services.AddIntegrationEventHandler<WidgetWasRenamed, LogRename, TestDbContext>("one");
        using var provider = services.BuildServiceProvider();

        var act = () => new EventSubscriptionHost(
            new InMemoryEventBus(),
            provider.GetServices<EventSubscription>(),
            provider.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<EventSubscriptionHost>.Instance);

        act.Should().Throw<InvalidOperationException>().WithMessage("*'one' has two handlers for 'test.widget_renamed'*");
    }

    [Fact]
    public void Messaging__host_with_a_database_and_both_ports__runs_the_dispatcher_and_the_consumers()
    {
        using var provider = Host(withPorts: true);

        var hosted = provider.GetServices<IHostedService>().Select(service => service.GetType().Name).ToList();

        hosted.Should().Contain(nameof(OutboxDispatcher)).And.Contain(nameof(EventSubscriptionHost));
    }

    [Fact]
    public void Messaging__host_without_the_ports__runs_neither()
    {
        using var provider = Host(withPorts: false);

        var hosted = provider.GetServices<IHostedService>().Select(service => service.GetType().Name).ToList();

        hosted.Should().HaveCount(2).And.NotContain(nameof(OutboxDispatcher)).And.NotContain(nameof(EventSubscriptionHost));
    }

    [Fact]
    public void Messaging__host_without_a_database__registers_no_background_work()
    {
        var services = new ServiceCollection();

        services.AddPrismRagMessaging();
        services.AddPrismRagMessaging();

        services.Should().NotContain(descriptor => descriptor.ServiceType == typeof(IHostedService));
        services.Count(descriptor => descriptor.ServiceType == typeof(OutboxOptions)).Should().Be(1);
    }

    private static ServiceProvider Host(bool withPorts)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new PersistenceOptions { ConnectionString = "Host=localhost;Database=never_opened" });
        if (withPorts)
        {
            services.AddSingleton<IEventBus, InMemoryEventBus>();
            services.AddSingleton<IJobQueue>(new InMemoryJobQueue());
        }

        services.AddPrismRagMessaging();
        return services.BuildServiceProvider();
    }
}
