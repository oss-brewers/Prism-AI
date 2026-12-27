using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Following;
using Prism.Studio.Apps.Projection;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Streams;
using Prism.Studio.Artefacts;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Apps.Tests;

/// <summary>A response body that records what was written and when it was flushed.</summary>
internal sealed class RecordingBody : MemoryStream
{
    public List<string> Flushed { get; } = [];

    /// <summary>Records what each flush sent: the headers' flush, which sends no body, is left out.</summary>
    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        var text = Encoding.UTF8.GetString(ToArray());
        if (text.Length > _sent)
        {
            Flushed.Add(text[_sent..]);
            _sent = text.Length;
        }

        return Task.CompletedTask;
    }

    private int _sent;

    public string Text => Encoding.UTF8.GetString(ToArray());
}

/// <summary>T3.4: the framing of server-sent events, and nothing buffered.</summary>
public sealed class SseWriterTests
{
    private static (DefaultHttpContext Context, RecordingBody Body) Response()
    {
        var context = new DefaultHttpContext();
        var body = new RecordingBody();
        context.Response.Body = body;
        return (context, body);
    }

    [Fact]
    public void An_event_has_its_id_its_type_and_one_line_of_data()
    {
        SseWriter.Frame(new StudioEvent("3.1", "message.completed", JsonSerializer.SerializeToElement(new { text = "two\nlines" })))
            .Should().Be("id: 3.1\nevent: message.completed\ndata: {\"text\":\"two\\nlines\"}\n\n");
        SseWriter.Frame(new StudioEvent(string.Empty, "content.delta", JsonSerializer.SerializeToElement(new { text = "hi" }))).Should().StartWith("event: content.delta\n");
    }

    [Fact]
    public async Task Each_event_is_flushed_as_it_is_written_with_no_buffering_or_compression()
    {
        var (context, body) = Response();
        SseWriter.Start(context.Response);
        context.Response.ContentType.Should().Be("text/event-stream");
        context.Response.Headers.CacheControl.ToString().Should().Contain("no-transform");
        await SseWriter.WriteAsync(context.Response, new StudioEvent("1.0", "run.started", JsonSerializer.SerializeToElement(new { })), CancellationToken.None);
        body.Flushed.Should().ContainSingle().Which.Should().EndWith("\n\n");
        await SseWriter.WriteAsync(context.Response, new StudioEvent("2.0", "run.completed", JsonSerializer.SerializeToElement(new { })), CancellationToken.None);
        body.Flushed.Should().HaveCount(2);
        body.Flushed[1].Should().StartWith("id: 2.0");
    }

    private static async IAsyncEnumerable<StudioEvent> Slow(TimeSpan pause, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        yield return new StudioEvent("1.0", "run.started", JsonSerializer.SerializeToElement(new { }));
        await Task.Delay(pause, ct);
        yield return new StudioEvent("2.0", "run.completed", JsonSerializer.SerializeToElement(new { }));
    }

    [Fact]
    public async Task A_quiet_stream_gets_a_comment_and_a_slow_reader_sees_each_event_as_it_is_written()
    {
        var (context, body) = Response();
        await SseWriter.StreamAsync(context.Response, Slow(TimeSpan.FromMilliseconds(400)), TimeProvider.System, CancellationToken.None, CancellationToken.None, TimeSpan.FromMilliseconds(100));
        body.Flushed[0].Should().Contain("id: 1.0").And.NotContain("id: 2.0");
        body.Text.Should().Contain(": keep-alive").And.EndWith("id: 2.0\nevent: run.completed\ndata: {}\n\n");
    }

    [Fact]
    public async Task A_stopping_host_tells_the_client_to_reconnect()
    {
        var (context, body) = Response();
        using var stopping = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await SseWriter.StreamAsync(context.Response, Slow(TimeSpan.FromSeconds(30)), TimeProvider.System, stopping.Token, CancellationToken.None, TimeSpan.FromSeconds(10));
        body.Text.Should().EndWith("event: reconnect\ndata: {\"reason\":\"The server is restarting.\"}\n\n");
    }
}

/// <summary>T3.4: streams are limited for a user and for an instance.</summary>
public sealed class StreamLimitTests
{
    [Fact]
    public void A_user_and_an_instance_hold_at_most_their_streams()
    {
        var limits = new StreamLimits(perUser: 2, perInstance: 3);
        var a1 = limits.TryEnter("ana", out _);
        var a2 = limits.TryEnter("ana", out _);
        limits.TryEnter("ana", out var refusal).Should().BeNull();
        refusal!.Code.Should().Be(StudioErrors.RateLimited);
        var b1 = limits.TryEnter("bob", out _);
        limits.TryEnter("cy", out var full).Should().BeNull();
        full!.Message.Should().Contain("This server");
        limits.Open.Should().Be(3);
        a1!.Dispose();
        a1.Dispose();
        limits.Open.Should().Be(2);
        limits.TryEnter("ana", out _).Should().NotBeNull();
        a2!.Dispose();
        b1!.Dispose();
    }
}

