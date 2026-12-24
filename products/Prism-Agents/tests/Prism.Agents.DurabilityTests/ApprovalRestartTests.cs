using Microsoft.Extensions.AI;
using Prism.Agents.Approvals;
using Prism.Agents.Definition;
using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.DurabilityTests.Scenarios;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tools;
using ApprovalOutcome = Prism.Agents.Hosting.ApprovalOutcome;
using RunStatus = Prism.Agents.Runs.RunStatus;

namespace Prism.Agents.DurabilityTests;

/// <summary>WP-4.8, "every expiry action and the quorum behave the same after a restart" (design 08, section 4.4; HIL-5, HIL-8): a run parks on an
/// approval in one process, every process of the host is stopped, and a new process takes over. The quorum counts the approval given before the
/// restart and runs the call once after the second; an expiry that falls after the restart rejects (a result the model reads), ends the run with
/// <c>approval.expired</c>, or approves where the deployment allows it, as it does with no restart (<c>ApprovalExpiryTests</c>,
/// <c>QuorumAndEscalationTests</c>). On the in-memory stores in <see cref="InMemoryApprovalRestartTests"/>, on PostgreSQL in
/// <see cref="PostgreSqlApprovalRestartTests"/>.</summary>
public abstract class ApprovalRestartCases
{
    private static readonly TimeSpan Expiry = TimeSpan.FromSeconds(6);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract Task<DurableBackend> BackendAsync();

    [Fact]
    public async Task A_quorum_counts_the_approval_given_before_a_restart_and_runs_the_call_once_after_the_second()
    {
        await using var scene = await SceneAsync(r => r.ForTool("refund_order").AssignTo("user:a", "user:b", "user:c").RequireApprovers(2));
        var first = await scene.Rig.StartAsync("first", scene.Compose);
        var run = await StartAsync(first);
        var request = await PendingAsync(first, run);
        await first.Get<IRunControl>().DecideAsync(Callers.Of("a"), run, request, ApprovalOutcome.Approve("a"), Ct);

        await first.StopAsync();
        var second = await scene.Rig.StartAsync("second", scene.Compose);
        (await second.Host.GetStateAsync(ReferenceScenarios.Tenant, run, Ct))!.Status.Should().Be(RunStatus.WaitingForApproval, "one approval of two is not a quorum");
        await second.Get<IRunControl>().DecideAsync(Callers.Of("b"), run, request, ApprovalOutcome.Approve("b"), Ct);

        (await EndedAsync(second, run)).Status.Should().Be(RunStatus.Completed);
        scene.Ledger.Effects.Where(e => e.Tool == "refund_order").Should().ContainSingle();
        (await CallAsync(second, run)).DecidedBy!.Split(',').Should().BeEquivalentTo(["a", "b"]);
    }

    [Fact]
    public async Task An_expiry_that_falls_after_a_restart_rejects_with_a_result_the_model_reads()
    {
        await using var scene = await SceneAsync(r => r.ForTool("refund_order").AssignTo("user:lead").ExpiresAfter(Expiry).OnExpiry(ApprovalExpiryAction.Reject));
        var run = await ParkThenRestartAsync(scene);

        (await EndedAsync(scene.Rig.Live[0], run)).Status.Should().Be(RunStatus.Completed);
        scene.Ledger.Effects.Should().NotContain(e => e.Tool == "refund_order");
        (await CallAsync(scene.Rig.Live[0], run)).Decision.Should().Be(ToolDecisionKind.Expired);
    }

    [Fact]
    public async Task An_expiry_that_falls_after_a_restart_ends_the_run_with_approval_expired()
    {
        await using var scene = await SceneAsync(r => r.ForTool("refund_order").AssignTo("user:lead").ExpiresAfter(Expiry).OnExpiry(ApprovalExpiryAction.EndRun));
        var run = await ParkThenRestartAsync(scene);

        var end = await EndedAsync(scene.Rig.Live[0], run);
        (end.Status, end.Error?.Code).Should().Be((RunStatus.Failed, AgentErrorCodes.ApprovalExpired));
        scene.Ledger.Effects.Should().NotContain(e => e.Tool == "refund_order");
    }

