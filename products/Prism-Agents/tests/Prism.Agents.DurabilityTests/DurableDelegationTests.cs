using Microsoft.Extensions.AI;
using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.DurabilityTests.Scenarios;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using RunStatus = Prism.Agents.Runs.RunStatus;

namespace Prism.Agents.DurabilityTests;

/// <summary>WP-7.2 on the Prism AI Workflow host (design 04, sections 10.1 and 10.2; ORC-2, ORC-4): "an agent can use another agent as a tool, on
/// both hosts, with one budget". A child run started by the delegation tool reserves what its root has left when it starts, its spend counts
/// against the root, and a child that the root's budget leaves too little ends with the budget reason, which the parent reads; the tree holds one
/// child. No duplicate child after a crash is <c>CrashAtEveryWriteTests</c>' delegation scenario, on both stores. Each model call of the scenario
/// model uses 110 tokens.</summary>
public abstract class DurableDelegationCases
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract Task<DurableBackend> BackendAsync();

    [Fact]
    public async Task A_child_reserves_what_the_root_has_left_and_its_spend_counts_against_the_root()
    {
        var (process, scene) = await StartAsync(maxTokens: 10_000);
        await using var _ = scene;
        var run = await DelegateAsync(process);

        var tree = await TreeAsync(process, run);

        tree.Should().HaveCount(2, "one child, however the run went");
        var (root, child) = (tree[0], tree[1]);
        (root.Status, child.Status).Should().Be((RunStatus.Completed, RunStatus.Completed));
        (child.ParentRun, child.ParentCallId, child.AgentName).Should().Be(((RunId?)run, "d1", "researcher"));
        child.Limits.MaxTokens.Should().Be(10_000 - 110, "the child reserved what the root had left after its first step");
        (child.InputTokens + child.OutputTokens).Should().Be(220, "the child's two steps");
        (root.InputTokens + root.OutputTokens).Should().Be(220, "the root's own two steps");
        scene.Ledger.Effects.Should().ContainSingle(e => e.Tool == "issue_refund");
    }

    [Fact]
    public async Task A_child_that_the_roots_budget_leaves_too_little_ends_with_the_budget_reason_which_the_root_reads()
    {
        // The root asks for at most 10 output tokens a call, so that its own calls fit what is left; the child asks for its model's maximum.
        var (process, scene) = await StartAsync(maxTokens: 400, rootMaxOutputTokens: 10);
        await using var _ = scene;
        var run = await DelegateAsync(process);

        var tree = await TreeAsync(process, run);

        tree.Should().HaveCount(2, "one child, however the run went");
        var (root, child) = (tree[0], tree[1]);
        child.Limits.MaxTokens.Should().Be(400 - 110, "the child reserved only what the root had left");
        (child.EndReason, child.Error?.Code).Should().Be(((RunEndReason?)RunEndReason.TokenBudget, AgentErrorCodes.RunTokenBudget));
        (child.InputTokens + child.OutputTokens).Should().Be(0, "its first model call would need more than its share, so it was not made");
        root.Status.Should().Be(RunStatus.Completed, $"the parent reads the child's failure as the call's result and goes on ({root.EndReason} {root.Error?.Code} {root.Error?.Message} steps {root.StepCount} tokens {root.InputTokens + root.OutputTokens})");
        (root.InputTokens + root.OutputTokens).Should().Be(220, "the child spent nothing, and what it reserved returned to the root for its second step");
        scene.Ledger.Effects.Should().NotContain(e => e.Tool == "issue_refund");
    }

    private async Task<(DurableProcess Process, Scene Scene)> StartAsync(long maxTokens, int? rootMaxOutputTokens = null)
    {
        var model = new ScenarioModel();
        var ledger = new SideEffectLedger();
        var gateways = new List<IAsyncDisposable>();
        var reference = await ReferenceScenarios.ProcessAsync(model, ledger, gateways);
        var rig = new DurableRig(await BackendAsync());
        var scene = new Scene(rig, ledger, gateways);
        var process = await rig.StartAsync("a", o =>
        {
            reference(o);
            var compose = o.AgentsBuilder;
            o.AgentsBuilder = (builder, gate) =>
            {
                compose?.Invoke(builder, gate);
                builder.AddAgent("lead", a => a.WithInstructions(ReferenceScenarios.SupportInstructions).UseModel("scripted/conversation")
                    .WithLimits(l => l with { MaxTokens = maxTokens })
                    .WithParameters(p => p with { MaxOutputTokens = rootMaxOutputTokens ?? p.MaxOutputTokens })
                    .DelegateTo("researcher", "Finds sources and issues refunds."));
            };
        });
        return (process, scene);
    }

    private static async Task<RunId> DelegateAsync(DurableProcess process)
    {
        var run = (await process.Get<IAgentRunner>().StartAsync(new RunRequest
        {
            Agent = "lead",
            Input = [new ChatMessage(ChatRole.User, ReferenceScenarios.Delegation)],
            User = new RunPrincipal(new UserId(ReferenceScenarios.User)),
        }, Ct)).Id;
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(60));
        while (await process.Get<IRunStore>().GetAsync(ReferenceScenarios.Tenant, run, patience.Token) is not { IsTerminal: true })
        {
            await Task.Delay(50, patience.Token);
        }

        return run;
    }

    // The tree of the run once every run of it has ended: the root, then its child.
    private static async Task<List<RunRecord>> TreeAsync(DurableProcess process, RunId root)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(60));
        while (true)
        {
            var tree = (await process.Get<IRunStore>().ListAsync(ReferenceScenarios.Tenant, new RunQuery { RootRun = root, Limit = 50 }, patience.Token)).Items
                .OrderBy(r => r.Depth).ThenBy(r => r.CreatedAt).ToList();
            if (tree.All(r => r.IsTerminal))
            {
                return tree;
            }

            await Task.Delay(50, patience.Token);
        }
    }

    private sealed record Scene(DurableRig Rig, SideEffectLedger Ledger, List<IAsyncDisposable> Gateways) : IAsyncDisposable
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

/// <summary>Delegation under one budget on the Prism AI Workflow host, on the in-memory stores.</summary>
[Trait("Category", "Durability")]
public sealed class InMemoryDurableDelegationTests : DurableDelegationCases
{
    protected override Task<DurableBackend> BackendAsync() => Task.FromResult<DurableBackend>(new InMemoryBackend());
}

/// <summary>Delegation under one budget on the Prism AI Workflow host, on PostgreSQL.</summary>
[Trait("Category", "Integration")]
[Collection(PostgresCollection.Name)]
public sealed class PostgreSqlDurableDelegationTests(PostgresServer server) : DurableDelegationCases
{
    protected override Task<DurableBackend> BackendAsync() => server.NewBackendAsync();
}