/// <summary>T3.4: every run an app starts has one follower, which writes its turn whether or not anyone is connected.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RunFollowerTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (RunFollowerService Service, RunFollower Follower) Follower(RunnerRig rig, TimeSpan? lease = null)
    {
        var writer = new RunTurnWriter(rig.Sessions, rig.Links, TimeProvider.System);
        var follower = new RunFollower(rig.Apps, new RunComponents(rig.Agents, rig.Links, new AgentsEventProjector()), writer);
        return (new RunFollowerService(rig.Jobs, follower, new FollowerOptions { Lease = lease ?? TimeSpan.FromSeconds(30), Renew = TimeSpan.FromMilliseconds(200), Retry = TimeSpan.Zero },
            TimeProvider.System, NullLogger<RunFollowerService>.Instance), follower);
    }

    private static async Task<T> EventuallyAsync<T>(Func<Task<T>> read, Func<T, bool> done)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        var value = await read();
        while (!done(value) && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
            value = await read();
        }

        return value;
    }

    [Fact]
    public async Task The_turn_is_written_when_no_client_follows()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres, follow: true);
        rig.Agents.AddAgent(new FakeAgent("support--plain", "v1") { Output = "It shipped." });
        var app = await rig.LiveAppAsync(agent: "support--plain");
        var started = (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("Where?")), Ct)).Value;
        var (service, _) = Follower(rig);
        (await service.RunOnceAsync(Ct)).Should().Be(1);

        var link = await EventuallyAsync(() => rig.Links.GetAsync(Make.Acme, started.Run, Ct).AsTask(), l => l!.FinalStatus is not null);
        link!.FinalStatus.Should().Be("completed");
        var transcript = await rig.Sessions.ReadMessagesAsync(Make.Acme, started.Session!.Value, Ct);
        transcript.Select(m => (m.Role, m.Text)).Should().Equal(("user", "Where?"), ("assistant", "It shipped."));
        (await rig.Sessions.GetAsync(Make.Acme, started.Session.Value, Ct))!.BusyRun.Should().BeNull();
        (await service.RunOnceAsync(Ct)).Should().Be(0, "a followed run that ended leaves the queue");
    }

    [Fact]
    public async Task A_follower_that_is_replaced_writes_each_row_once_and_a_waiting_run_is_followed_again()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres, follow: true);
        var app = await rig.LiveAppAsync();
        var started = (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("Cancel it.")), Ct)).Value;
        var (service, follower) = Follower(rig);
        var run = new FollowedRun(Make.Acme, started.Run, app.Id, started.Session);

        (await follower.FollowAsync(run, Ct)).Should().Be(FollowOutcome.Unfinished, "the run waits for an answer");
        (await follower.FollowAsync(run, Ct)).Should().Be(FollowOutcome.Unfinished);
        var waiting = await rig.Sessions.ReadMessagesAsync(Make.Acme, started.Session!.Value, Ct);
        waiting.Select(m => m.Role).Should().Equal("user", "notice");
        waiting[1].Text.Should().Be("Which order?");
        (await rig.Sessions.GetAsync(Make.Acme, started.Session.Value, Ct))!.BusyRun.Should().Be(started.Run.Value, "a waiting run keeps its session");

        var pending = (await rig.Agents.GetPendingAsync(RunnerRig.Member().Principal, started.Run, Ct)).Single();
        await rig.Agents.AnswerAsync(RunnerRig.Member().Principal, started.Run, pending.Id, JsonElement.Parse("\"42\""), Ct);
        (await service.RunOnceAsync(Ct)).Should().Be(1, "the run's job went back to the queue when its stream closed before it ended");
        var link = await EventuallyAsync(() => rig.Links.GetAsync(Make.Acme, started.Run, Ct).AsTask(), l => l!.FinalStatus is not null);
        link!.FinalStatus.Should().Be("completed");
        (await follower.FollowAsync(run, Ct)).Should().Be(FollowOutcome.Ended);
        (await rig.Sessions.ReadMessagesAsync(Make.Acme, started.Session.Value, Ct)).Select(m => m.Role).Should().Equal("user", "notice", "assistant");
    }

    [Fact]
    public async Task A_lapsed_lease_lets_another_follower_take_the_run()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres, follow: true);
        var app = await rig.LiveAppAsync();
        await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("x")), Ct);
        var first = await rig.Jobs.LeaseAsync(RunFollowQueue.Queue, "dead-instance", 1, TimeSpan.FromMilliseconds(500), Ct);
        first.Should().ContainSingle();
        (await rig.Jobs.LeaseAsync(RunFollowQueue.Queue, "live-instance", 1, TimeSpan.FromSeconds(30), Ct)).Should().BeEmpty();
        await Task.Delay(800, Ct);
        var taken = await rig.Jobs.LeaseAsync(RunFollowQueue.Queue, "live-instance", 1, TimeSpan.FromSeconds(30), Ct);
        taken.Should().ContainSingle().Which.Id.Should().Be(first[0].Id);
        RunFollowQueue.Read(taken[0]).Run.Value.Should().StartWith("run_");
    }

    [Fact]
    public async Task A_session_is_released_when_its_run_fails_or_is_cancelled()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres, follow: true);
        var app = await rig.LiveAppAsync();
        var started = (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("x")), Ct)).Value;
        await rig.Agents.CancelAsync(RunnerRig.Member().Principal, started.Run, "changed my mind", Ct);
        var (_, follower) = Follower(rig);
        (await follower.FollowAsync(new FollowedRun(Make.Acme, started.Run, app.Id, started.Session), Ct)).Should().Be(FollowOutcome.Ended);
        (await rig.Links.GetAsync(Make.Acme, started.Run, Ct))!.FinalStatus.Should().Be("cancelled");
        (await rig.Sessions.GetAsync(Make.Acme, started.Session!.Value, Ct))!.BusyRun.Should().BeNull();
        (await rig.Sessions.ReadMessagesAsync(Make.Acme, started.Session.Value, Ct))[^1].Text.Should().Be("The run was cancelled: run.cancelled.");
    }
}

