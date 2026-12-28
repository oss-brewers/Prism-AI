using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Following;
using Prism.Studio.Apps.Triggers;
using Prism.Studio.Artefacts;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Apps.Tests;

/// <summary>A clock a test sets.</summary>
internal sealed class SetClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>What the trigger tests share: a schedule app, schedules written to the store, and the runs an app's link records.</summary>
internal static class Triggered
{
    /// <summary>London's zone by the name this platform knows: an IANA name, or on Windows, where the invariant globalisation of Studio's processes
    /// has no IANA names, its Windows name.</summary>
    public static string London => OperatingSystem.IsWindows() ? "GMT Standard Time" : "Europe/London";

    /// <summary>Tokyo's zone, likewise.</summary>
    public static string Tokyo => OperatingSystem.IsWindows() ? "Tokyo Standard Time" : "Asia/Tokyo";

    public static SystemScope System() => new(new LoggingSystemScopeAuditor(NullLogger<LoggingSystemScopeAuditor>.Instance), TimeProvider.System);

    public static async Task<App> ScheduleAppAsync(RunnerRig rig, string slug = "nightly", bool disabled = false)
    {
        rig.Agents.AddAgent(new FakeAgent("support--plain", "v1") { Output = "Done." });
        var app = Make.App(slug: slug, kind: AppKind.Schedule);
        app.PublishEntry(new AppEntry(ArtefactKind.Agent, "support--plain", "v1"), DateTimeOffset.UtcNow);
        if (disabled)
        {
            app.Disable(DateTimeOffset.UtcNow);
        }

        await rig.Apps.AddAsync(app, CancellationToken.None);
        return app;
    }

    public static async Task<Guid> ScheduleAsync(RunnerRig rig, App app, string cron, DateTimeOffset? next, string onMissed = "run_once", string zone = "UTC")
    {
        var id = Guid.CreateVersion7();
        await using var tx = await rig.Source.BeginForAsync(app.Workspace, CancellationToken.None);
        await using (var insert = tx.Command("""
            INSERT INTO prism_studio.schedules (id, workspace_id, app_id, cron, time_zone, input, on_missed, next_due_at, created_by, created_at, updated_at)
            VALUES (@id, @w, @app, @cron, @zone, '{"text":"Report.","fields":{"day":"today"}}', @missed, @next, gen_random_uuid(), now(), now())
            """))
        {
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("w", app.Workspace.Value);
            insert.Parameters.AddWithValue("app", app.Id);
            insert.Parameters.AddWithValue("cron", cron);
            insert.Parameters.AddWithValue("zone", zone);
            insert.Parameters.AddWithValue("missed", onMissed);
            insert.Parameters.Add(new NpgsqlParameter("next", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = (object?)next ?? DBNull.Value });
            await insert.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync(CancellationToken.None);
        return id;
    }

    public static async Task<T> ScalarAsync<T>(RunnerRig rig, string sql, params (string Name, object Value)[] parameters)
    {
        await using var tx = await rig.Source.BeginForAsync(Make.Acme, CancellationToken.None);
        await using var command = tx.Command(sql);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var scalar = await command.ExecuteScalarAsync();
        return scalar is DateTime utc && typeof(T) == typeof(DateTimeOffset) ? (T)(object)new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)) : (T)scalar!;
    }

    public static Task<long> RunsAsync(RunnerRig rig, App app, string trigger) =>
        ScalarAsync<long>(rig, "SELECT count(*) FROM prism_studio.run_links WHERE app_id = @app AND trigger = @trigger", ("app", app.Id), ("trigger", trigger));
}

