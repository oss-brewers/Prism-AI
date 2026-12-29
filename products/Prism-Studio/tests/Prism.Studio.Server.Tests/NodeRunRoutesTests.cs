using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Publishing.Publication;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;
using static Prism.Studio.Server.Tests.PublishRoutesTests;
using static Prism.Studio.Server.Tests.WorkspaceRoutesTests;

namespace Prism.Studio.Server.Tests;

/// <summary>T6.6 (L09, section 3.11): one node of a flow's draft runs alone. It is cut out into a flow of its own, with its input given by hand or taken
/// from an earlier run's trace, published as a test whose artefacts expire, and run as its builder with the mode test; the answer is the run's event
/// stream, as draft:run's is. Begin, a container, an unknown node and a node of a design that is not a flow are refused.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class NodeRunRoutesTests(PostgreSqlFixture postgres)
{
    private const string Support = "/api/v1/workspaces/acme/solutions/support";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Flow() => new
    {
        schemaVersion = "2.0",
        kind = "flow",
        variables = new { conversation = new object[] { new { key = "tier", type = "string", @default = "bronze" } }, environment = Array.Empty<object>() },
        nodes = new object[]
        {
            new { id = "begin", type = "begin", config = new { mode = "conversational" } },
            new { id = "lookup", type = "text", config = new { operation = "merge", text = "{{sys.query}}" } },
            new { id = "reply", type = "message", config = new { text = "Order {{lookup.text}} for {{conv.tier}}." } },
            new
            {
                id = "rounds", type = "loop", config = new { maxCount = 1 },
                body = new { nodes = new object[] { new { id = "count", type = "text", config = new { operation = "merge", text = "once" } } }, edges = Array.Empty<object>() },
            },
        },
        edges = new object[] { new { from = "begin", to = "lookup" }, new { from = "lookup", to = "reply" }, new { from = "reply", to = "rounds" } },
    };

    private static object Started(string node, int step) => new { properties = new { NodeId = node, Step = step } };

    private static object Completed(string node, string? inputs, string outputs) =>
        new { properties = new { NodeId = node, Port = "default", Duration = "00:00:00.0100000", Inputs = inputs, Outputs = outputs } };

    private static async Task<(Browser Ada, Guid AdaId, string Design, string Hash, FakeRunPlane Flows, ServerRig Rig)> FlowAsync(PostgreSqlFixture postgres)
    {
        var flows = new FakeRunPlane();
        var rig = await ServerRig.CreateAsync(postgres, configure: services => services.AddSingleton<IRunPlane>(flows));
        var (ada, adaId, design) = await DesignAsync(rig, design: "intake", kind: "flow");
        var hash = await SaveAsync(ada, design, Flow());
        return (ada, adaId, design, hash, flows, rig);
    }

    // The node's test publication, as the route makes it from the same draft and input: the version the run plane is to know.
    private static async Task<ArtefactRef> NodeTestAsync(ServerRig rig, Guid user, string hash, string node, string input)
    {
        using var scope = rig.App.Services.CreateScope();
        using (WorkspaceContext.Begin(new Principal(ServerRig.Acme, "user:" + user.ToString("D"), PrincipalKind.User), WorkspaceRole.Builder))
        {
            var result = await scope.ServiceProvider.GetRequiredService<Publisher>().TestNodeAsync("support", "intake", hash, node, JsonElement.Parse(input), null, Ct);
            result.IsSuccess.Should().BeTrue(result.IsSuccess ? "" : result.Error!.Code + " " + result.Error.Message);
            return result.Value!.Entry;
        }
    }

    private static async Task<ArtefactRef> DraftTestAsync(ServerRig rig, Guid user, string hash, string design)
    {
        using var scope = rig.App.Services.CreateScope();
        using (WorkspaceContext.Begin(new Principal(ServerRig.Acme, "user:" + user.ToString("D"), PrincipalKind.User), WorkspaceRole.Builder))
        {
            var result = await scope.ServiceProvider.GetRequiredService<Publisher>().TestAsync("support", design, hash, Ct);
            result.IsSuccess.Should().BeTrue(result.IsSuccess ? "" : result.Error!.Code + " " + result.Error.Message);
            return result.Value!.Entry;
        }
    }

    // A run's event stream, read to its end: each event's type and data.
    private static async Task<List<(string Event, JsonElement Data)>> StreamAsync(Browser builder, string path, object body)
    {
        var (response, _) = await builder.SendAsync(HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        var events = new List<(string, JsonElement)>();
        foreach (var frame in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var lines = frame.Split('\n');
            var type = lines.FirstOrDefault(l => l.StartsWith("event: ", StringComparison.Ordinal))?["event: ".Length..];
            var data = lines.FirstOrDefault(l => l.StartsWith("data: ", StringComparison.Ordinal))?["data: ".Length..];
            if (type is not null && data is not null)
            {
                events.Add((type, JsonElement.Parse(data)));
            }
        }

        return events;
    }

    private static string RunOf(List<(string Event, JsonElement Data)> events) => events.First(e => e.Event == "run.started").Data.GetProperty("runId").GetString()!;

    private static async Task<JsonElement> ContextOfAsync(ServerRig rig, FakeRunPlane flows, Guid user, string run)
    {
        var link = (await rig.App.Services.GetRequiredService<IRunLinkStore>().GetAsync(ServerRig.Acme, new RunId(run), Ct))!;
        var by = new Principal(ServerRig.Acme, "user:" + user.ToString("D"), PrincipalKind.User);
        var events = await flows.ReadEventsAsync(by, link.ComponentRef, 0, false, Ct).ToListAsync(Ct);
        return events.First(e => e.Type == "workflow.started").Payload.GetProperty("context");
    }

    private static async Task<(JsonElement Plan, bool Expires)> ArtefactAsync(ServerRig rig, ArtefactRef artefact)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT convert_from(content, 'UTF8'), test_expires_at IS NOT NULL FROM prism_studio.published_artefacts WHERE name = @n AND version = @v", connection);
        command.Parameters.AddWithValue("n", artefact.Name);
        command.Parameters.AddWithValue("v", artefact.Version);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        (await reader.ReadAsync(Ct)).Should().BeTrue("the node's test publication wrote its flow");
        return (JsonElement.Parse(reader.GetString(0)), reader.GetBoolean(1));
    }

    [Fact]
    public async Task A_node_runs_alone_with_its_input_by_hand_and_its_output_streams_to_its_builder_alone()
    {
        var (ada, adaId, design, hash, flows, rig) = await FlowAsync(postgres);
        await using var owned = rig;
        var (bea, beaId) = await SignUpAsync(rig, "Bea");
        await MemberAsync(rig, beaId, "builder");
        const string input = """{ "lookup": { "text": "A-1009" }, "sys": { "query": "Where is A-1009?" }, "conv": { "tier": "gold" } }""";
        var entry = await NodeTestAsync(rig, adaId, hash, "reply", input);
        entry.Version.Should().StartWith("0.0.0-test.");
        flows.AddWorkflow(new FakeWorkflow(entry.Name, entry.Version)
        {
            Events =
            [
                ("custom.node-started", Started("reply", 2)),
                ("custom.node-completed", Completed("reply", """{"text":"Order A-1009 for gold."}""", """{"text":"Order A-1009 for gold."}""")),
            ],
        });

        var events = await StreamAsync(ada, $"{design}/draft/nodes/reply:run", new { draftHash = hash, input = JsonElement.Parse(input) });

        events.Select(e => e.Event).Should().ContainInOrder("run.started", "node.started", "node.completed", "run.completed");
        var completed = events.Single(e => e.Event == "node.completed").Data;
        (completed.GetProperty("nodeId").GetString(), completed.GetProperty("output").GetProperty("text").GetString()).Should().Be(("reply", "Order A-1009 for gold."));
        var run = RunOf(events);
        (await ContextOfAsync(rig, flows, adaId, run)).GetProperty("query").GetString().Should().Be("Where is A-1009?", "sys.query is the run's message");

        // What ran: begin and the node, whose reference to lookup reads a variable holding the value given, with conv's value as its default.
        var (plan, expires) = await ArtefactAsync(rig, entry);
        expires.Should().BeTrue("a node's test publication expires as a draft's does");
        plan.GetProperty("graph").GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetString()).Should().Equal("begin", "reply");
        plan.GetProperty("graph").GetProperty("nodes")[1].GetProperty("config").GetProperty("text").GetString().Should().Be("Order {{conv.in_lookup.text}} for {{conv.tier}}.");
        var variables = plan.GetProperty("variables").GetProperty("conversation").EnumerateArray().ToDictionary(v => v.GetProperty("key").GetString()!, v => v.GetProperty("default"));
        (variables["in_lookup"].GetProperty("text").GetString(), variables["tier"].GetString()).Should().Be(("A-1009", "gold"));

        var (read, view) = await ada.SendAsync(HttpMethod.Get, $"/api/v1/workspaces/acme/runs/{run}");
        read.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        (view.GetProperty("mode").GetString(), view.GetProperty("trigger").GetString()).Should().Be(("test", "editor"));
        (await bea.SendAsync(HttpMethod.Get, $"/api/v1/workspaces/acme/runs/{run}")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, "a test run is its builder's");
    }

    [Fact]
    public async Task A_nodes_input_is_taken_from_an_earlier_runs_trace_and_a_value_by_hand_replaces_the_traces()
    {
        var (ada, adaId, design, hash, flows, rig) = await FlowAsync(postgres);
        await using var owned = rig;
        var whole = await DraftTestAsync(rig, adaId, hash, "intake");
        flows.AddWorkflow(new FakeWorkflow(whole.Name, whole.Version)
        {
            Events =
            [
                ("custom.node-started", Started("begin", 1)),
                ("custom.node-completed", Completed("begin", null, """{"query":"Where is A-7?","mode":"conversational"}""")),
                ("custom.node-started", Started("lookup", 2)),
                ("custom.node-completed", Completed("lookup", """{"text":"Where is A-7?"}""", """{"text":"A-7"}""")),
            ],
        });
        var earlier = RunOf(await StreamAsync(ada, $"{design}/draft:run", new { draftHash = hash, input = new { text = "Where is A-7?" } }));

        // The trace gives lookup's output, which the node reads, and begin's, whose query is the run's message.
        var traced = await NodeTestAsync(rig, adaId, hash, "reply", """{ "lookup": { "text": "A-7" } }""");
        flows.AddWorkflow(new FakeWorkflow(traced.Name, traced.Version) { Events = [("custom.node-completed", Completed("reply", null, """{"text":"Order A-7 for bronze."}"""))] });
        var events = await StreamAsync(ada, $"{design}/draft/nodes/reply:run", new { draftHash = hash, fromRun = earlier });
        events.Single(e => e.Event == "node.completed").Data.GetProperty("output").GetProperty("text").GetString().Should().Be("Order A-7 for bronze.");
        (await ContextOfAsync(rig, flows, adaId, RunOf(events))).GetProperty("query").GetString().Should().Be("Where is A-7?");

        // A value given by hand replaces the trace's for its root.
        var replaced = await NodeTestAsync(rig, adaId, hash, "reply", """{ "lookup": { "text": "B-2" } }""");
        replaced.Version.Should().NotBe(traced.Version);
        flows.AddWorkflow(new FakeWorkflow(replaced.Name, replaced.Version) { Events = [("custom.node-completed", Completed("reply", null, """{"text":"Order B-2 for bronze."}"""))] });
        events = await StreamAsync(ada, $"{design}/draft/nodes/reply:run", new { draftHash = hash, fromRun = earlier, input = new { lookup = new { text = "B-2" } } });
        events.Single(e => e.Event == "node.completed").Data.GetProperty("output").GetProperty("text").GetString().Should().Be("Order B-2 for bronze.");
        (await ContextOfAsync(rig, flows, adaId, RunOf(events))).GetProperty("query").GetString().Should().Be("Where is A-7?");

        // A run of another design gives no input to this one's node; a run the caller cannot see is not found.
        (await ada.SendAsync(HttpMethod.Post, $"{Support}/designs", new { slug = "helper", name = "helper", kind = "agent" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        var agentHash = await SaveAsync(ada, $"{Support}/designs/helper", Agent("Help."));
        var agent = await DraftTestAsync(rig, adaId, agentHash, "helper");
        rig.Agents.AddAgent(new FakeAgent(agent.Name, agent.Version));
        var other = RunOf(await StreamAsync(ada, $"{Support}/designs/helper/draft:run", new { draftHash = agentHash, input = new { text = "Hi" } }));
        var (refused, problem) = await ada.SendAsync(HttpMethod.Post, $"{design}/draft/nodes/reply:run", new { draftHash = hash, fromRun = other });
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, problem.ToString());
        problem.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("fromRun");
        var (bea, beaId) = await SignUpAsync(rig, "Bea");
        await MemberAsync(rig, beaId, "builder");
        (await bea.SendAsync(HttpMethod.Post, $"{design}/draft/nodes/reply:run", new { draftHash = hash, fromRun = earlier })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "another builder's test run is not theirs to read");
    }

    [Fact]
    public async Task Begin_a_container_an_unknown_node_a_node_of_an_agent_a_stale_draft_and_a_malformed_input_are_refused()
    {
        var (ada, _, design, hash, _, rig) = await FlowAsync(postgres);
        await using var owned = rig;

        async Task<(HttpStatusCode Status, string Code, string? Field)> RefusalAsync(string path, object body)
        {
            var (response, problem) = await ada.SendAsync(HttpMethod.Post, path, body);
            var field = problem.TryGetProperty("errors", out var errors) && errors.GetArrayLength() > 0 ? errors[0].GetProperty("field").GetString() : null;
            return (response.StatusCode, problem.GetProperty("code").GetString()!, field);
        }

        (await RefusalAsync($"{design}/draft/nodes/reply:run", new { input = new { } })).Should().Be((HttpStatusCode.BadRequest, "studio.validation", "draftHash"));
        (await RefusalAsync($"{design}/draft/nodes/reply:run", new { draftHash = new string('0', 64) })).Should().Be((HttpStatusCode.Conflict, "studio.design.draft_changed", (string?)null));
        (await RefusalAsync($"{design}/draft/nodes/nowhere:run", new { draftHash = hash })).Should().Be((HttpStatusCode.NotFound, "studio.not_found", "node"));
        (await RefusalAsync($"{design}/draft/nodes/begin:run", new { draftHash = hash })).Should().Be((HttpStatusCode.UnprocessableEntity, NodeHarness.NotRunnable, "node"));
        (await RefusalAsync($"{design}/draft/nodes/rounds:run", new { draftHash = hash })).Should().Be((HttpStatusCode.UnprocessableEntity, NodeHarness.NotRunnable, "node"));
        (await RefusalAsync($"{design}/draft/nodes/reply:run", new { draftHash = hash, input = new[] { 1 } })).Should().Be((HttpStatusCode.BadRequest, "studio.validation", "input"));
        (await RefusalAsync($"{design}/draft/nodes/reply:run", new { draftHash = hash, input = new { sys = "Hi" } })).Should().Be((HttpStatusCode.BadRequest, "studio.validation", "input.sys"));
        (await RefusalAsync($"{design}/draft/nodes/reply:run", new { draftHash = hash, fromRun = "run_nobody" })).Should().Be((HttpStatusCode.NotFound, "studio.not_found", (string?)null));

        (await ada.SendAsync(HttpMethod.Post, $"{Support}/designs", new { slug = "helper", name = "helper", kind = "agent" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        var agentHash = await SaveAsync(ada, $"{Support}/designs/helper", Agent("Help."));
        (await RefusalAsync($"{Support}/designs/helper/draft/nodes/agent:run", new { draftHash = agentHash })).Should().Be((HttpStatusCode.UnprocessableEntity, NodeHarness.NotRunnable, "node"));
    }
}
