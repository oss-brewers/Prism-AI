using System.Text.Json;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;
using static Prism.Studio.Nodes.Tests.NodesHarness;

namespace Prism.Studio.Nodes.Tests.Types;

/// <summary>T11.1: in a dry run (<c>dryRun</c> in the start context, as a start with <c>dryRun</c> sets it) no request leaves the host from a node
/// with an effect: the HTTP request and the code give their declared result, record no effect, and their completion says they were not really
/// executed, which the overlay shows; every other node runs as it would. A node's retries are on its completion.</summary>
[Trait("Category", "Unit")]
public sealed class DryRunTests
{
    private static readonly RunActivationContext Run = new(new RunId("run_dry"), Acme, EnvironmentVariables.Empty) { InstanceId = "inst-dry" };

    private static NodeFactories WithEffects => new([.. FinalFactories, new HttpRequestNodeFactory(), new CodeNodeFactory()], NodesHarness.Containers, Catalogue);

    private static readonly string Canvas = Flow(
        [
            Begin(),
            Node("post", "http-request", new { method = "post", url = "https://api.example/refunds", body = "{}", dryRunResult = new { status = 201, body = new { id = "dry" } } }),
            Node("calc", "code", new { language = "python", source = "def main(): return 1" }),
            Node("say", "message", new { text = "Refund {{post.body.id}}" }),
        ],
        [Edge("begin", "post"), Edge("post", "calc"), Edge("calc", "say")]);

    private static JsonElement Start(bool dryRun) => JsonSerializer.SerializeToElement(new { query = "refund A-1009", dryRun });

    [Fact]
    public async Task No_request_leaves_the_host_and_each_node_with_an_effect_is_marked()
    {
        var http = new Http();
        var sandbox = new Sandbox();
        var ledger = new Ledger();

        var result = await RunAsync(Canvas, services: new Services(http, sandbox, ledger), factories: WithEffects, run: Run, start: Start(dryRun: true));

        http.Calls.Should().Be(0, "a dry run sends no HTTP request");
        sandbox.Calls.Should().Be(0, "a dry run runs no code");
        ledger.Begun.Should().BeEmpty("no effect begins, so none is recorded");
        result.Completed.Should().Equal("begin:default", "post:default", "calc:default", "say:default");
        result.Outputs("post").GetProperty("status").GetInt32().Should().Be(201, "the node's declared result stands in");
        result.Outputs("calc").EnumerateObject().Should().BeEmpty("a node that declares no result gives an empty one");
        var completed = result.Events.OfType<NodeCompletedEvent>().ToDictionary(e => e.NodeId, e => e.DryRun);
        completed.Should().Equal(new Dictionary<string, bool> { ["begin"] = false, ["post"] = true, ["calc"] = true, ["say"] = false });
    }

    [Fact]
    public async Task A_dry_run_completes_on_a_host_that_has_neither_HTTP_nor_a_sandbox()
    {
        var result = await RunAsync(Canvas, factories: WithEffects, run: Run, start: Start(dryRun: true));

        result.Failures.Should().BeEmpty();
        result.Completed.Should().EndWith("say:default");
    }

    [Fact]
    public async Task A_run_that_is_not_dry_executes_its_effects_and_marks_none()
    {
        var http = new Http();
        var sandbox = new Sandbox();

        var result = await RunAsync(Canvas, services: new Services(http, sandbox, new Ledger()), factories: WithEffects, run: Run, start: Start(dryRun: false));

        http.Calls.Should().Be(1);
        sandbox.Calls.Should().Be(1);
        result.Events.OfType<NodeCompletedEvent>().Should().OnlyContain(e => !e.DryRun);
    }

    [Fact]
    public async Task A_nodes_retries_are_on_its_completion()
    {
        var http = new Http { FailFirst = 2 };
        var flow = Flow([Begin(), Node("get", "http-request", new { url = "https://api.example/x", onError = new { retries = 3 } })], [Edge("begin", "get")]);

        var result = await RunAsync(flow, services: new Services(http, new Sandbox(), new Ledger()), factories: WithEffects, run: Run);

        http.Calls.Should().Be(3);
        result.Events.OfType<NodeCompletedEvent>().Single(e => e.NodeId == "get").Retries.Should().Be(2);
        result.Events.OfType<NodeCompletedEvent>().Single(e => e.NodeId == "begin").Retries.Should().Be(0);
    }

    private sealed class Http : INodeHttp
    {
        public int Calls { get; private set; }

        public int FailFirst { get; init; }

        public ValueTask<HttpAnswer> SendAsync(NodeCall call, HttpCall request, CancellationToken cancellationToken)
        {
            Calls++;
            if (Calls <= FailFirst)
            {
                throw new NodeFailedException("node.transient", "The target did not answer.");
            }

            return ValueTask.FromResult(new HttpAnswer(200, """{"id":"real"}""", "application/json", new Dictionary<string, string>()));
        }
    }

    private sealed class Sandbox : INodeSandbox
    {
        public int Calls { get; private set; }

        public ValueTask<CodeAnswer> RunAsync(NodeCall call, CodeCall code, CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(new CodeAnswer(JsonElement.Parse("1"), null));
        }
    }

    private sealed class Ledger : IRunEffectLedger
    {
        public HashSet<string> Begun { get; } = new(StringComparer.Ordinal);

        public ValueTask<bool> BeginAsync(RunActivationContext run, string key, CancellationToken cancellationToken) => ValueTask.FromResult(Begun.Add(key));

        public ValueTask CompleteAsync(RunActivationContext run, string key, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class Services(Http http, Sandbox sandbox, Ledger ledger) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(INodeHttp) ? http
            : serviceType == typeof(INodeSandbox) ? sandbox
            : serviceType == typeof(IRunEffectLedger) ? ledger
            : null;
    }
}
