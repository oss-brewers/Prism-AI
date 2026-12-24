using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Events;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Hosting;

/// <summary>WP-1.8: several hundred runs in one process (NFR-PERF-3): each completes, none sees another's events or messages, and the host holds
/// nothing of them once their retention has passed.</summary>
[Trait("Category", "Component")]
public sealed class ConcurrentRunsTests
{
    private const int Runs = 300;

    [Fact]
    public async Task Several_hundred_runs_complete_without_cross_talk_and_the_host_lets_them_go()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Found it.") with { Repeat = true }], runHost: true);
        var host = rig.InProcess();

        var handles = await Task.WhenAll(Enumerable.Range(0, Runs).Select(i => rig.Host.Runner.StartAsync(Request($"question {i}"), Ct).AsTask()));
        var results = await Task.WhenAll(handles.Select(h => h.WaitAsync(Ct).AsTask()));

        results.Should().OnlyContain(r => r.Status == RunStatus.Completed);
        results.Select(r => r.Run).Should().OnlyHaveUniqueItems();
        for (var i = 0; i < Runs; i += 37)
        {
            var events = await results[i].Events.CollectAsync();
            events.Should().OnlyContain(e => e.Run == handles[i].Id, "a run's events are its own");
            events.Select(e => e.Sequence).Should().Equal(Enumerable.Range(1, events.Count).Select(n => (long)n));
            var history = new List<StoredMessage>();
            await foreach (var message in rig.Host.Services.GetRequiredService<ISessionStore>().ReadMessagesAsync(handles[i].Tenant, handles[i].Session, MessageRange.All, Ct))
            {
                history.Add(message);
            }

            history.Should().OnlyContain(m => m.Run == handles[i].Id);
            history[0].ToChatMessage().Text.Should().Be($"question {i}", "a run's journal holds its own input");
        }

        host.Count.Should().Be(Runs, "a finished run is kept for late readers until its retention ends");
        rig.Host.Time.Advance(TimeSpan.FromMinutes(6));
        await Runtime.RunEndReasonTests.WaitUntilAsync(() => host.Count == 0);
        host.Count.Should().Be(0, "memory returns to its baseline: the host holds nothing of a run after its retention");
    }
}
