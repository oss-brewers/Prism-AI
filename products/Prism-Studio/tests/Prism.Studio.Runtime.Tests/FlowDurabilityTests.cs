using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Plans;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Abstractions.Middleware;
using static Prism.Studio.Runtime.Tests.CompositeFlows;
using TenantScope = Prism.Workflows.Abstractions.TenantScope;

namespace Prism.Studio.Runtime.Tests;

/// <summary>T7.2 and T7.6, runtime: the host is stopped after each superstep of a flow in turn, and a second host completes the instance from its
/// checkpoint with the same result, each node completed once. The two hosts share Prism AI Workflow's stores, as two replicas share its database.</summary>
[Trait("Category", "Runtime")]
public sealed class FlowDurabilityTests
{
    private static FlowPlan Flow => Plan("support--durable",
        [
            Node("greet", "text", new { operation = "merge", text = "Hello {{sys.query}}" }),
            Node("route", "switch", new { cases = new[] { new { name = "long", rule = new { left = "{{sys.query}}", @operator = "is_not_empty" } } } }),
            Node("count", "variable-assigner", new { assignments = Array.Empty<object>() }),
            Node("say", "message", new { text = "{{greet.text}}!" }),
            Node("other", "message", new { text = "nothing" }),
        ],
        [Edge("begin", "greet"), Edge("greet", "route"), Edge("route", "count", "long"), Edge("route", "other", "else"), Edge("count", "say")]);

    private static async Task<(string Result, Dictionary<string, int> Completions, int Supersteps)> OutcomeAsync(FlowRig rig, string instance)
    {
        var ended = await rig.EndedAsync(instance);
        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        var completions = new Dictionary<string, int>(StringComparer.Ordinal);
        var supersteps = 0;
        using (TenantScope.Begin(Plans.Acme.Value))
        {
            await foreach (var envelope in rig.Events.ReadAsync(instance, 0, FlowRig.Ct))
            {
                if (envelope.EventType == "superstep.completed")
                {
                    supersteps++;
                }

                if (envelope.EventType == "custom.node-completed")
                {
                    var node = JsonElement.Parse(envelope.PayloadJson).GetProperty("properties").GetProperty("NodeId").GetString()!;
                    completions[node] = completions.GetValueOrDefault(node) + 1;
                }
            }
        }

        return (FlowRig.Result(ended).GetProperty("text").GetString()!, completions, supersteps);
    }

    [Fact]
    public async Task A_host_stopped_after_any_superstep_loses_nothing_and_repeats_no_node()
    {
        var record = new HoldFromSuperstep(int.MaxValue);
        await using var baselineRig = await FlowRig.StartAsync([Flows.Artefact(Flow)], s => s.AddSingleton<IExecutorMiddleware>(record));
        var baseline = await OutcomeAsync(baselineRig, await baselineRig.StartAsync("support--durable", "Dana", "run_durable_0"));
        baseline.Result.Should().Be("Hello Dana!");
        baseline.Completions.Values.Should().OnlyContain(n => n == 1);
        baseline.Supersteps.Should().BeGreaterThan(3);

        // The host is stopped after each superstep that runs an executor, but the last.
        for (var stopAt = record.Seen.Min(); stopAt < record.Seen.Max(); stopAt++)
        {
            var hold = new HoldFromSuperstep(stopAt);
            await using var rig = new FlowRig([Flows.Artefact(Flow)], s => s.AddSingleton<IExecutorMiddleware>(hold));
            await rig.StartProcessAsync("a");
            var instance = await rig.StartAsync("support--durable", "Dana", $"run_durable_{stopAt}");
            var reached = await Task.WhenAny(hold.Reached.Task, rig.EndedAsync(instance));
            reached.Should().BeSameAs(hold.Reached.Task, $"superstep {stopAt + 1} runs an executor");
            await rig.StopProcessAsync();

            hold.Release();
            await rig.StartProcessAsync("b");
            var resumed = await OutcomeAsync(rig, instance);

            resumed.Result.Should().Be(baseline.Result, $"stopped after superstep {stopAt}");
            resumed.Completions.Should().BeEquivalentTo(baseline.Completions, $"each node completes once, stopped after superstep {stopAt}");
        }
    }

    // Holds every executor of the superstep after the given one until the test lets go: the host is stopped with the superstep unfinished, its
    // checkpoint the last one written. The second host's executors pass.
    private sealed class HoldFromSuperstep(int after) : IExecutorMiddleware
    {
        private volatile bool _released;

        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _released = true;

        public System.Collections.Concurrent.ConcurrentBag<int> Seen { get; } = [];

        public async ValueTask InvokeAsync(ExecutorInvocationContext context, ExecutorDelegate next, CancellationToken cancellationToken)
        {
            Seen.Add(context.Superstep);
            if (!_released && context.Superstep > after)
            {
                Reached.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            await next(context, cancellationToken);
        }
    }
}
