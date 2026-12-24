using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.DurabilityTests.Scenarios;
using Prism.Agents.Hosting;
using Prism.Agents.PrismWorkflow;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using ApprovalOutcome = Prism.Agents.Hosting.ApprovalOutcome;
using RunStatus = Prism.Agents.Runs.RunStatus;

namespace Prism.Agents.DurabilityTests;

/// <summary>WP-9.3 (STO-7, STA-5; design 11, section 12; design 13, section 10, "Rolling upgrade"): two builds of the host run side by side over one
/// database, as the upgrade procedure of <c>docs/operations/upgrade.md</c> has them, and traffic moves from the old to the new.
/// <para>Before the first release there is no previous released build. The old build is this build composed as the previous release was: it holds
/// only version <c>1</c> of the agent <c>support</c>, and it writes the cursors of its checkpoints in format 0, the format before this release's
/// (<see cref="OlderCursorFormat"/>), which it reads back with its own reader. The new build holds versions <c>1</c> and <c>2</c>, the second the
/// current one, as the procedure's step 5 asks, and reads format 0 through a registered <see cref="IRunCursorUpgrader"/>. What a build refuses is
/// shown with the format of a release after this one, which this build does not know.</para>
/// On the in-memory stores in <see cref="InMemoryRollingUpgradeTests"/>, on PostgreSQL in <see cref="PostgreSqlRollingUpgradeTests"/>.</summary>
public abstract class RollingUpgradeCases
{
    private static readonly string[] OldVersions = ["1"];
    private static readonly string[] NewVersions = ["1", "2"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract Task<DurableBackend> BackendAsync();

    [Fact]
    public async Task Runs_started_on_the_old_build_finish_on_the_new_and_a_cursor_of_the_old_format_is_upgraded()
    {
        await using var upgrade = await UpgradeRig.CreateAsync(await BackendAsync());
        var old = await upgrade.StartOldAsync("old-1");
        var newer = await upgrade.StartNewAsync("new-1");

        var run = await upgrade.StartAsync(old, ReferenceScenarios.LookUpThenRefund);
        var parked = await upgrade.StateAsync(old, run, s => s is { Status: RunStatus.WaitingForApproval, Pending.Count: > 0 });
        await old.StopAsync();
        await newer.Get<IRunControl>().DecideAsync(Callers.Of(ReferenceScenarios.Approver), run, parked.Pending[0].RequestId,
            ApprovalOutcome.Approve(ReferenceScenarios.Approver), Ct);

        var record = await upgrade.EndedAsync(newer, run);
        (record.Status, record.Output).Should().Be((RunStatus.Completed, "Order 42 is refunded."), $"{record.Error?.Code}: {record.Error?.Message}");
        record.AgentVersion.Should().Be("1", "a run keeps the version it started with");
        upgrade.Ledger.Effects.Select(e => (e.Tool, e.Process)).Should().Equal([("find_order", "old-1"), ("refund_order", "new-1")],
            "the step before the park ran on the old build and the approved call on the new, each once");
        upgrade.Upgrades.Should().Contain(c => c.Run == run && c.FormatVersion == 0, "the new build read the old build's cursor through its upgrader");
        (await upgrade.InstanceAsync(newer, run)).WorkflowVersion.Should().Be("1");
        (await newer.Get<Prism.Agents.Storage.IAuditStore>().VerifyAsync(ReferenceScenarios.Tenant, AuditRange.All, Ct)).Intact.Should().BeTrue();
    }

    [Fact]
    public async Task Runs_started_on_the_new_build_are_not_picked_up_wrongly_by_the_old()
    {
        // The default number of attempts: a claim by the old build of a run it cannot resolve must not use one up.
        await using var upgrade = await UpgradeRig.CreateAsync(await BackendAsync());
        var old = await upgrade.StartOldAsync("old-1");
        var newer = await upgrade.StartNewAsync("new-1");

        var runs = new List<RunId>();
        for (var i = 0; i < 6; i++)
        {
            runs.Add(await upgrade.StartAsync(newer, ReferenceScenarios.LookUpThenRefund));
        }

        foreach (var run in runs)
        {
            var parked = await upgrade.StateAsync(newer, run, s => s is { Status: RunStatus.WaitingForApproval, Pending.Count: > 0 });

            // Decided through the old build, whose process is the one asked to resume the run, and cannot.
            await old.Get<IRunControl>().DecideAsync(Callers.Of(ReferenceScenarios.Approver), run, parked.Pending[0].RequestId,
                ApprovalOutcome.Approve(ReferenceScenarios.Approver), Ct);
        }

        foreach (var run in runs)
        {
            var record = await upgrade.EndedAsync(newer, run);
            (record.Status, record.AgentVersion).Should().Be((RunStatus.Completed, "2"), $"{record.Error?.Code}: {record.Error?.Message}");
        }

        upgrade.Ledger.Effects.Should().HaveCount(12).And.OnlyContain(e => e.Process == "new-1", "only the build that holds version 2 advances its runs");
        upgrade.Upgrades.Should().BeEmpty("the new build writes its own format");
        foreach (var run in runs)
        {
            (await upgrade.InstanceAsync(newer, run)).AttemptCount.Should().Be(0, "a claim the old build gave back because it does not hold version 2 uses up no attempt");
        }
    }

    [Fact]
    public async Task A_checkpoint_of_a_format_the_build_does_not_know_is_refused_cleanly()
    {
        await using var upgrade = await UpgradeRig.CreateAsync(await BackendAsync());
        var old = await upgrade.StartOldAsync("old-1");
        var run = new RunId(Guid.NewGuid().ToString("N"));
        var at = DateTimeOffset.UtcNow;
        await old.Get<IRunStore>().CreateAsync(ReferenceScenarios.Tenant, new NewRun
        {
            Id = run,
            Session = SessionId.New(TimeProvider.System),
            SessionDefaults = new NewSession { EntryAgent = "support", CreatedAt = at },
            AgentName = "support",
            AgentVersion = "1",
            ConfigHash = old.Get<IAgentCatalog>().Registered.Single(a => a.Name == "support").ConfigHash,
            RequestHash = "request",
            Limits = RunLimits.Default,
            CreatedAt = at,
        }, Ct);

        // An instance whose checkpoint carries the cursor of a release after this one, which this build does not read.
        var next = new RunCursor(run, ReferenceScenarios.Tenant, 0, RunCursor.CurrentFormatVersion + 1);
        await old.Get<IInstanceLauncher>().StartAsync("agent.support", "1", new StartInstanceRequest
        {
            Context = JsonSerializer.SerializeToElement(new AgentRunContext(next), JsonOptions.Default),
            CorrelationId = run.ToString(),
            ClaimImmediately = true,
        }, ReferenceScenarios.Tenant.Value, run.ToString(), Ct);
        var alongside = await upgrade.StartAsync(old, ReferenceScenarios.OneTool);

        var refused = await upgrade.EndedAsync(old, run);
        (refused.Status, refused.Error!.Code).Should().Be((RunStatus.Failed, AgentErrorCodes.CheckpointUnsupported));
        refused.Error.Message.Should().Contain($"format {RunCursor.CurrentFormatVersion + 1}");
        (await upgrade.InstanceAsync(old, run)).Status.Should().Be(InstanceStatus.DeadStopped, "the instance is never retried from that checkpoint");
        (await upgrade.EndedAsync(old, alongside)).Status.Should().Be(RunStatus.Completed, "the build goes on with every other run");
        upgrade.Ledger.Effects.Should().OnlyContain(e => e.Run == alongside.ToString(), "the refused run is never advanced");
    }

    [Fact]
    public async Task No_request_fails_while_traffic_moves_from_the_old_build_to_the_new()
    {
        await using var upgrade = await UpgradeRig.CreateAsync(await BackendAsync());
        var old = await upgrade.StartOldAsync("old-1");
        var front = new Front(old);
        var failures = new ConcurrentQueue<string>();
        var started = new ConcurrentQueue<RunId>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        // The callers of a load balancer: each starts a run and reads it, through whichever instance the balancer sends it to.
        var callers = Enumerable.Range(0, 3).Select(i => Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var process = front.Current;
                try
                {
                    var run = await upgrade.StartAsync(process, ReferenceScenarios.OneTool);
                    started.Enqueue(run);
                    _ = await process.Get<IRunStore>().GetAsync(ReferenceScenarios.Tenant, run, CancellationToken.None);
                }
                catch (Exception e)
                {
                    failures.Enqueue($"{process.Name}: {e.GetType().Name}: {e.Message}");
                }

                await Task.Delay(25, CancellationToken.None);
            }
        }, CancellationToken.None)).ToList();

        // The procedure: start the new instance, move traffic to it, then stop the old one, which lets its step in flight commit.
        await Task.Delay(500, Ct);
        var newer = await upgrade.StartNewAsync("new-1");
        await Task.Delay(300, Ct);
        front.Current = newer;
        await old.StopAsync();
        await Task.Delay(800, Ct);
        await stop.CancelAsync();
        await Task.WhenAll(callers);

        failures.Should().BeEmpty();
        started.Should().HaveCountGreaterThan(6);
        foreach (var run in started)
        {
            var record = await upgrade.EndedAsync(newer, run);
            (record.Status, record.Output).Should().Be((RunStatus.Completed, "Order 42 has shipped."), $"{record.Error?.Code}: {record.Error?.Message}");
        }

        upgrade.Ledger.Effects.GroupBy(e => e.Run).Should().OnlyContain(g => g.Count() == 1, "no tool ran twice during the switch");
    }

    /// <summary>The instance a load balancer sends the next request to.</summary>
    private sealed class Front(DurableProcess first)
    {
        private DurableProcess _current = first;

        public DurableProcess Current
        {
            get => Volatile.Read(ref _current);
            set => Volatile.Write(ref _current, value);
        }
    }

    /// <summary>Two builds over one backend, sharing the scenario's model and ledger.</summary>
    private sealed class UpgradeRig : IAsyncDisposable
    {
        private readonly List<IAsyncDisposable> _gateways = [];
        private readonly DurableRig _rig;
        private Action<DurableProcessOptions> _old = null!;
        private Action<DurableProcessOptions> _new = null!;

        private UpgradeRig(DurableBackend backend) => _rig = new DurableRig(backend);

        public ScenarioModel Model { get; } = new();

        public SideEffectLedger Ledger { get; } = new();

        /// <summary>The cursors the new build's upgrader read.</summary>
        public ConcurrentQueue<RunCursor> Upgrades { get; } = new();

        public static async Task<UpgradeRig> CreateAsync(DurableBackend backend)
        {
            var rig = new UpgradeRig(backend);
            rig._old = await ReferenceScenarios.ProcessAsync(rig.Model, rig.Ledger, rig._gateways, OldVersions);
            rig._new = await ReferenceScenarios.ProcessAsync(rig.Model, rig.Ledger, rig._gateways, NewVersions);
            return rig;
        }

        public Task<DurableProcess> StartOldAsync(string name) => _rig.StartAsync(name, o =>
        {
            _old(o);
            var services = o.Services;
            o.Services = (s, gate) =>
            {
                services?.Invoke(s, gate);
                OlderCursorFormat.Compose(s);
            };
        });

        public Task<DurableProcess> StartNewAsync(string name) => _rig.StartAsync(name, o =>
        {
            _new(o);
            var services = o.Services;
            o.Services = (s, gate) =>
            {
                services?.Invoke(s, gate);
                s.AddSingleton<IRunCursorUpgrader>(new FormatZeroUpgrader(Upgrades));
            };
        });

        public async Task<RunId> StartAsync(DurableProcess process, string scenario) => (await process.Get<IAgentRunner>().StartAsync(new RunRequest
        {
            Agent = "support",
            Input = [new ChatMessage(ChatRole.User, scenario)],
            User = new RunPrincipal(new UserId(ReferenceScenarios.User)),
        }, Ct)).Id;

        public Task<RunHostState> StateAsync(DurableProcess process, RunId run, Func<RunHostState?, bool> until) =>
            ScriptedHostStates.UntilAsync(() => process.Host.GetStateAsync(ReferenceScenarios.Tenant, run, Ct).AsTask(), until)!;

        public async Task<RunRecord> EndedAsync(DurableProcess process, RunId run) =>
            (await ScriptedHostStates.UntilAsync(() => process.Get<IRunStore>().GetAsync(ReferenceScenarios.Tenant, run, Ct).AsTask(), r => r is { IsTerminal: true }))!;

        public async Task<WorkflowInstance> InstanceAsync(DurableProcess process, RunId run)
        {
            using (TenantScope.Begin(ReferenceScenarios.Tenant.Value))
            {
                return await ScriptedHostStates.UntilAsync(
                    async () => (await process.Get<IInstanceStore>().FindByIdempotencyKeyAsync(ReferenceScenarios.Tenant.Value, run.ToString(), Ct))!,
                    i => i is not null && (i.Status.IsTerminal() || i.Status == InstanceStatus.DeadStopped));
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _rig.DisposeAsync();
            foreach (var gateway in _gateways)
            {
                await gateway.DisposeAsync();
            }
        }
    }

    /// <summary>The new build's reader of format 0: the same position, in format 1.</summary>
    private sealed class FormatZeroUpgrader(ConcurrentQueue<RunCursor> seen) : IRunCursorUpgrader
    {
        public int FromVersion => 0;

        public RunCursor Upgrade(RunCursor cursor)
        {
            seen.Enqueue(cursor);
            return cursor with { FormatVersion = 1 };
        }
    }
}

