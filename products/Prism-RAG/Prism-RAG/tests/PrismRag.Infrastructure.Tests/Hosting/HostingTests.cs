using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Tests.Plugins;

namespace PrismRag.Infrastructure.Tests.Hosting;

[Trait("Category", "Unit")]
public sealed class HostRolesTests
{
    [Theory]
    [InlineData("all")]
    [InlineData("ALL")]
    [InlineData(" all , ingestion ")]
    public void Parse__all__gives_every_role_the_host_may_have(string value)
    {
        var api = HostRoleOptions.FromConfiguration(Config.From((HostRoleOptions.Setting, value)), HostKind.Api);
        var worker = HostRoleOptions.FromConfiguration(Config.From((HostRoleOptions.Setting, value)), HostKind.Worker);

        api.Roles.Should().Be(HostRoles.Api | HostRoles.Background);
        worker.Roles.Should().Be(HostRoles.Background);
        worker.RoleNames.Should().Equal("ingestion", "compilation", "sync", "runs", "channels", "scheduler");
    }

    [Fact]
    public void Parse__a_list__gives_exactly_those_roles()
    {
        var asText = HostRoleOptions.FromConfiguration(Config.From((HostRoleOptions.Setting, "ingestion, Scheduler")), HostKind.Worker);
        var asArray = HostRoleOptions.FromConfiguration(
            Config.From(($"{HostRoleOptions.Setting}:0", "ingestion"), ($"{HostRoleOptions.Setting}:1", "scheduler")), HostKind.Worker);

        asText.Roles.Should().Be(HostRoles.Ingestion | HostRoles.Scheduler);
        asArray.Roles.Should().Be(asText.Roles);
        asText.RoleNames.Should().Equal("ingestion", "scheduler");
        asText.Kind.Should().Be(HostKind.Worker);
    }

    [Fact]
    public void Parse__an_unknown_role__fails_and_lists_the_roles()
    {
        var act = () => HostRoleOptions.FromConfiguration(Config.From((HostRoleOptions.Setting, "ingestion,indexing")), HostKind.Worker);

        var exception = act.Should().Throw<HostConfigurationException>().Which;
        exception.Setting.Should().Be("Prism:Rag:Host:Roles");
        exception.Message.Should().Contain("'indexing'").And.Contain("compilation").And.Contain("or all");
    }

    [Theory]
    [InlineData(null, HostRoles.Api)]
    [InlineData("", HostRoles.Api)]
    [InlineData("runs", HostRoles.Api | HostRoles.Runs)]
    [InlineData("api", HostRoles.Api)]
    [InlineData("api,channels", HostRoles.Api | HostRoles.Channels)]
    public void Parse__the_api_host__always_has_the_api_role(string? value, HostRoles expected)
    {
        var options = HostRoleOptions.FromConfiguration(Config.From((HostRoleOptions.Setting, value)), HostKind.Api);

        options.Roles.Should().Be(expected);
        options.RoleNames[0].Should().Be("api");
    }

    [Fact]
    public void Parse__the_worker__rejects_the_api_role_and_runs_every_background_role_by_default()
    {
        var withApi = () => HostRoleOptions.FromConfiguration(Config.From((HostRoleOptions.Setting, "api,ingestion")), HostKind.Worker);
        var byDefault = HostRoleOptions.FromConfiguration(Config.Empty, HostKind.Worker);

        withApi.Should().Throw<HostConfigurationException>().WithMessage("*serves no public HTTP*");
        byDefault.Roles.Should().Be(HostRoles.Background);
    }