/// <summary>T3.4: a link whose follower died gets its final status from the component.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ReconcileTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task An_open_link_of_an_ended_run_is_closed_and_its_session_released()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RunnerRig.CreateAsync(postgres);
        rig.Agents.AddAgent(new FakeAgent("support--plain", "v1"));
        var app = await rig.LiveAppAsync(agent: "support--plain");
        var started = (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("x")), ct)).Value;
        var waiting = (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("y")) { Session = null }, ct)).Value;
        var question = await rig.LiveAppAsync(slug: "asks");
        var asks = (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(question.Id), RunnerRig.Member(), new AppInput("z")), ct)).Value;

        var reconciler = new RunReconciler(rig.Source, new SystemScope(new LoggingSystemScopeAuditor(NullLogger<LoggingSystemScopeAuditor>.Instance), TimeProvider.System),
            rig.Agents, new RunTurnWriter(rig.Sessions, rig.Links, TimeProvider.System), TimeProvider.System, NullLogger<RunReconciler>.Instance);
        (await reconciler.RunOnceAsync(ct)).Should().Be(0, "a link younger than the grace is a follower's");
        (await reconciler.RunOnceAsync(ct, TimeSpan.Zero)).Should().Be(2);
        (await rig.Links.GetAsync(Make.Acme, started.Run, ct))!.FinalStatus.Should().Be("completed");
        (await rig.Sessions.GetAsync(Make.Acme, started.Session!.Value, ct))!.BusyRun.Should().BeNull();
        (await rig.Links.GetAsync(Make.Acme, waiting.Run, ct))!.FinalStatus.Should().Be("completed");
        (await rig.Links.GetAsync(Make.Acme, asks.Run, ct))!.FinalStatus.Should().BeNull("a run that waits is not ended");
    }

    [Fact]
    public async Task The_application_role_keeps_the_partitions_ahead()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        (await new PartitionMaintenance(rig.Source).RunOnceAsync(TestContext.Current.CancellationToken)).Should().Be(0);
        await using var owner = new NpgsqlConnection(rig.Owner);
        await owner.OpenAsync(TestContext.Current.CancellationToken);
        await using var drop = new NpgsqlCommand($"DROP TABLE prism_studio.messages_{DateTime.UtcNow.AddMonths(2):yyyyMM}", owner);
        await drop.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        (await new PartitionMaintenance(rig.Source).RunOnceAsync(TestContext.Current.CancellationToken)).Should().Be(1);
    }
}

