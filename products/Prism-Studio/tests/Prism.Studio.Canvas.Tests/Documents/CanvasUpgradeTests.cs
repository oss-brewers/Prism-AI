using System.Text.Json.Nodes;

namespace Prism.Studio.Canvas.Tests.Documents;

/// <summary>Upgrading a document of schema 1.0 (T5.2; L03, section 5) over the fixtures of <c>tests/fixtures/canvases/v1</c>: one canvas for
/// each moved node type, and Prism-RAG's thirteen built-in pipelines, each with its expected 2.0 form.</summary>
public sealed class CanvasUpgradeTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "fixtures", "canvases", "v1");

    public static TheoryData<string> Names => [.. Directory.GetFiles(Folder, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!).Order(StringComparer.Ordinal)];

    internal static JsonObject Case(string name) => JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, name + ".json")))!.AsObject();

    internal static UpgradeContext? ContextOf(JsonObject fixture) => fixture["context"] is JsonObject c
        ? new UpgradeContext { Dataset = c["dataset"]?.GetValue<string>(), Binding = c["binding"]?.GetValue<string>() }
        : null;

    private static string Canon(JsonNode? node) => Canonical.Text(node, CanonicalForm.CanvasDocument);

    private static string[] Strings(JsonNode? array) => [.. array!.AsArray().Select(n => n!.GetValue<string>())];

    [Theory]
    [MemberData(nameof(Names))]
    public void Each_fixture_gives_its_expected_form(string name)
    {
        var fixture = Case(name);

        var result = CanvasUpgrade.ToCurrent(fixture["document"], ContextOf(fixture));

        result.Problem.Should().BeNull();
        result.FromVersion.Should().Be("1.0");
        Canon(result.Document).Should().Be(Canon(fixture["expected"]));
        result.Steps.Should().Equal(Strings(fixture["steps"]));
        result.Attention.Select(a => a.Key).Should().Equal(Strings(fixture["attention"]));
        result.PendingDesigns.Select(p => p.Slug).Should().Equal(Strings(fixture["pendingDesigns"]));
        result.Upgraded.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void The_upgraded_form_passes_the_document_pass(string name)
    {
        var fixture = Case(name);

        var reading = CanvasReader.Read(fixture["document"]!.ToJsonString(), ContextOf(fixture));

        reading.Problem.Should().BeNull();
        var document = reading.Document!;
        CanvasSchema.CheckSettings(document.Kind, document.Settings).Should().BeEmpty();
        Ids(document.Graph).Should().OnlyHaveUniqueItems();
        reading.Upgrade!.FromVersion.Should().Be("1.0", "the reading says what the document was stored as");
        foreach (var pending in reading.Upgrade.PendingDesigns)
        {
            var created = CanvasReader.Read(pending.Document);
            created.Problem.Should().BeNull();
            created.Document!.Kind.Should().Be(pending.Kind);
            CanvasSchema.CheckSettings(pending.Kind, created.Document.Settings).Should().BeEmpty();
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Upgrading_an_upgraded_document_changes_nothing(string name)
    {
        var fixture = Case(name);
        var once = CanvasUpgrade.ToCurrent(fixture["document"], ContextOf(fixture));

        var twice = CanvasUpgrade.ToCurrent(once.Document, ContextOf(fixture));

        twice.Steps.Should().BeEmpty();
        twice.Upgraded.Should().BeFalse();
        ((object?)twice.Document).Should().BeSameAs(once.Document);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Each_step_is_idempotent_and_pure(string name)
    {
        var fixture = Case(name);
        var document = fixture["document"]!.AsObject();
        var origin = document["kind"]!.GetValue<string>();
        var before = document.ToJsonString();

        for (var step = 1; step <= 7; step++)
        {
            var (once, _) = CanvasUpgrade.Step(step, document, origin, ContextOf(fixture));
            var (again, changed) = CanvasUpgrade.Step(step, once, origin, ContextOf(fixture));

            changed.Should().BeFalse($"step {step} applied twice changes nothing");
            again.ToJsonString().Should().Be(once.ToJsonString());
        }

        document.ToJsonString().Should().Be(before, "a step works on a copy");
    }

    [Fact]
    public void There_is_a_fixture_for_each_moved_node_type_and_each_built_in_pipeline()
    {
        var names = Names.Select(r => r.Data).ToHashSet();
        string[] flow = ["begin", "message", "await-response", "switch", "text", "variable-assigner", "variable-aggregator", "tool", "categorize", "retrieval",
            "loop", "iteration", "parallel", "data-operations", "list-operations", "document-generator", "memory-read", "memory-write", "agent", "multi-agent",
            "http-request", "code"];
        string[] pipeline = ["parser", "chunker-token", "chunker-title", "transformer", "compiler", "indexer"];

        names.Should().Contain(flow.Select(t => "flow-" + t)).And.Contain(pipeline.Select(t => "context-" + t));
        names.Count(n => n.StartsWith("pipeline-", StringComparison.Ordinal)).Should().Be(13);
    }

    [Fact]
    public void A_document_of_the_current_schema_is_returned_unchanged_with_no_step()
    {
        var current = JsonNode.Parse("""{"schemaVersion":"2.0","kind":"flow","nodes":[],"edges":[]}""")!;

        var result = CanvasUpgrade.ToCurrent(current);

        ((object?)result.Document).Should().BeSameAs(current);
        result.Steps.Should().BeEmpty();
        result.PendingDesigns.Should().BeEmpty();
        result.Attention.Should().BeEmpty();
        result.FromVersion.Should().Be("2.0");
    }

    [Theory]
    [InlineData("""{"schemaVersion":"0.9","kind":"agent","nodes":[]}""", "CNV-102")]
    [InlineData("""{"schemaVersion":"3.0","kind":"flow","nodes":[]}""", "CNV-102")]
    [InlineData("""{"schemaVersion":1,"kind":"agent","nodes":[]}""", "CNV-102")]
    [InlineData("""{"kind":"agent","nodes":[]}""", "CNV-102")]
    [InlineData("[]", "CNV-101")]
    [InlineData("\"text\"", "CNV-101")]
    public void An_unknown_schema_version_is_a_finding_not_an_exception(string json, string code)
    {
        var result = CanvasUpgrade.ToCurrent(JsonNode.Parse(json));

        result.Problem!.Code.Should().Be(code);
        result.Document.Should().BeNull();
        CanvasUpgrade.ToCurrent(null).Problem!.Code.Should().Be("CNV-101");
    }

    [Fact]
    public void A_concurrent_crew_is_a_team_whose_members_meet_at_combine()
    {
        var result = Upgrade("concurrent", "Searcher", "Reader", "Searcher");

        var team = result.PendingDesigns.Single(p => p.Kind == CanvasKind.Team);
        team.Document["settings"]!["pattern"]!.GetValue<string>().Should().Be("concurrent");
        team.Document["nodes"]!.AsArray().Select(n => n!["type"]!.GetValue<string>()).Should().Equal("member", "member", "member", "combine");
        team.Document["edges"]!.AsArray().Select(e => e!["to"]!.GetValue<string>()).Should().AllBe("combine");
        result.PendingDesigns.Where(p => p.Kind == CanvasKind.Agent).Select(p => p.Slug).Should().Equal("searcher", "reader", "searcher-2");
        result.PendingDesigns.Should().AllSatisfy(p => p.FromNode.Should().Be("crew"));
    }

    [Fact]
    public void A_handoff_crew_is_a_team_with_an_entry_that_hands_to_each_member()
    {
        var result = Upgrade("handoff", "Reception", "Sales", "Support");

        var team = result.PendingDesigns.Single(p => p.Kind == CanvasKind.Team);
        team.Document["nodes"]!.AsArray().Select(n => n!["type"]!.GetValue<string>()).Should().Equal("entry", "member", "member");
        team.Document["edges"]!.AsArray().Select(e => (e!["from"]!.GetValue<string>(), e["to"]!.GetValue<string>()))
            .Should().Equal(("member-1", "member-2"), ("member-1", "member-3"));
        var agent = result.PendingDesigns.First(p => p.Kind == CanvasKind.Agent);
        agent.Document["nodes"]![0]!["x-upgraded-from"]!["agent"]!.GetValue<string>().Should().Be("Reception");
        agent.Name.Should().Be("Reception");
    }

    [Fact]
    public void A_crew_inside_a_body_is_upgraded_too()
    {
        var result = CanvasUpgrade.ToCurrent(JsonNode.Parse("""
            {"schemaVersion":"1.0","kind":"agent","nodes":[{"id":"begin","type":"begin"},
              {"id":"each","type":"iteration","body":{"nodes":[{"id":"crew","type":"multi-agent","config":{"mode":"sequential","agents":["A"]}}],"edges":[]}}],"edges":[]}
            """));

        result.Document!["nodes"]![1]!["body"]!["nodes"]![0]!["type"]!.GetValue<string>().Should().Be("team");
        result.Attention.Select(a => a.Pointer).Should().AllBe("/nodes/1/body/nodes/0");
    }

    [Fact]
    public void An_indexer_with_a_layout_gives_embed_a_place_beside_it()
    {
        var result = CanvasUpgrade.ToCurrent(JsonNode.Parse("""
            {"schemaVersion":"1.0","kind":"pipeline","nodes":[{"id":"begin","type":"begin"},{"id":"indexer","type":"indexer"},{"id":"indexer-embed","type":"parser"}],
             "edges":[{"from":"begin","to":"indexer"}],"layout":{"indexer":{"x":500,"y":40}}}
            """), new UpgradeContext { Dataset = "d", Binding = "main" });

        result.Document!["nodes"]!.AsArray().Select(n => n!["id"]!.GetValue<string>()).Should().Contain("indexer-embed-2", "the id that was free");
        result.Document["layout"]!["indexer-embed-2"]!["x"]!.GetValue<double>().Should().Be(300);
    }

    [Theory]
    [InlineData("Review crew", "review-crew")]
    [InlineData("  Ünïcode -- names!! ", "n-code-names")]
    [InlineData("---", "design")]
    [InlineData("A", "a")]
    public void A_slug_is_lower_case_with_single_hyphens(string name, string slug)
    {
        CanvasUpgrade.Slug(name).Should().Be(slug);
        CanvasUpgrade.Slug(new string('x', 70)).Should().HaveLength(60);
    }

    [Fact]
    public void A_step_number_outside_the_seven_is_refused()
    {
        var act = () => CanvasUpgrade.Step(8, new JsonObject(), "agent");

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    private static UpgradeResult Upgrade(string mode, params string[] agents)
    {
        var members = string.Join(",", agents.Select(a => $"\"{a}\""));
        return CanvasUpgrade.ToCurrent(JsonNode.Parse($$$"""
            {"schemaVersion":"1.0","kind":"agent","nodes":[{"id":"begin","type":"begin"},{"id":"crew","type":"multi-agent","config":{"mode":"{{{mode}}}","agents":[{{{members}}}],"model":"m"}}],
             "edges":[{"from":"begin","to":"crew"}]}
            """));
    }

    private static IEnumerable<string> Ids(CanvasGraph graph) => graph.Nodes.SelectMany(n => n.Body is { } body ? [n.Id, .. Ids(body)] : new[] { n.Id });
}