    [Fact]
    public void RoleGate__opens_only_for_the_roles_of_the_host()
    {
        var gate = new RoleGate(HostRoleOptions.FromConfiguration(Config.From((HostRoleOptions.Setting, "ingestion,sync")), HostKind.Worker));

        gate.IsEnabled(HostRoles.Ingestion).Should().BeTrue();
        gate.IsEnabled(HostRoles.Ingestion | HostRoles.Sync).Should().BeTrue();
        gate.IsEnabled(HostRoles.Ingestion | HostRoles.Runs).Should().BeFalse("the host must run every role that is asked about");
        gate.IsEnabled(HostRoles.Api).Should().BeFalse();
        gate.IsEnabled(HostRoles.None).Should().BeFalse();
        FluentActions.Invoking(() => new RoleGate(null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void AddHostedServiceForRole__registers_the_service_only_when_the_role_is_on()
    {
        var services = new ServiceCollection();
        var options = services.AddHostRoles(Config.From((HostRoleOptions.Setting, "ingestion")), HostKind.Worker);

        services.AddHostedServiceForRole<IngestionService>(options, HostRoles.Ingestion);
        services.AddHostedServiceForRole<SchedulerService>(options, HostRoles.Scheduler);

        using var provider = services.BuildServiceProvider();
        provider.GetServices<IHostedService>().Should().ContainSingle().Which.Should().BeOfType<IngestionService>();
        provider.GetRequiredService<RoleGate>().Options.Should().BeSameAs(options);
        provider.GetRequiredService<HostRoleOptions>().Should().BeSameAs(options);
    }

    private sealed class IngestionService : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
    }

    private sealed class SchedulerService : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
    }
}

[Trait("Category", "Unit")]
public sealed class GracefulShutdownTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Stopping__stops_intake_first()
    {
        var shutdown = new GracefulShutdown(new FakeTimeProvider(), NullLogger<GracefulShutdown>.Instance);
        var acceptingInHook = true;
        shutdown.OnRelease(_ =>
        {
            acceptingInHook = shutdown.IsAcceptingWork;
            return Task.CompletedTask;
        });

        shutdown.IsAcceptingWork.Should().BeTrue();
        using (shutdown.TryBeginWork())
        {
            shutdown.InFlight.Should().Be(1);
        }

        await shutdown.StoppingAsync(Cancellation);

        shutdown.IsAcceptingWork.Should().BeFalse();
        acceptingInHook.Should().BeFalse("intake stopped before anything was released");
        shutdown.TryBeginWork().Should().BeNull("a host that is stopping leaves new work for another host");
    }

    [Fact]
    public async Task Stopping__waits_for_work_in_flight_and_ends_as_soon_as_it_is_done()
    {
        var time = new FakeTimeProvider();
        var shutdown = new GracefulShutdown(time, NullLogger<GracefulShutdown>.Instance) { DrainWindow = TimeSpan.FromSeconds(30) };
        var released = false;
        shutdown.OnRelease(_ =>
        {
            released = true;
            return Task.CompletedTask;
        });
        var first = shutdown.TryBeginWork()!;
        var second = shutdown.TryBeginWork()!;

        var stopping = shutdown.StoppingAsync(Cancellation);
        time.Advance(TimeSpan.FromSeconds(5));
        first.Dispose();
        first.Dispose();

        stopping.IsCompleted.Should().BeFalse("one piece of work is still in flight, and ending the other twice counts once");
        released.Should().BeFalse();
        second.Dispose();
        await stopping;

        released.Should().BeTrue();
        shutdown.InFlight.Should().Be(0);
    }

    [Fact]
    public async Task Stopping__waits_no_longer_than_the_drain_window_and_then_releases()
    {
        var time = new FakeTimeProvider();
        var shutdown = new GracefulShutdown(time, NullLogger<GracefulShutdown>.Instance) { DrainWindow = TimeSpan.FromSeconds(10) };
        var released = new List<string>();
        shutdown.OnRelease(_ =>
        {
            released.Add("leases");
            return Task.CompletedTask;
        });
        shutdown.OnRelease(_ =>
        {
            released.Add("jobs");
            return Task.CompletedTask;
        });
        using var stuck = shutdown.TryBeginWork();

        var stopping = shutdown.StoppingAsync(Cancellation);
        time.Advance(TimeSpan.FromSeconds(9));
        stopping.IsCompleted.Should().BeFalse();
        time.Advance(TimeSpan.FromSeconds(2));
        await stopping;

        released.Should().Equal(["leases", "jobs"], "what is still held is given back even when the work did not finish");
        shutdown.InFlight.Should().Be(1);
    }

    [Fact]
    public async Task Stopping__when_the_host_gives_up_waiting__still_releases()
    {
        var shutdown = new GracefulShutdown(new FakeTimeProvider(), NullLogger<GracefulShutdown>.Instance);
        var released = false;
        shutdown.OnRelease(_ =>
        {
            released = true;
            return Task.CompletedTask;
        });
        using var stuck = shutdown.TryBeginWork();
        using var hostTimeout = new CancellationTokenSource();

        var stopping = shutdown.StoppingAsync(hostTimeout.Token);
        await hostTimeout.CancelAsync();
        await stopping;

        released.Should().BeTrue();
    }