    [Fact]
    public async Task An_expiry_that_falls_after_a_restart_approves_where_the_deployment_allows_it()
    {
        await using var scene = await SceneAsync(r => r.ForTool("refund_order").AssignTo("user:lead").ExpiresAfter(Expiry).OnExpiry(ApprovalExpiryAction.Approve),
            allowApproveOnExpiry: true);
        var run = await ParkThenRestartAsync(scene);

        (await EndedAsync(scene.Rig.Live[0], run)).Status.Should().Be(RunStatus.Completed);
        scene.Ledger.Effects.Where(e => e.Tool == "refund_order").Should().ContainSingle();
    }

    // The run parks on its approval in a first process, which is stopped before the expiry; a second process takes over.
    private static async Task<RunId> ParkThenRestartAsync(Scene scene)
    {
        var first = await scene.Rig.StartAsync("first", scene.Compose);
        var run = await StartAsync(first);
        await PendingAsync(first, run);
        await first.StopAsync();
        await scene.Rig.StartAsync("second", scene.Compose);
        return run;
    }

    private async Task<Scene> SceneAsync(Action<ApprovalRuleBuilder> rule, bool allowApproveOnExpiry = false)
    {
        var model = new ScenarioModel();
        var ledger = new SideEffectLedger();
        var gateways = new List<IAsyncDisposable>();
        var reference = await ReferenceScenarios.ProcessAsync(model, ledger, gateways);
        var rig = new DurableRig(await BackendAsync());
        return new Scene(rig, ledger, gateways, o =>
        {
            reference(o);
            var agents = o.Agents;
            o.Agents = a =>
            {
                agents?.Invoke(a);
                a.Approvals.AllowApproveOnExpiry = allowApproveOnExpiry;
            };
            var compose = o.AgentsBuilder;
            o.AgentsBuilder = (builder, gate) =>
            {
                compose?.Invoke(builder, gate);
                builder.AddAgent("treasurer", a => a.WithInstructions(ReferenceScenarios.SupportInstructions).UseModel("scripted/conversation")
                    .AddTool(ledger.Tool("refund_order", "Refunds an order.", "refunded", gate), ToolRisk.StateChanging)
                    .RequireApproval(rule));
            };
        });
    }

    private static async Task<RunId> StartAsync(DurableProcess process) => (await process.Get<IAgentRunner>().StartAsync(new RunRequest
    {
        Agent = "treasurer",
        Input = [new ChatMessage(ChatRole.User, ReferenceScenarios.Approval)],
        User = new RunPrincipal(new UserId(ReferenceScenarios.User)),
    }, Ct)).Id;

    private static async Task<string> PendingAsync(DurableProcess process, RunId run) =>
        (await ScriptedHostStates.UntilAsync(() => process.Host.GetStateAsync(ReferenceScenarios.Tenant, run, Ct).AsTask(), s => s is { Pending.Count: > 0 }))!.Pending.Single().RequestId;

    private static async Task<RunRecord> EndedAsync(DurableProcess process, RunId run)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(60));
        while (true)
        {
            if (await process.Get<IRunStore>().GetAsync(ReferenceScenarios.Tenant, run, patience.Token) is { IsTerminal: true } record)
            {
                return record;
            }

            await Task.Delay(50, patience.Token);
        }
    }

    private static async Task<ToolCallView> CallAsync(DurableProcess process, RunId run) =>
        (await process.Get<IStepJournal>().ReadAsync(ReferenceScenarios.Tenant, run, 0, Ct)).Step!.Calls.Single(c => c.CallId == "c1");

    private sealed record Scene(DurableRig Rig, SideEffectLedger Ledger, List<IAsyncDisposable> Gateways, Action<DurableProcessOptions> Compose) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Rig.DisposeAsync();
            foreach (var gateway in Gateways)
            {
                await gateway.DisposeAsync();
            }
        }
    }
}

/// <summary>Approvals across a restart, on the in-memory stores.</summary>
[Trait("Category", "Durability")]
public sealed class InMemoryApprovalRestartTests : ApprovalRestartCases
{
    protected override Task<DurableBackend> BackendAsync() => Task.FromResult<DurableBackend>(new InMemoryBackend());
}

/// <summary>Approvals across a restart, on PostgreSQL.</summary>
[Trait("Category", "Integration")]
[Collection(PostgresCollection.Name)]
public sealed class PostgreSqlApprovalRestartTests(PostgresServer server) : ApprovalRestartCases
{
    protected override Task<DurableBackend> BackendAsync() => server.NewBackendAsync();
}