/// <summary>T9.4, component: the dispatch of schedules (L07, section 7.1). Two dispatchers at once fire each due time once, and its run starts once
/// whatever else repeats it; a daylight-saving gap runs when the clocks go forward and an overlap runs once; a missed time is skipped or run once; a run
/// starts within a minute of its time; five failures in a row disable a schedule and tell its owner. Adapted from the moved schedule runner's tests.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ScheduleDispatchTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ScheduleDispatcher Dispatcher(RunnerRig rig, TimeProvider? time = null) =>
        new(rig.Source, Triggered.System(), time ?? TimeProvider.System, NullLogger<ScheduleDispatcher>.Instance);

    private static ScheduleRuns Runs(RunnerRig rig) =>
        new(rig.Jobs, rig.Source, rig.Runner, new OutboxWriter(TimeProvider.System), TimeProvider.System, NullLogger<ScheduleRuns>.Instance);

    [Fact]
    public void A_time_of_day_is_read_in_the_schedule_s_zone_summer_and_winter()
    {
        ScheduleCron.NextAfter("0 9 * * *", Triggered.London, new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero))
            .Should().Be(new DateTimeOffset(2026, 7, 1, 8, 0, 0, TimeSpan.Zero), "09:00 in summer is 08:00 UTC");
        ScheduleCron.NextAfter("0 9 * * *", Triggered.London, new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero))
            .Should().Be(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), "and in winter 09:00 UTC");
    }

    [Fact]
    public void A_time_the_clocks_skip_runs_when_they_go_forward_and_one_they_repeat_runs_once()
    {
        // 29 March 2026: London's clocks go from 01:00 GMT to 02:00 BST, so 01:30 does not happen that night.
        var gap = ScheduleCron.NextAfter("30 1 * * *", Triggered.London, new DateTimeOffset(2026, 3, 28, 12, 0, 0, TimeSpan.Zero));
        gap.Should().Be(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero), "the skipped 01:30 runs when the clocks go forward, at 02:00 BST");
        ScheduleCron.NextAfter("30 1 * * *", Triggered.London, gap!.Value).Should().Be(new DateTimeOffset(2026, 3, 30, 0, 30, 0, TimeSpan.Zero));

        // 25 October 2026: 02:00 BST goes back to 01:00 GMT, so 01:30 happens twice; it runs at the first.
        var overlap = ScheduleCron.NextAfter("30 1 * * *", Triggered.London, new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero));
        overlap.Should().Be(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero));
        ScheduleCron.NextAfter("30 1 * * *", Triggered.London, overlap!.Value).Should().Be(new DateTimeOffset(2026, 10, 26, 1, 30, 0, TimeSpan.Zero),
            "the repeated 01:30 does not run a second time");
    }

    [Fact]
    public void An_expression_or_a_zone_that_cannot_be_read_is_refused_with_its_field()
    {
        ScheduleCron.Parse("every day", "UTC").Error!.Fields.Select(f => f.Field).Should().Equal("cron");
        ScheduleCron.Parse("0 9 * * *", "Mars/Olympus").Error!.Fields.Select(f => f.Field).Should().Equal("timeZone");
        ScheduleCron.Parse("0 9 * * 1-5", Triggered.Tokyo).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Two_dispatchers_at_once_fire_each_due_time_once_and_it_starts_one_run()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var app = await Triggered.ScheduleAppAsync(rig);
        var due = DateTimeOffset.UtcNow.AddSeconds(-2);
        var schedule = await Triggered.ScheduleAsync(rig, app, "* * * * *", due);

        var outcomes = await Task.WhenAll(Dispatcher(rig).RunOnceAsync(Ct), Dispatcher(rig).RunOnceAsync(Ct));

        outcomes.SelectMany(o => o.Fired).Should().ContainSingle().Which.Schedule.Should().Be(schedule);
        (await Dispatcher(rig).RunOnceAsync(Ct)).Fired.Should().BeEmpty("the schedule moved on to its next time");
        var next = await Triggered.ScalarAsync<DateTimeOffset>(rig, "SELECT next_due_at FROM prism_studio.schedules WHERE id = @id", ("id", schedule));
        next.Should().BeAfter(DateTimeOffset.UtcNow.AddSeconds(-1)).And.BeOnOrBefore(DateTimeOffset.UtcNow.AddMinutes(1));

        // The same due time enqueued again, as by a dispatcher that died before it moved the schedule: still one run.
        await using (var tx = await rig.Source.BeginForAsync(Make.Acme, Ct))
        {
            await using var job = tx.Command("""
                INSERT INTO prism_studio.jobs (id, workspace_id, queue, kind, payload, available_at, created_at)
                SELECT gen_random_uuid(), workspace_id, queue, kind, payload, available_at, created_at FROM prism_studio.jobs WHERE queue = 'apps.schedule'
                """);
            await job.ExecuteNonQueryAsync(Ct);
            await tx.CommitAsync(Ct);
        }

        await Task.WhenAll(Runs(rig).RunOnceAsync(Ct), Runs(rig).RunOnceAsync(Ct));
        await Runs(rig).RunOnceAsync(Ct);

        (await Triggered.RunsAsync(rig, app, "schedule")).Should().Be(1, "the key schedule:<id>:<due> makes one due time one run");
        var run = await Triggered.ScalarAsync<string>(rig, "SELECT last_run_id FROM prism_studio.schedules WHERE id = @id", ("id", schedule));
        var link = (await rig.Links.GetAsync(Make.Acme, new RunId(run), Ct))!;
        (link.Trigger, link.StartedBy, link.StartedByKind).Should().Be((RunTrigger.Schedule, $"app:{app.Id}", "app"), "a schedule's run carries the app's own principal");
        rig.Agents.StartOf(Make.Acme, link.Run)!.Detached.Should().BeTrue("nobody holds a schedule's stream");
    }

    [Fact]
    public async Task A_run_starts_within_a_minute_of_its_time()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var app = await Triggered.ScheduleAppAsync(rig);
        // The dispatch runs every 15 seconds and the job queue every second: a time is at most that late.
        var due = DateTimeOffset.UtcNow.AddSeconds(-15);
        await Triggered.ScheduleAsync(rig, app, "*/5 * * * *", due);

        await Dispatcher(rig).RunOnceAsync(Ct);
        await Runs(rig).RunOnceAsync(Ct);

        var started = await Triggered.ScalarAsync<DateTimeOffset>(rig, "SELECT started_at FROM prism_studio.run_links WHERE app_id = @app", ("app", app.Id));
        (started - due).Should().BeLessThan(TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task The_dispatch_records_the_age_of_the_oldest_due_schedule_as_the_schedulers_lag__and_nought_when_none_is_due()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var app = await Triggered.ScheduleAppAsync(rig);
        await Triggered.ScheduleAsync(rig, app, "* * * * *", DateTimeOffset.UtcNow.AddSeconds(-30));
        var lags = new System.Collections.Concurrent.ConcurrentQueue<double>();
        using var meter = new System.Diagnostics.Metrics.MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Name == "prism.studio.scheduler.lag")
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        meter.SetMeasurementEventCallback<double>((_, value, _, _) => lags.Enqueue(value));
        meter.Start();

        await Dispatcher(rig).RunOnceAsync(Ct);
        await Dispatcher(rig).RunOnceAsync(Ct);

        lags.Should().Contain(lag => lag >= 25 && lag < 120, "the schedule was due half a minute ago");
        lags.Should().Contain(0d, "after the dispatch nothing is due");
    }

    [Theory]
    [InlineData("skip", 0)]
    [InlineData("run_once", 1)]
    public async Task A_time_missed_by_more_than_a_minute_is_skipped_or_run_once_as_the_schedule_says(string onMissed, int runs)
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var app = await Triggered.ScheduleAppAsync(rig);
        // Five times missed while no dispatcher ran.
        var schedule = await Triggered.ScheduleAsync(rig, app, "* * * * *", DateTimeOffset.UtcNow.AddMinutes(-5), onMissed);

        var outcome = await Dispatcher(rig).RunOnceAsync(Ct);
        await Runs(rig).RunOnceAsync(Ct);

        outcome.Fired.Should().HaveCount(runs);
        outcome.Skipped.Should().HaveCount(1 - runs);
        (await Triggered.RunsAsync(rig, app, "schedule")).Should().Be(runs, "however many were missed, at most one run makes up for them");
        (await Triggered.ScalarAsync<DateTimeOffset>(rig, "SELECT next_due_at FROM prism_studio.schedules WHERE id = @id", ("id", schedule)))
            .Should().BeAfter(DateTimeOffset.UtcNow.AddSeconds(-1), "the schedule waits for its next time after now");
        if (onMissed == "skip")
        {
            (await Triggered.ScalarAsync<string>(rig, "SELECT last_error FROM prism_studio.schedules WHERE id = @id", ("id", schedule))).Should().Contain("skipped");
        }
    }

    [Fact]
    public async Task A_dispatch_across_daylight_saving_fires_the_skipped_time_once_and_the_repeated_time_once()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var app = await Triggered.ScheduleAppAsync(rig);
        var clock = new SetClock(new DateTimeOffset(2026, 10, 25, 0, 30, 5, TimeSpan.Zero));
        var schedule = await Triggered.ScheduleAsync(rig, app, "30 1 * * *", new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), zone: Triggered.London);

        (await Dispatcher(rig, clock).RunOnceAsync(Ct)).Fired.Should().ContainSingle("01:30 BST is due");
        clock.Now = new DateTimeOffset(2026, 10, 25, 1, 30, 5, TimeSpan.Zero);
        (await Dispatcher(rig, clock).RunOnceAsync(Ct)).Fired.Should().BeEmpty("01:30 GMT, the same wall-clock time again, is not");
        (await Triggered.ScalarAsync<DateTimeOffset>(rig, "SELECT next_due_at FROM prism_studio.schedules WHERE id = @id", ("id", schedule)))
            .Should().Be(new DateTimeOffset(2026, 10, 26, 1, 30, 0, TimeSpan.Zero));

        clock.Now = new DateTimeOffset(2026, 3, 29, 1, 0, 5, TimeSpan.Zero);
        var spring = await Triggered.ScheduleAsync(rig, app, "30 1 * * *", ScheduleCron.NextAfter("30 1 * * *", Triggered.London, new DateTimeOffset(2026, 3, 28, 12, 0, 0, TimeSpan.Zero)),
            zone: Triggered.London);
        (await Dispatcher(rig, clock).RunOnceAsync(Ct)).Fired.Should().ContainSingle(f => f.Schedule == spring, "the night without 01:30 still runs, at 02:00 BST");
    }

    [Fact]
    public async Task Five_failures_in_a_row_disable_a_schedule_and_tell_its_owner_and_a_run_s_end_is_counted_once()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var app = await Triggered.ScheduleAppAsync(rig, disabled: true);
        var schedule = await Triggered.ScheduleAsync(rig, app, "* * * * *", DateTimeOffset.UtcNow.AddMinutes(1));
        var runs = Runs(rig);

        for (var i = 0; i < ScheduleRuns.FailureLimit; i++)
        {
            var payload = JsonSerializer.SerializeToElement(new { schedule, app = app.Id, due = DateTimeOffset.UtcNow.AddMinutes(-i) });
            await runs.FireAsync(new LeasedJob(Guid.NewGuid(), Make.Acme.Value, ScheduleDispatcher.Queue, ScheduleDispatcher.Kind, payload, 1, null, DateTimeOffset.UtcNow), Ct);
        }

        (await Triggered.ScalarAsync<bool>(rig, "SELECT enabled FROM prism_studio.schedules WHERE id = @id", ("id", schedule))).Should().BeFalse();
        (await Triggered.ScalarAsync<int>(rig, "SELECT consecutive_failures FROM prism_studio.schedules WHERE id = @id", ("id", schedule))).Should().Be(5);
        (await Triggered.ScalarAsync<string>(rig, "SELECT last_error FROM prism_studio.schedules WHERE id = @id", ("id", schedule))).Should().Be("studio.app.disabled");
        (await Triggered.ScalarAsync<long>(rig, "SELECT count(*) FROM prism_studio.outbox_messages WHERE type = 'studio.schedule.disabled'")).Should().Be(1, "its owner is told once");
        (await Triggered.ScalarAsync<long>(rig, "SELECT count(*) FROM prism_studio.audit_outbox WHERE entry->>'action' = 'studio.schedule.disabled'")).Should().Be(1);

        // A run that failed, read twice by a follower that was replaced, counts once; a completed run clears the count.
        var other = await Triggered.ScheduleAsync(rig, app, "* * * * *", DateTimeOffset.UtcNow.AddMinutes(1));
        await using (var tx = await rig.Source.BeginForAsync(Make.Acme, Ct))
        {
            await using var update = tx.Command("UPDATE prism_studio.schedules SET last_run_id = 'run_failed1' WHERE id = @id");
            update.Parameters.AddWithValue("id", other);
            await update.ExecuteNonQueryAsync(Ct);
            await tx.CommitAsync(Ct);
        }

        var outcomes = new TriggerOutcomes(rig.Source, new OutboxWriter(TimeProvider.System), runs);
        var failed = new StudioEvent("9.0", "run.failed", JsonSerializer.SerializeToElement(new { code = "model.unavailable" }));
        var followed = new FollowedRun(Make.Acme, new RunId("run_failed1"), app.Id, null);
        await outcomes.RunEndedAsync(followed, "failed", failed, Ct);
        await outcomes.RunEndedAsync(followed, "failed", failed, Ct);
        (await Triggered.ScalarAsync<int>(rig, "SELECT consecutive_failures FROM prism_studio.schedules WHERE id = @id", ("id", other))).Should().Be(1);
        (await Triggered.ScalarAsync<long>(rig, "SELECT count(*) FROM prism_studio.outbox_messages WHERE type = 'studio.run.failed'")).Should().Be(2,
            "the event is told at least once; an outbound delivery of it is one per event");
    }
}