/// <summary>T3.4: a chat app with <c>cancelOnLeave</c> cancels its run after its only stream closes, unless one reopens on any instance.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class LeaveTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(App App, RunId Run)> ChatRunAsync(RunnerRig rig, bool cancelOnLeave = true, string slug = "chat")
    {
        var app = Make.App(slug: slug, kind: AppKind.Chat);
        app.PublishEntry(new AppEntry(ArtefactKind.Agent, "support--triage", "v1"), DateTimeOffset.UtcNow);
        if (cancelOnLeave)
        {
            app.SetOption("cancelOnLeave", true, DateTimeOffset.UtcNow);
        }

        (await rig.Apps.AddAsync(app, Ct)).Should().BeTrue();
        var started = (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("x")), Ct)).Value;
        return (app, started.Run);
    }

    private static LeaveCanceller Canceller(RunnerRig rig, TimeSpan grace) =>
        new(new PostgreSqlRunWatch(rig.Source, TimeProvider.System), rig.Apps, new RunComponents(rig.Agents, rig.Links, new AgentsEventProjector()),
            new SystemScope(new LoggingSystemScopeAuditor(NullLogger<LoggingSystemScopeAuditor>.Instance), TimeProvider.System), TimeProvider.System,
            NullLogger<LeaveCanceller>.Instance)
        { Grace = grace };

    private async Task<string> StatusAsync(RunnerRig rig, RunId run) => (await rig.Agents.GetRunAsync(RunnerRig.Member().Principal, run, Ct))!.Status;

    [Fact]
    public async Task The_run_is_cancelled_when_its_only_stream_closes_and_none_reopens()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var (app, run) = await ChatRunAsync(rig);
        var leaving = Canceller(rig, TimeSpan.FromMilliseconds(200));
        var stream = await leaving.AttachAsync(app, run, Ct);
        await stream!.DisposeAsync();
        await stream.DisposeAsync();
        await leaving.Pending;
        (await StatusAsync(rig, run)).Should().Be("Cancelled");
        (await leaving.SweepAsync(Ct)).Should().Be(0, "the run's watch was taken");
    }

    [Fact]
    public async Task A_stream_reopened_within_the_grace_or_a_second_stream_keeps_the_run()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var (app, run) = await ChatRunAsync(rig);
        var here = Canceller(rig, TimeSpan.FromMilliseconds(300));
        var there = Canceller(rig, TimeSpan.FromMilliseconds(300));
        var first = await here.AttachAsync(app, run, Ct);
        var second = await there.AttachAsync(app, run, Ct);
        await first!.DisposeAsync();
        await here.Pending;
        (await StatusAsync(rig, run)).Should().NotBe("Cancelled", "another stream is open");

        await second!.DisposeAsync();
        var reopened = await here.AttachAsync(app, run, Ct);
        await there.Pending;
        (await StatusAsync(rig, run)).Should().NotBe("Cancelled", "a stream reopened on another instance within the grace");
        await reopened!.DisposeAsync();
        await here.Pending;
        (await StatusAsync(rig, run)).Should().Be("Cancelled");
    }

    [Fact]
    public async Task The_sweep_cancels_a_run_whose_instance_stopped_and_other_apps_are_not_watched()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var (app, run) = await ChatRunAsync(rig);
        var watch = new PostgreSqlRunWatch(rig.Source, TimeProvider.System);
        await watch.AttachAsync(app.Workspace, run, app.Id, Ct);
        (await watch.DetachAsync(app.Workspace, run, Ct)).Should().BeTrue("the instance stopped before its grace ended");
        var sweep = Canceller(rig, TimeSpan.Zero);
        (await sweep.SweepAsync(Ct)).Should().Be(1);
        (await StatusAsync(rig, run)).Should().Be("Cancelled");
        (await watch.DetachAsync(app.Workspace, run, Ct)).Should().BeFalse("a run without a watch has no stream to close");

        var (plain, other) = await ChatRunAsync(rig, cancelOnLeave: false, slug: "plain");
        (await sweep.AttachAsync(plain, other, Ct)).Should().BeNull();
        var api = await rig.LiveAppAsync(slug: "api");
        api.SetOption("cancelOnLeave", true, DateTimeOffset.UtcNow);
        LeaveCanceller.CancelsOnLeave(api).Should().BeFalse("only a chat app cancels on leave");
        api.Entry().Value.Name.Should().Be("support--triage", "an option keeps the entry");
        FluentActions.Invoking(() => api.SetOption("entry", true, DateTimeOffset.UtcNow)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task A_run_that_already_ended_is_not_cancelled()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var (app, run) = await ChatRunAsync(rig);
        await rig.Agents.CancelAsync(RunnerRig.Member().Principal, run, null, Ct);
        var leaving = Canceller(rig, TimeSpan.Zero);
        await (await leaving.AttachAsync(app, run, Ct))!.DisposeAsync();
        await leaving.Pending;
        (await leaving.CancelIfLeftAsync(app.Workspace, run, app.Id, Ct)).Should().BeFalse();
    }
}