    [Theory]
    [InlineData("5", 5)]
    [InlineData("0", 0)]
    [InlineData("2.5", 2.5)]
    public void Configure__reads_the_drain_window(string value, double seconds)
    {
        var shutdown = new GracefulShutdown(new FakeTimeProvider(), NullLogger<GracefulShutdown>.Instance)
            .Configure(Config.From((GracefulShutdown.DrainSetting, value)));

        shutdown.DrainWindow.Should().Be(TimeSpan.FromSeconds(seconds));
    }

    [Theory]
    [InlineData("soon")]
    [InlineData("-1")]
    [InlineData("99999")]
    public void Configure__a_drain_window_that_makes_no_sense__fails_and_names_the_setting(string value)
    {
        var shutdown = new GracefulShutdown(new FakeTimeProvider(), NullLogger<GracefulShutdown>.Instance);

        var act = () => shutdown.Configure(Config.From((GracefulShutdown.DrainSetting, value)));

        act.Should().Throw<HostConfigurationException>().Which.Setting.Should().Be("Prism:Rag:Host:ShutdownDrainSeconds");
        new GracefulShutdown(new FakeTimeProvider(), NullLogger<GracefulShutdown>.Instance).Configure(Config.Empty).DrainWindow.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Lifecycle__only_stopping_does_anything()
    {
        var shutdown = new GracefulShutdown(new FakeTimeProvider(), NullLogger<GracefulShutdown>.Instance);

        await shutdown.StartingAsync(Cancellation);
        await shutdown.StartAsync(Cancellation);
        await shutdown.StartedAsync(Cancellation);
        shutdown.IsAcceptingWork.Should().BeTrue();
        await shutdown.StopAsync(Cancellation);
        await shutdown.StoppedAsync(Cancellation);
        shutdown.IsAcceptingWork.Should().BeTrue("only the stopping phase closes the intake");
    }
}

[Trait("Category", "Unit")]
public sealed class HostHeartbeatServiceTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Execute__writes_a_heartbeat_at_once_and_then_at_every_interval()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 25, 8, 0, 0, TimeSpan.Zero));
        var writer = new RecordingWriter();
        var roles = HostRoleOptions.FromConfiguration(Config.From((HostRoleOptions.Setting, "ingestion")), HostKind.Worker);
        using var service = new HostHeartbeatService(writer, roles, time) { Interval = TimeSpan.FromSeconds(15) };

        await service.StartAsync(Cancellation);
        await writer.WaitForAsync(1, Cancellation);
        time.Advance(TimeSpan.FromSeconds(15));
        await writer.WaitForAsync(2, Cancellation);
        await service.StopAsync(Cancellation);

        writer.Heartbeats.Should().HaveCount(2);
        var first = writer.Heartbeats[0];
        first.HostId.Should().Be(service.HostId).And.Contain(":");
        first.Kind.Should().Be(HostKind.Worker);
        first.Roles.Should().Equal("ingestion");
        first.At.Should().Be(new DateTimeOffset(2026, 11, 25, 8, 0, 0, TimeSpan.Zero));
        first.Version.Should().NotBeNullOrEmpty().And.NotContain("+");
        writer.Heartbeats[1].At.Should().Be(first.At.AddSeconds(15));
    }

    [Fact]
    public async Task NullWriter__records_nothing_and_never_fails()
    {
        var writer = new NullHostHeartbeatWriter();

        await writer.WriteAsync(new HostHeartbeat("host:1", HostKind.Api, ["api"], "0.1.0", DateTimeOffset.UnixEpoch), Cancellation);
    }

    private sealed class RecordingWriter : IHostHeartbeatWriter
    {
        private readonly Lock _gate = new();
        private readonly List<HostHeartbeat> _heartbeats = [];

        public IReadOnlyList<HostHeartbeat> Heartbeats
        {
            get
            {
                lock (_gate)
                {
                    return [.. _heartbeats];
                }
            }
        }

        public Task WriteAsync(HostHeartbeat heartbeat, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _heartbeats.Add(heartbeat);
            }

            return Task.CompletedTask;
        }

        public Task WaitForAsync(int count, CancellationToken cancellationToken) =>
            PrismRag.Testing.Infrastructure.Eventually.BecomesTrueAsync(() => Heartbeats.Count >= count, $"{count} heartbeat(s)", cancellationToken: cancellationToken);
    }
}
