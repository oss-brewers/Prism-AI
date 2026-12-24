using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Lifecycle;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Tests.Tenants;

/// <summary>WP-3.10, <c>RetentionTests</c> (design 02, section 10; NFR-SEC-2), on the in-memory stores: content past retention is deleted and
/// content within it is kept; a tenant's shorter retention applies; the purge can be interrupted and resumed; audit retention is separate; one
/// process at a time runs a pass.</summary>
[Trait("Category", "Component")]
public sealed class RetentionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Runs_past_retention_are_deleted_with_their_files_and_tree_and_runs_within_it_are_kept()
    {
        await using var rig = await LifecycleRig.CreateAsync(b => b.WithOptions(o => o.Retention.Runs = TimeSpan.FromDays(90)));
        var acme = await rig.TenantAsync("acme");
        var old = await rig.RunAsync(acme, "old order");
        var child = await rig.RunAsync(acme, "old child", parent: old);
        await rig.FileAsync(acme, old.Id);
        await rig.FileAsync(acme, child.Id);
        rig.Host.Time.Advance(TimeSpan.FromDays(60));
        var recent = await rig.RunAsync(acme, "recent order");
        var live = await rig.RunAsync(acme, "live order", ended: false);
        rig.Host.Time.Advance(TimeSpan.FromDays(31));

        var result = await rig.Retention.RunOnceAsync(Ct);

        result.Ran.Should().BeTrue();
        result.Runs.Should().Be(2, "the old run and the run it started");
        var left = (await rig.Runs.ListAsync(acme, new RunQuery(), Ct)).Items.Select(r => r.Id);
        left.Should().BeEquivalentTo([recent.Id, live.Id]);
        (await rig.Files.ListAsync(acme, new FileQuery(), Ct)).Items.Should().BeEmpty("a run's files go with it");
        (await rig.Sessions.GetAsync(acme, child.Session, Ct)).Should().BeNull("a child run's own session goes with it");
        (await rig.Sessions.GetAsync(acme, old.Session, Ct)).Should().NotBeNull("the session of a root run is kept until its own retention");
    }

    [Fact]
    public async Task A_tenants_shorter_retention_applies_to_it_alone_within_the_deployments_bounds()
    {
        await using var rig = await LifecycleRig.CreateAsync(b => b.WithOptions(o => { o.Retention.Runs = TimeSpan.FromDays(90); o.Retention.Minimum = TimeSpan.FromDays(7); }));
        var acme = await rig.TenantAsync("acme");
        var globex = await rig.TenantAsync("globex");
        await rig.Admin.UpdateSettingsAsync(LifecycleRig.Caller(acme), acme, new TenantSettings { Retention = new RetentionSettings { Runs = TimeSpan.FromDays(10) } }, 0, Ct);
        var tooShort = async () => await rig.Admin.UpdateSettingsAsync(LifecycleRig.Caller(globex), globex,
            new TenantSettings { Retention = new RetentionSettings { Runs = TimeSpan.FromDays(1) } }, 0, Ct);
        (await tooShort.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.SettingsExceedsDeployment);
        await rig.RunAsync(acme, "acme order");
        await rig.RunAsync(globex, "globex order");
        rig.Host.Time.Advance(TimeSpan.FromDays(11));

        var result = await rig.Retention.RunOnceAsync(Ct);

        result.Runs.Should().Be(1);
        (await rig.Runs.ListAsync(acme, new RunQuery(), Ct)).Items.Should().BeEmpty("acme keeps its runs ten days");
        (await rig.Runs.ListAsync(globex, new RunQuery(), Ct)).Items.Should().HaveCount(1, "globex keeps the deployment's ninety");
    }

    [Fact]
    public async Task A_sessions_expiry_comes_from_the_tenants_retention_and_an_expired_session_is_deleted_with_its_runs()
    {
        await using var rig = await LifecycleRig.CreateAsync(b => b.WithOptions(o => o.Sessions.Retention = TimeSpan.FromDays(30)));
        var acme = await rig.TenantAsync("acme");
        await rig.Admin.UpdateSettingsAsync(LifecycleRig.Caller(acme), acme, new TenantSettings { Retention = new RetentionSettings { Sessions = TimeSpan.FromDays(2) } }, 0, Ct);
        var handle = await rig.Host.Runner.StartAsync(new RunRequest
        {
            Agent = "support",
            Input = [new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, "Hello")],
            Caller = LifecycleRig.Caller(acme),
        }, Ct);
        await handle.WaitAsync(Ct);
        var run = (await rig.Runs.GetAsync(acme, handle.Id, Ct))!;
        (await rig.Sessions.GetAsync(acme, run.Session, Ct))!.ExpiresAt.Should().Be(run.CreatedAt + TimeSpan.FromDays(2), "the tenant's period replaces the deployment's");
        await rig.FileAsync(acme, session: run.Session);
        rig.Host.Time.Advance(TimeSpan.FromDays(3));

        var result = await rig.Retention.RunOnceAsync(Ct);

        result.Sessions.Should().Be(1);
        (await rig.Sessions.GetAsync(acme, run.Session, Ct)).Should().BeNull();
        (await rig.Runs.GetAsync(acme, run.Id, Ct)).Should().BeNull("a session's runs go with it");
        (await rig.Files.ListAsync(acme, new FileQuery(), Ct)).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task A_purge_that_is_interrupted_leaves_nothing_half_done_and_the_next_pass_goes_on()
    {
        var host = new InterruptingRunHost();
        await using var rig = await LifecycleRig.CreateAsync(b => b
            .WithOptions(o => { o.Retention.Runs = TimeSpan.FromDays(1); o.Retention.BatchSize = 2; })
            .WithServices(s => s.AddSingleton<IRunHost>(sp => host.Wrap(sp))));
        var acme = await rig.TenantAsync("acme");
        for (var i = 0; i < 5; i++)
        {
            await rig.RunAsync(acme, $"order {i}");
        }

        rig.Host.Time.Advance(TimeSpan.FromDays(2));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        host.CancelAfter(3, stop);

        var interrupted = async () => await rig.Retention.RunOnceAsync(stop.Token);
        await interrupted.Should().ThrowAsync<OperationCanceledException>();
        var left = (await rig.Runs.ListAsync(acme, new RunQuery(), Ct)).Items;
        left.Should().HaveCount(3, "two runs were deleted, and the third was erased in its host and stopped before its record went");

        var resumed = await rig.Retention.RunOnceAsync(Ct);

        resumed.Runs.Should().Be(3);
        (await rig.Runs.ListAsync(acme, new RunQuery(), Ct)).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Audit_records_keep_their_own_retention_and_a_second_process_skips_a_pass_while_one_runs()
    {
        await using var rig = await LifecycleRig.CreateAsync(b => b.WithOptions(o => o.Retention.Runs = TimeSpan.FromDays(1)));
        var acme = await rig.TenantAsync("acme");
        await rig.Admin.UpdateQuotasAsync(LifecycleRig.Caller(acme), acme, [new QuotaLimit(QuotaKind.ConcurrentRuns, 2)], Ct);
        await rig.RunAsync(acme, "order");
        var before = await rig.AuditOfAsync(acme);
        rig.Host.Time.Advance(TimeSpan.FromDays(400));
        await using (var held = await rig.Host.Services.GetRequiredService<IDeploymentLock>().TryAcquireAsync(RetentionService.LockName, Ct))
        {
            held.Should().NotBeNull();
            (await rig.Retention.RunOnceAsync(Ct)).Ran.Should().BeFalse("another process holds the lock");
        }

        var result = await rig.Retention.RunOnceAsync(Ct);

        result.Runs.Should().Be(1);
        (await rig.AuditOfAsync(acme)).Should().BeEquivalentTo(before, "retention never touches an audit record (NFR-SEC-2)");
    }

    [Fact]
    public void The_deployments_retention_is_validated_and_a_stored_period_outside_its_bounds_is_brought_within_them()
    {
        var bad = new PrismAgentsOptions();
        bad.Retention.Runs = TimeSpan.Zero;
        bad.Retention.Minimum = TimeSpan.FromDays(10);
        bad.Retention.Maximum = TimeSpan.FromDays(5);
        bad.Retention.BatchSize = 0;

        var errors = Configuration.PrismAgentsOptionsValidator.Collect(bad).Select(e => e.Setting).ToList();

        errors.Should().Contain(["Prism:Agents:Retention:Runs", "Prism:Agents:Retention:Maximum", "Prism:Agents:Retention:BatchSize"]);
        Configuration.PrismAgentsOptionsValidator.Collect(new PrismAgentsOptions()).Should().BeEmpty("the defaults are valid");
        var deployment = DeploymentPolicy.From(new PrismAgentsOptions { Retention = { Minimum = TimeSpan.FromDays(7), Maximum = TimeSpan.FromDays(30) } });
        var (settings, clamped) = SettingsNarrowing.Narrow(new TenantSettings { Retention = new RetentionSettings { Runs = TimeSpan.FromDays(1), Sessions = TimeSpan.FromDays(90) } }, deployment);
        (settings.Retention.Runs, settings.Retention.Sessions).Should().Be((TimeSpan.FromDays(7), TimeSpan.FromDays(30)));
        clamped.Should().Equal("Retention:Runs", "Retention:Sessions");
        SettingsNarrowing.ChangedFields(new TenantSettings(), new TenantSettings { Retention = new RetentionSettings { Runs = TimeSpan.FromDays(9) } }).Should().Equal("Retention");
    }

    /// <summary>The in-process host, behind a wrapper that cancels a token after a number of erasures.</summary>
    private sealed class InterruptingRunHost
    {
        private int _left = int.MaxValue;
        private CancellationTokenSource? _stop;

        public void CancelAfter(int erasures, CancellationTokenSource stop) => (_left, _stop) = (erasures, stop);

        public IRunHost Wrap(IServiceProvider services) =>
            new Wrapper(new Prism.Agents.Hosting.InProcess.InProcessRunHost(services.GetRequiredService<IRunStepper>(), services.GetRequiredService<IRunStore>(),
                services.GetRequiredService<IStepJournal>(), services.GetRequiredService<Microsoft.Extensions.Options.IOptions<PrismAgentsOptions>>(),
                services.GetRequiredService<TimeProvider>(), null, services), this);

        private sealed class Wrapper(IRunHost inner, InterruptingRunHost owner) : IRunHost
        {
            public RunHostDescriptor Descriptor => inner.Descriptor;

            public ValueTask<RunHostStart> StartAsync(RunHostStartRequest request, CancellationToken ct) => inner.StartAsync(request, ct);

            public ValueTask AnswerAsync(TenantId tenant, RunId run, RequestAnswer answer, CancellationToken ct) => inner.AnswerAsync(tenant, run, answer, ct);

            public ValueTask CancelAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct) => inner.CancelAsync(tenant, run, reason, ct);

            public ValueTask SuspendAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct) => inner.SuspendAsync(tenant, run, reason, ct);

            public ValueTask ResumeAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct) => inner.ResumeAsync(tenant, run, reason, ct);

            public ValueTask<RunHostState?> GetStateAsync(TenantId tenant, RunId run, CancellationToken ct) => inner.GetStateAsync(tenant, run, ct);

            public IAsyncEnumerable<RunHostEvent> ReadEventsAsync(TenantId tenant, RunId run, long afterSequence, bool follow, CancellationToken ct) =>
                inner.ReadEventsAsync(tenant, run, afterSequence, follow, ct);

            public async ValueTask EraseAsync(TenantId tenant, RunId run, CancellationToken ct)
            {
                await inner.EraseAsync(tenant, run, ct);
                if (--owner._left == 0 && owner._stop is { } stop)
                {
                    await stop.CancelAsync();
                }
            }

            public ValueTask EraseTenantAsync(TenantId tenant, CancellationToken ct) => inner.EraseTenantAsync(tenant, ct);
        }
    }
}
