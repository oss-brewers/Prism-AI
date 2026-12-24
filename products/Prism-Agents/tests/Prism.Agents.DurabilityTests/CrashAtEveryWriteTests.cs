using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.DurabilityTests.Scenarios;
using Prism.Agents.Runs;
using Prism.Gateway;

namespace Prism.Agents.DurabilityTests;

/// <summary>Exit criteria 1 and 2 of phase 4 on the Prism AI Workflow host (plan 05, WP-4.13; design 13, section 10, "Crash at every write";
/// STA-2, STA-13, STA-14, NFR-REL-1), with two host processes over Prism AI Workflow's and Prism-Agents' in-memory stores: for every reference
/// scenario and every write of it (T1 to T5 of each step of each run of the tree, a child's creation, and each checkpoint of the instance), the
/// process that makes the write is killed just before it and, in a second case, just after it is durable; the other process resumes the run.
/// The resumed run reaches the same result and end reason; no side effect is repeated, other than a call that was running when its process was
/// killed, which runs again once with the same call id; the journal has no duplicate step; the audit chain verifies; no approval is lost or
/// applied twice. The writes are the committed list. WP-7.2's and WP-7.3's delegation and handoff scenarios run here on the durable host. The
/// same cases run on PostgreSQL in <c>PostgreSqlCrashAtEveryWriteTests</c>.</summary>
[Trait("Category", "Durability")]
public sealed class CrashAtEveryWriteTests
{
    public static TheoryData<string> Scenarios => [.. ReferenceScenarios.All];

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Every_write_of_the_scenario_survives_a_kill_before_and_after_it(string scenario)
    {
        var ct = TestContext.Current.CancellationToken;
        static Task<DurableBackend> Backend() => Task.FromResult<DurableBackend>(new InMemoryBackend());

        var clean = await WriteEnumerator.CleanAsync(Backend, scenario, ct);
        var again = await WriteEnumerator.CleanAsync(Backend, scenario, ct);

        clean.Root.Status.Should().Be(RunStatus.Completed, $"the scenario runs to its end without a fault ({clean.Root.Error?.Code}: {clean.Root.Error?.Message})");
        again.Points.Order(StringComparer.Ordinal).Should().Equal(clean.Points.Order(StringComparer.Ordinal), "the writes of a scenario are the same every time");
        if (WriteEnumerator.Updating)
        {
            WriteEnumerator.Update(scenario, clean.Points);
        }
        else
        {
            clean.Points.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Should().Equal(WriteEnumerator.Committed(scenario).Order(StringComparer.Ordinal),
                $"the writes of '{ReferenceScenarios.ShortName(scenario)}' are those committed in {WriteEnumerator.ListFile}; a new write needs a review of the list (PRISM_AGENTS_UPDATE_WRITES=1)");
        }

        var failures = await WriteEnumerator.CrashAtEveryWriteAsync(Backend, scenario, clean, parallel: 6, ct);

        failures.Should().BeEmpty();
    }
}

/// <summary>The rig itself: each process reaches the shared model under its own gate. Before, one gate for every process, the last composed,
/// refused a living process the model once that process died, which ended a run <c>ModelFailed</c> / <c>model.bad_response</c> in
/// <c>PostgreSqlCrashAtEveryWriteTests</c> whenever the second process was the one killed (the integration pass of 2026-12-24, third).</summary>
[Trait("Category", "Durability")]
public sealed class ProcessGatewayTests
{
    [Fact]
    public async Task A_living_process_reaches_the_model_after_another_dies_and_a_dead_one_reaches_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var model = new ScenarioModel();
        var gateways = new List<IAsyncDisposable>();
        var providers = new List<ServiceProvider>();
        try
        {
            var compose = await ReferenceScenarios.ProcessAsync(model, new SideEffectLedger(), gateways);
            (IModelGateway Gateway, ProcessGate Gate) Compose(string name)
            {
                var gate = new ProcessGate(name);
                var options = new DurableProcessOptions();
                compose(options);
                var services = new ServiceCollection();
                options.Services!(services, gate);
                var provider = services.BuildServiceProvider();
                providers.Add(provider);
                return (provider.GetRequiredService<IModelGateway>(), gate);
            }

            var a = Compose("a");
            var b = Compose("b");
            var request = new ModelRequest { Tenant = ReferenceScenarios.Tenant.Value, Target = ModelRef.Parse("scripted/conversation"), Use = new ModelUse("durability") };
            var bClient = await b.Gateway.GetChatClientAsync(request, ct);
            b.Gate.Die();

            var answer = await (await a.Gateway.GetChatClientAsync(request, ct)).GetResponseAsync([new ChatMessage(ChatRole.User, ReferenceScenarios.TextOnly)], cancellationToken: ct);
            var dead = async () => await bClient.GetResponseAsync([new ChatMessage(ChatRole.User, ReferenceScenarios.TextOnly)], cancellationToken: ct);
            var resolved = async () => await b.Gateway.GetChatClientAsync(request, ct);

            answer.Text.Should().Be("Hello, how can I help?", "the process that lives is not held to the gate of the one that died");
            await dead.Should().ThrowAsync<Exception>();
            await resolved.Should().ThrowAsync<ProcessKilledException>();
            model.Calls.Should().Be(1, "the dead process's call never reached the model");
        }
        finally
        {
            foreach (var provider in providers)
            {
                await provider.DisposeAsync();
            }

            foreach (var gateway in gateways)
            {
                await gateway.DisposeAsync();
            }
        }
    }
}
