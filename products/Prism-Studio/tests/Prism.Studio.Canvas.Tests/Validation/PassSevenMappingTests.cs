using System.Text.Json;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.Tests.Validation;

/// <summary>Pass 7's mapping (T10.2; L03, section 3.1): a table of Prism-RAG's findings by template path, and the node and pointer each lands on, over
/// the golden context layer with two routes; a finding with no mapping lands on the document, never nowhere. Then the pass through the validator:
/// its severities by stage, and its two checks of the layer itself (<c>CNV-702</c>, <c>CNV-703</c>).</summary>
public sealed class PassSevenMappingTests
{
    private static readonly string Folder = ValidatorParityTests.Source("tests", "fixtures", "canvases");

    // ds 0, pdf 1, rest 2, p1 3, c1 4, x1 5, i1 6, p2 7, c2 8, i2 9, s 10.
    private static readonly CanvasDocument Layer = CanvasReader.Read(File.ReadAllText(Path.Combine(Folder, "context-two-routes.json"))).Document!;

    private static readonly NodeCatalogue Nodes = NodeCatalogue.From([BuiltInNodes.Instance]);

    // As the context compiler writes them: template 0 is the PDF route's ingestion template, 1 its extraction template, 2 the other route's, 3 the
    // retrieval template, for which the compiler wrote no origin.
    private static readonly TemplateOrigin[] Origins =
    [
        new(0, string.Empty, "pdf"),
        new(0, "/match", "pdf", "/config/match"),
        new(0, "/stages/parse", "p1"),
        new(0, "/stages/parse/parser", "p1", "/config/parser"),
        new(0, "/stages/chunk", "c1", "/config/title"),
        new(0, "/stages/chunk/chunker", "c1", "/config/chunker"),
        new(1, "/output/schema/properties", "x1", "/config/fields"),
        new(2, string.Empty, "rest"),
        new(2, "/stages/index", "gone", "/config"),
    ];