/// <summary>The cursor format of the old build: format 0, one before this release's. The old build's engine writes each cursor it hands to the
/// host in format 0, so that every checkpoint it takes carries one, and reads format 0 back with its own reader.</summary>
public static class OlderCursorFormat
{
    public static void Compose(IServiceCollection services)
    {
        var engine = services.Last(d => d.ServiceType == typeof(IRunStepper) && !d.IsKeyedService);
        services.RemoveAll<IRunStepper>();
        services.AddSingleton<IRunStepper>(sp => new Writer((IRunStepper)(engine.ImplementationInstance ?? engine.ImplementationFactory!(sp))));
        services.AddSingleton<IRunCursorUpgrader>(new Reader());
    }

    private sealed class Writer(IRunStepper engine) : IRunStepper
    {
        public async ValueTask<StepOutcome> AdvanceAsync(RunCursor cursor, IRunSegment segment, CancellationToken ct) => await engine.AdvanceAsync(cursor, segment, ct) switch
        {
            StepOutcome.Continue c => new StepOutcome.Continue(c.Next with { FormatVersion = 0 }),
            StepOutcome.Wait w => new StepOutcome.Wait(w.Resume with { FormatVersion = 0 }, w.Requests),
            StepOutcome.Suspend s => new StepOutcome.Suspend(s.Resume with { FormatVersion = 0 }, s.Reason),
            var other => other,
        };
    }

    private sealed class Reader : IRunCursorUpgrader
    {
        public int FromVersion => 0;

        public RunCursor Upgrade(RunCursor cursor) => cursor with { FormatVersion = 1 };
    }
}

/// <summary>A rolling upgrade on the in-memory stores shared by the processes of one test process.</summary>
[Trait("Category", "Durability")]
public sealed class InMemoryRollingUpgradeTests : RollingUpgradeCases
{
    protected override Task<DurableBackend> BackendAsync() => Task.FromResult<DurableBackend>(new InMemoryBackend());
}

/// <summary>A rolling upgrade on PostgreSQL: each build with its own connections to one database.</summary>
[Trait("Category", "Integration")]
[Collection(PostgresCollection.Name)]
public sealed class PostgreSqlRollingUpgradeTests(PostgresServer server) : RollingUpgradeCases
{
    protected override Task<DurableBackend> BackendAsync() => server.NewBackendAsync();
}
