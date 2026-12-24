using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Hosting.InProcess;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Hosting;

/// <summary>WP-1.8: what the in-process host does beyond <c>TCK-RUNHOST</c> (design 08, section 2): it refuses to start a run the stores do not
/// have, gives a run up when the step keeps failing as a failure of the host, gives it up to a segment that superseded it, forgets a tenant's
/// runs, and stops when it is disposed.</summary>
[Trait("Category", "Component")]
public sealed class InProcessRunHostTests
{
    private static readonly TenantId Tenant = new("acme");

    [Fact]
    public async Task A_run_the_stores_do_not_have_is_refused_and_leaves_nothing()
    {
        await using var services = Services(Stepper.Of(_ => throw new InvalidOperationException("not reached")));
        var host = services.GetRequiredService<IRunHost>();
        var run = RunId.New(TimeProvider.System);

        var start = async () => await host.StartAsync(Start(run), Ct);

        (await start.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotFound);
        (await host.GetStateAsync(Tenant, run, Ct)).Should().BeNull();
        ((InProcessRunHost)host).Count.Should().Be(0);
    }

    [Fact]
    public async Task A_step_that_keeps_failing_ends_the_run_with_host_retries_exhausted()
    {
        var attempts = 0;
        await using var services = Services(Stepper.Of(_ =>
        {
            Interlocked.Increment(ref attempts);
            throw new InvalidOperationException("the store could not be reached");
        }), o => o.MaxAttempts = 3);
        var host = services.GetRequiredService<IRunHost>();
        var run = await AdmitAsync(services);

        await host.StartAsync(Start(run), Ct);
        await UntilAsync(async () => (await host.GetStateAsync(Tenant, run, Ct))?.Status == RunStatus.Failed);

        attempts.Should().Be(3);
        var record = await services.GetRequiredService<IRunStore>().GetAsync(Tenant, run, Ct);
        (record!.Status, record.EndReason, record.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.HostFailed, AgentErrorCodes.HostRetriesExhausted));
        var events = await host.ReadEventsAsync(Tenant, run, 0, follow: false, Ct).CollectAsync();
        events[^1].Event.Should().BeOfType<RunEndedEvent>().Which.Error!.Code.Should().Be(AgentErrorCodes.HostRetriesExhausted);
    }

    [Fact]
    public async Task A_run_another_segment_superseded_is_given_up_and_written_no_more()
    {
        await using var services = Services(Stepper.Of(cursor => new StepOutcome.Superseded(cursor)));
        var host = services.GetRequiredService<IRunHost>();
        var run = await AdmitAsync(services);

        await host.StartAsync(Start(run), Ct);
        var events = await host.ReadEventsAsync(Tenant, run, 0, follow: true, Ct).CollectAsync();

        events.Select(e => e.Event.Type).Should().Equal(["run.started"], "the host stops following a run it has given up");
        (await services.GetRequiredService<IRunStore>().GetAsync(Tenant, run, Ct))!.Status.Should().Be(RunStatus.Running, "the segment that holds the run writes its end");
    }

    [Fact]
    public async Task Erasing_a_tenant_forgets_its_runs_and_no_other_tenants()
    {
        // Each step is held until its token is cancelled: erasing the tenant cancels its run's step, and disposing the host the other's. A step
        // released by the test instead would go on with Continue at once, step after step, and a release whose continuations run inline would
        // drive that loop on the test's own thread without end.
        await using var services = Services(new Stepper(async (cursor, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new StepOutcome.Continue(cursor.Next());
        }));
        var host = services.GetRequiredService<IRunHost>();
        var mine = await AdmitAsync(services);
        var other = await AdmitAsync(services, new TenantId("globex"));
        await host.StartAsync(Start(mine), Ct);
        await host.StartAsync(Start(other, new TenantId("globex")), Ct);

        await host.EraseTenantAsync(Tenant, Ct);

        (await host.GetStateAsync(Tenant, mine, Ct)).Should().BeNull();
        (await host.GetStateAsync(new TenantId("globex"), other, Ct)).Should().NotBeNull();
    }

    [Fact]
    public async Task A_disposed_host_ends_what_it_holds_and_starts_nothing()
    {
        var services = Services(Stepper.Of(cursor => new StepOutcome.Continue(cursor.Next())));
        var host = (InProcessRunHost)services.GetRequiredService<IRunHost>();
        var run = await AdmitAsync(services);

        await host.DisposeAsync();
        var start = async () => await host.StartAsync(Start(run), Ct);

        (await start.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.HostStartRefused);
        host.Count.Should().Be(0);
        await services.DisposeAsync();
    }

    private static ServiceProvider Services(IRunStepper stepper, Action<InProcessRunHostOptions>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddPrismAgents(o =>
        {
            o.RunHost.InProcess.RetryDelay = TimeSpan.Zero;
            configure?.Invoke(o.RunHost.InProcess);
        });
        services.Replace(ServiceDescriptor.Singleton(stepper));
        services.Replace(ServiceDescriptor.Singleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero))));
        return services.BuildServiceProvider();
    }

    private static async Task<RunId> AdmitAsync(IServiceProvider services, TenantId? tenant = null)
    {
        var run = RunId.New(TimeProvider.System);
        var at = new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
        await services.GetRequiredService<IRunStore>().CreateAsync(tenant ?? Tenant, new NewRun
        {
            Id = run,
            Session = SessionId.New(TimeProvider.System),
            SessionDefaults = new NewSession { EntryAgent = "support", CreatedAt = at },
            AgentName = "support",
            AgentVersion = "1",
            ConfigHash = "c0ffee",
            RequestHash = "r",
            Limits = RunLimits.Default,
            CreatedAt = at,
        }, Ct);
        return run;
    }

    private static RunHostStartRequest Start(RunId run, TenantId? tenant = null) => new(run, tenant ?? Tenant, "support", "1", null, RunStartMode.Interactive, null);

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(20));
        while (!await condition())
        {
            await Task.Delay(5, patience.Token);
        }
    }

    private sealed class Stepper(Func<RunCursor, CancellationToken, ValueTask<StepOutcome>> advance) : IRunStepper
    {
        public static Stepper Of(Func<RunCursor, StepOutcome> advance) => new((c, _) => ValueTask.FromResult(advance(c)));

        public ValueTask<StepOutcome> AdvanceAsync(RunCursor cursor, IRunSegment segment, CancellationToken ct) => advance(cursor, ct);
    }
}