    public static TheoryData<string, string?, string> Table => new()
    {
        { "/templates/0/stages/chunk/chunker", "c1", "/nodes/4/config/chunker" },
        { "/templates/0/stages/chunk/level", "c1", "/nodes/4/config/title/level" },
        { "/templates/0/stages/chunk", "c1", "/nodes/4/config/title" },
        { "/templates/0/stages/parse/parser", "p1", "/nodes/3/config/parser" },
        { "/templates/0/stages/parse/mode", "p1", "/nodes/3" },
        { "/templates/0/match/mediaTypes/0", "pdf", "/nodes/1/config/match/mediaTypes/0" },
        { "/templates/0/stages/chunker", "pdf", "/nodes/1" },
        { "/templates/0/budgets/pages", "pdf", "/nodes/1" },
        { "/templates/0", "pdf", "/nodes/1" },
        { "/templates/1/output/schema/properties/party", "x1", "/nodes/5/config/fields/party" },
        { "/templates/1/onInvalid", null, "" },
        { "/templates/2/stages/index", "rest", "/nodes/2" },
        { "/templates/3/strategy", null, "" },
        { "/templates/9/stages", null, "" },
        { "/templates/x/stages", null, "" },
        { "/stages/parse", null, "" },
        { "", null, "" },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void A_finding_lands_on_the_node_and_pointer_its_template_path_came_from(string pointer, string? node, string expected)
    {
        var landed = ContextFindings.Land(pointer, Origins, Layer);

        landed.NodeId.Should().Be(node);
        landed.Pointer.Should().Be(expected);
    }

    [Fact]
    public void A_finding_without_a_pointer_lands_on_the_document()
    {
        ContextFindings.Land(null, Origins, Layer).Should().Be(new LandedFinding(null, string.Empty));
        ContextFindings.Land("/templates/0/stages/chunk", [], Layer).Should().Be(new LandedFinding(null, string.Empty));
    }

    [Fact]
    public void A_node_in_a_body_is_found_where_it_is()
    {
        var nested = Layer with
        {
            Nodes = [.. Layer.Nodes, new CanvasNode("box", "group") { Body = new CanvasGraph([new CanvasNode("deep", "parse")], []) }],
        };

        ContextFindings.Land("/templates/0/x", [new TemplateOrigin(0, string.Empty, "deep", "/config")], nested).Should().Be(new LandedFinding("deep", "/nodes/11/body/nodes/0/config/x"));
    }

    private static Finding Tpl(string code, string pointer, FindingSeverity severity = FindingSeverity.Error) =>
        new(code, severity, null, pointer, "context.template.finding")
        {
            Arguments = new Dictionary<string, string> { ["template"] = "contracts-pdf", ["message"] = "No such chunker.", ["pointer"] = pointer[12..] },
        };

    private static IReadOnlyList<Finding> Validate(PublicationStage stage, ContextValidation context) =>
        new CanvasValidator().Validate(Layer, new ValidationContext { Nodes = Nodes, Capabilities = new HashSet<string> { NodeCapabilities.Context }, Stage = stage, Context = context },
            ValidationPasses.Context).Findings;

    [Fact]
    public void Prism_rags_findings_are_errors_at_publication_warnings_in_a_draft_and_absent_before_a_test()
    {
        var context = new ContextValidation
        {
            TemplateFindings = [Tpl("TPL-210", "/templates/0/stages/chunk/chunker"), Tpl("TPL-410", "/templates/3/strategy", FindingSeverity.Warning)],
            Origins = Origins,
        };

        var published = Validate(PublicationStage.Publish, context);
        published.Select(f => (f.Code, f.Severity, f.NodeId, f.Pointer)).Should().Equal(
            ("CNV-701", FindingSeverity.Warning, (string?)null, string.Empty),
            ("CNV-701", FindingSeverity.Error, "c1", "/nodes/4/config/chunker"));
        published[1].Arguments.Should().Contain("code", "TPL-210").And.Contain("template", "contracts-pdf").And.Contain("message", "No such chunker.")
            .And.Contain("templatePointer", "/templates/0/stages/chunk/chunker");
        published[1].MessageKey.Should().Be("rule.cnv701");
        RuleCatalogue.Render(published[1]).Should().Be("Prism-RAG refuses this: No such chunker.");

        Validate(PublicationStage.Draft, context).Should().AllSatisfy(f => f.Severity.Should().Be(FindingSeverity.Warning)).And.HaveCount(2);
        Validate(PublicationStage.Test, context).Should().BeEmpty("a context layer under test is tried, not validated");
        new CanvasValidator().Validate(Layer, new ValidationContext { Nodes = Nodes, Stage = PublicationStage.Publish }, ValidationPasses.Context).Findings
            .Should().BeEmpty("without what Prism-RAG said, pass 7 has nothing to judge");
    }

    [Fact]
    public void A_strategy_the_deployment_lacks_or_cannot_run_is_named_with_why()
    {
        // The golden layer's strategy is graph.
        var lacking = Validate(PublicationStage.Publish, new ContextValidation { Strategies = new Dictionary<string, string?> { ["hybrid"] = null } });
        lacking.Should().ContainSingle().Which.Should().Match<Finding>(f => f.Code == "CNV-703" && f.NodeId == "s" && f.Pointer == "/nodes/10/config/strategy");
        lacking[0].Arguments["reason"].Should().Be("the bound deployment does not have it");

        var unavailable = Validate(PublicationStage.Publish, new ContextValidation { Strategies = new Dictionary<string, string?> { ["graph"] = "No dataset has a compiled graph" } });
        RuleCatalogue.Render(unavailable.Should().ContainSingle().Which).Should().Be("The bound Prism-RAG can't run the strategy graph: No dataset has a compiled graph.");

        Validate(PublicationStage.Publish, new ContextValidation { Strategies = new Dictionary<string, string?> { ["graph"] = null } }).Should().BeEmpty();
        Validate(PublicationStage.Publish, new ContextValidation()).Should().BeEmpty("strategies not known are not judged");

        // A strategy without a choice takes its descriptor's default, hybrid.
        var bare = Layer with { Nodes = [.. Layer.Nodes.Select(n => n.Id == "s" ? new CanvasNode("s", "strategy") : n)] };
        new CanvasValidator().Validate(bare, new ValidationContext
        {
            Nodes = Nodes,
            Stage = PublicationStage.Publish,
            Context = new ContextValidation { Strategies = new Dictionary<string, string?> { ["graph"] = null } },
        }, ValidationPasses.Context).Findings.Should().ContainSingle().Which.Arguments["strategy"].Should().Be("hybrid");
    }

    [Fact]
    public void A_strategy_reads_every_dataset_unless_it_names_some_and_a_dataset_without_a_model_is_not_judged()
    {
        var two = Layer with
        {
            Nodes = [.. Layer.Nodes, new CanvasNode("ds2", "dataset") { Config = JsonElement.Parse("""{"dataset":"other","embedding":"local/minilm"}""") }],
        };

        var every = new CanvasValidator().Validate(two, new ValidationContext { Nodes = Nodes, Stage = PublicationStage.Draft, Context = new ContextValidation() }, ValidationPasses.Context).Findings;
        every.Should().ContainSingle().Which.Should().Match<Finding>(f => f.Code == "CNV-702" && f.Severity == FindingSeverity.Warning && f.Pointer == "/nodes/10");
        every[0].Arguments["models"].Should().Be("{\"route\":\"embeddings\"}, local/minilm");

        var named = two with { Nodes = [.. two.Nodes.Select(n => n.Id == "s" ? n with { Config = JsonElement.Parse("""{"strategy":"graph","datasets":["contracts"]}""") } : n)] };
        new CanvasValidator().Validate(named, new ValidationContext { Nodes = Nodes, Context = new ContextValidation() }, ValidationPasses.Context).Findings.Should().BeEmpty();

        var unknown = two with { Nodes = [.. two.Nodes.Select(n => n.Id == "ds2" ? n with { Config = JsonElement.Parse("""{"dataset":"other"}""") } : n)] };
        new CanvasValidator().Validate(unknown, new ValidationContext { Nodes = Nodes, Context = new ContextValidation() }, ValidationPasses.Context).Findings.Should().BeEmpty();
    }
}