/// <summary>T9.4, component: an app of a flow that names a topic starts on a domain event (L07, section 7.3): the subscriptions follow the apps, an event
/// delivered twice starts one run with the key <c>event:&lt;id&gt;</c>, the event is the run's input, and a disabled app's subscription ends.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class EventTriggerTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<App> FlowAppAsync(RunnerRig rig, string topic)
    {
        var app = Make.App(slug: "on-order", design: DesignKind.Flow);
        app.PublishEntry(new AppEntry(ArtefactKind.Workflow, "support--flow", "1.0.0"), DateTimeOffset.UtcNow);
        app.Configure(JsonSerializer.SerializeToElement(new { @event = new { topic } }), DateTimeOffset.UtcNow);
        await rig.Apps.AddAsync(app, Ct);
        return app;
    }

    [Fact]
    public async Task An_event_delivered_twice_starts_one_run_with_the_event_as_its_input()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var app = await FlowAppAsync(rig, "orders.*");
        using var triggers = new EventTriggers(rig.Source, Triggered.System(), rig.Runner, NullLogger<EventTriggers>.Instance, rig.Runs);

        (await triggers.ReconcileAsync(Ct)).Should().Be(1);
        rig.Runs.Subscriptions.Should().ContainSingle().Which.Should().Be((Make.Acme, "orders.*", EventTriggers.GroupOf(app.Id)));

        var placed = new FlowDomainEvent("evt-0001", "orders.placed", JsonSerializer.SerializeToElement(new { order = "A-7" })) { CorrelationKey = "A-7" };
        (await rig.Runs.DeliverAsync(Make.Acme, placed, Ct)).Should().Be(1);
        await rig.Runs.DeliverAsync(Make.Acme, placed, Ct);
        await rig.Runs.DeliverAsync(Make.Globex, placed with { Id = "evt-0009" }, Ct);

        (await Triggered.RunsAsync(rig, app, "event")).Should().Be(1, "the key event:<id> makes a redelivered event one run, and another workspace's event is not this one's");
        var run = await Triggered.ScalarAsync<string>(rig, "SELECT run_id FROM prism_studio.run_links WHERE app_id = @app", ("app", app.Id));
        var link = (await rig.Links.GetAsync(Make.Acme, new RunId(run), Ct))!;
        link.StartedBy.Should().Be($"app:{app.Id}");
        var context = (await rig.Runs.ReadEventsAsync(AppRunnerPrincipal(app), link.ComponentRef, 0, false, Ct).ToListAsync(Ct))
            .First(e => e.Type == "workflow.started").Payload.GetProperty("context");
        context.GetProperty("inputs").GetProperty("order").GetString().Should().Be("A-7");
        context.GetProperty("inputs").GetProperty("event").GetProperty("topic").GetString().Should().Be("orders.placed");

        await rig.Runs.DeliverAsync(Make.Acme, placed with { Id = "evt-0002" }, Ct);
        (await Triggered.RunsAsync(rig, app, "event")).Should().Be(2, "another event is another run");
    }

    [Fact]
    public async Task The_subscriptions_follow_the_apps_a_changed_topic_and_a_disabled_app()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var app = await FlowAppAsync(rig, "orders.placed");
        using var triggers = new EventTriggers(rig.Source, Triggered.System(), rig.Runner, NullLogger<EventTriggers>.Instance, rig.Runs);
        await triggers.ReconcileAsync(Ct);
        (await triggers.ReconcileAsync(Ct)).Should().Be(0, "a subscription is kept, not made again");

        app.Configure(JsonSerializer.SerializeToElement(new { @event = new { topic = "orders.shipped" } }), DateTimeOffset.UtcNow);
        await rig.Apps.UpdateAsync(app, Ct);
        await triggers.ReconcileAsync(Ct);
        rig.Runs.Subscriptions.Should().ContainSingle().Which.Filter.Should().Be("orders.shipped");

        app.Disable(DateTimeOffset.UtcNow);
        await rig.Apps.UpdateAsync(app, Ct);
        await triggers.ReconcileAsync(Ct);
        rig.Runs.Subscriptions.Should().BeEmpty("a disabled app starts nothing");
        triggers.Subscribed.Should().BeEmpty();
    }

    [Fact]
    public void A_topic_is_segments_or_patterns()
    {
        EventTriggers.IsTopic("orders.placed").Should().BeTrue();
        EventTriggers.IsTopic("orders.*.eu").Should().BeTrue();
        EventTriggers.IsTopic("orders.#").Should().BeTrue();
        EventTriggers.IsTopic("orders..placed").Should().BeFalse();
        EventTriggers.IsTopic("orders placed").Should().BeFalse();
        FakeRunPlane.Matches("orders.*", "orders.placed").Should().BeTrue();
        FakeRunPlane.Matches("orders.*", "orders.placed.eu").Should().BeFalse();
        FakeRunPlane.Matches("orders.#", "orders.placed.eu").Should().BeTrue();
    }

    private static Principal AppRunnerPrincipal(App app) => Running.AppRunner.AppPrincipal(app);
}
