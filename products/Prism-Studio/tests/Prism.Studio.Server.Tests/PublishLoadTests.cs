using System.Diagnostics;
using System.Net;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T6.5, load (STU-PERF-3): the publication of a 200-node flow takes at most 5 s at the 95th percentile, validation, resolution, compilation
/// and the transaction included.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Load")]
public sealed class PublishLoadTests(PostgreSqlFixture postgres)
{
    internal static object Flow(int nodes, string text) => new
    {
        schemaVersion = "2.0",
        kind = "flow",
        nodes = new object[] { new { id = "begin", type = "begin", config = new { mode = "task" } } }
            .Concat(Enumerable.Range(1, nodes - 1).Select(i => (object)new { id = $"m{i}", type = "message", config = new { text = $"{text} {i}" } }))
            .ToArray(),
        edges = Enumerable.Range(1, nodes - 1).Select(i => (object)new { from = i == 1 ? "begin" : $"m{i - 1}", to = $"m{i}" }).ToArray(),
    };

    [Fact]
    public async Task A_200_node_flow_is_published_within_5_seconds_at_the_95th_percentile()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, _, design) = await PublishRoutesTests.DesignAsync(rig, design: "intake", kind: "flow");
        var times = new List<double>();
        for (var round = 0; round < 20; round++)
        {
            var hash = await PublishRoutesTests.SaveAsync(ada, design, Flow(200, $"Step of round {round}"));
            var clock = Stopwatch.StartNew();
            var (published, view) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
            times.Add(clock.Elapsed.TotalMilliseconds);
            published.StatusCode.Should().Be(HttpStatusCode.Created, view.ToString());
        }

        times.Sort();
        var p95 = times[(int)Math.Ceiling(times.Count * 0.95) - 1];
        TestContext.Current.TestOutputHelper?.WriteLine($"publication of a 200-node flow: p50 {times[times.Count / 2]:F0} ms, p95 {p95:F0} ms");
        p95.Should().BeLessThan(5000);
    }
}
