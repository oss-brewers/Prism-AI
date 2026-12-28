using System.Net;
using System.Text.Json;
using Prism.Studio.Planes;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T12.1 (STU-FLW-9): <c>POST …/designs/{design}:export-workflow</c> writes a flow's draft as a Prism AI Workflow document (which
/// <c>WorkflowDocumentExportTests</c> checks with the component's own validator), with its file name and version, and records the export; a flow that uses what the format lacks is answered with
/// each node and the reason, and no record.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class WorkflowExportRouteTests(PostgreSqlFixture postgres)
{
    private const string Design = "solutions/orders/designs/settle";

    private static object Exportable() => new
    {
        schemaVersion = "2.0",
        kind = "flow",
        nodes = new object[]
        {
            new { id = "begin", type = "begin", config = new { mode = "task", inputs = new[] { new { name = "orderId", type = "text", required = true } } } },
            new { id = "fetch", type = "http-request", config = new { url = "https://orders.example.com/v1/orders/{{begin.orderId}}" } },
            new { id = "summarise", type = "model", config = new { model = "route:fast", prompt = "Summarise {{fetch.body}}" } },
        },
        edges = new object[] { new { from = "begin", to = "fetch" }, new { from = "fetch", to = "summarise" } },
    };

    private static object Conversational() => new
    {
        schemaVersion = "2.0",
        kind = "flow",
        nodes = new object[]
        {
            new { id = "begin", type = "begin", config = new { mode = "conversational" } },
            new { id = "triage", type = "agent", config = new { instructions = "Triage." } },
        },
        edges = new object[] { new { from = "begin", to = "triage" } },
    };

    private static async Task CreateAsync(ServerRig rig, object document, string design = "settle", string kind = "flow")
    {
        if (design == "settle")
        {
            var (made, solution) = await rig.SendAsync(HttpMethod.Post, "solutions", ServerRig.Admin, new { slug = "orders", name = "Orders" });
            made.StatusCode.Should().Be(HttpStatusCode.Created, solution.ToString());
        }

        var (created, view) = await rig.SendAsync(HttpMethod.Post, "solutions/orders/designs", ServerRig.Admin, new { slug = design, name = design, kind, description = "Settles an order." });
        created.StatusCode.Should().Be(HttpStatusCode.Created, view.ToString());
        await SolutionPackageTests.SaveAsync(rig, ServerRig.Admin, $"solutions/orders/designs/{design}", document);
    }

    [Fact]
    public async Task An_exportable_flow_is_written_as_a_document_the_component_accepts_and_the_export_is_recorded()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await CreateAsync(rig, Exportable());
        var (_, draft) = await rig.SendAsync(HttpMethod.Get, $"{Design}/draft", ServerRig.Admin);
        var hash = draft.GetProperty("documentHash").GetString()!;

        var (response, view) = await rig.SendAsync(HttpMethod.Post, $"{Design}:export-workflow", ServerRig.Admin, new { });

        response.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        view.GetProperty("exportable").GetBoolean().Should().BeTrue();
        view.GetProperty("fileName").GetString().Should().Be("settle.workflow.json");
        view.GetProperty("version").GetString().Should().Be($"0.0.0-draft.{hash[..16]}");
        view.GetProperty("blockers").GetArrayLength().Should().Be(0);
        var document = view.GetProperty("document");
        document.GetProperty("dsl").GetString().Should().Be("prism.workflow/1.0");
        document.GetProperty("name").GetString().Should().Be("settle");
        document.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("kind").GetString()).Should().Equal("http", "llm");

        var records = (await rig.Agents.QueryAuditAsync(new Principal(ServerRig.Acme, "user:ada", PrincipalKind.User).WithPermissions(["audit.read"]), new AuditQuery { Limit = 500 },
            TestContext.Current.CancellationToken)).Records;
        var record = records.Should().ContainSingle(r => r.Entry.Action == "studio.design.exported").Subject.Entry;
        record.Details.Should().ContainKeys("format", "version", "sha256");
        JsonSerializer.Serialize(record).Should().NotContain("orders.example.com", "a record holds no content");
    }

    [Fact]
    public async Task A_flow_the_format_cannot_express_names_each_node_and_the_reason_and_a_missing_design_or_version_is_not_found()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await CreateAsync(rig, Conversational());

        var (response, view) = await rig.SendAsync(HttpMethod.Post, $"{Design}:export-workflow", ServerRig.Admin, new { });

        response.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        view.GetProperty("exportable").GetBoolean().Should().BeFalse();
        view.TryGetProperty("document", out _).Should().BeFalse();
        var blockers = view.GetProperty("blockers").EnumerateArray().Select(b => (Node: b.GetProperty("node").GetString(), Reason: b.GetProperty("reason").GetString()!)).ToList();
        blockers.Should().Contain(b => b.Node == "triage" && b.Reason.Contains("STU-DEP-10", StringComparison.Ordinal));
        blockers.Should().Contain(b => b.Node == "begin" && b.Reason.Contains("conversational", StringComparison.Ordinal));
        (await rig.Agents.QueryAuditAsync(new Principal(ServerRig.Acme, "user:ada", PrincipalKind.User).WithPermissions(["audit.read"]), new AuditQuery { Limit = 500 },
            TestContext.Current.CancellationToken)).Records.Should().NotContain(r => r.Entry.Action == "studio.design.exported");

        await CreateAsync(rig, SolutionPackageTests.Assistant(), "helper", "agent");
        var (_, agent) = await rig.SendAsync(HttpMethod.Post, "solutions/orders/designs/helper:export-workflow", ServerRig.Admin, new { });
        agent.GetProperty("blockers").EnumerateArray().Single().TryGetProperty("node", out _).Should().BeFalse("the reason is the design's as a whole");

        (await rig.SendAsync(HttpMethod.Post, "solutions/orders/designs/none:export-workflow", ServerRig.Admin, new { })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await rig.SendAsync(HttpMethod.Post, $"{Design}:export-workflow", ServerRig.Admin, new { version = 7 })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await rig.SendAsync(HttpMethod.Post, $"{Design}:export-workflow", null, new { })).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
