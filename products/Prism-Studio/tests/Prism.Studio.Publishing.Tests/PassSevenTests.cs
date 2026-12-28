using System.Text.Json;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Planes;
using Prism.Studio.Plans;
using Prism.Studio.Publishing.Publication;

namespace Prism.Studio.Publishing.Tests;

/// <summary>Pass 7 in the Publishing module (T10.2): the templates a context layer compiles to go to its binding's Prism-RAG, and what comes back lands
/// on the nodes; nothing is asked before a test, without a binding or without a context plane; a Prism-RAG that does not answer is a warning's
/// silence in a draft and an error at publication. With the context compiler (T10.3) the layer's own templates are sent, named after its design.</summary>
public sealed class PassSevenTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Principal Ana = new(new WorkspaceId("acme"), "user:ana", PrincipalKind.User);

    private static readonly NodeCatalogue Nodes = NodeCatalogue.From([BuiltInNodes.Instance]);

    private static readonly TemplateDocument Ingestion = new("ingestion", "contracts", JsonElement.Parse("""{"stages":{"chunk":{"chunker":"semantic"}}}"""));

    private const string Template = """
        {"schemaVersion":"2.0","kind":"context","settings":SETTINGS,"variables":{},
         "nodes":[{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"p","type":"parse"},{"id":"c","type":"chunk","config":{"chunker":"semantic"}},
                  {"id":"i","type":"index"},{"id":"s","type":"strategy","config":{"strategy":"STRATEGY"}}],
         "edges":[{"from":"ds","to":"p"},{"from":"p","to":"c"},{"from":"c","to":"i"}]}
        """;

    private static CanvasDocument Layer(string settings = """{"binding":"main"}""", string strategy = "hybrid") =>
        CanvasReader.Read(Template.Replace("SETTINGS", settings, StringComparison.Ordinal).Replace("STRATEGY", strategy, StringComparison.Ordinal)).Document!;

    private sealed class OneTemplate : IContextTemplateCompiler
    {
        public ContextTemplates Compile(CanvasDocument document) =>
            new([Ingestion], [new TemplateOrigin(0, string.Empty, "ds"), new TemplateOrigin(0, "/stages/chunk/chunker", "c", "/config/chunker")]);
    }

    private static IContextPlane Plane(bool available = true)
    {
        var plane = Substitute.For<IContextPlane>();
        plane.IsAvailable.Returns(available);
        plane.GetCatalogueAsync(Arg.Any<Principal>(), "main", Arg.Any<CancellationToken>()).Returns(new ContextCatalogue
        {
            Strategies = [new ContextComponent("hybrid", "hybrid"), new ContextComponent("agentic", "agentic") { Unavailable = "Prism-Agents is not registered there" }],
        });
        plane.ValidateTemplatesAsync(Arg.Any<Principal>(), "main", Arg.Any<IReadOnlyList<TemplateDocument>>(), Arg.Any<CancellationToken>()).Returns(
            [new Finding("TPL-210", FindingSeverity.Error, null, "/templates/0/stages/chunk/chunker", "context.template.finding")
            {
                Arguments = new Dictionary<string, string> { ["template"] = "contracts", ["message"] = "No chunker 'semantic'." },
            }]);
        return plane;
    }

    [Fact]
    public async Task Prism_rags_findings_land_on_the_nodes_at_publication()
    {
        var plane = Plane();
        var findings = await new ContextPassSeven(plane, new OneTemplate()).ValidateAsync(Ana, Layer(strategy: "agentic"), Nodes, PublicationStage.Publish, Ct);

        findings.Select(f => (f.Code, f.Severity, f.NodeId, f.Pointer)).Should().Equal(
            ("CNV-701", FindingSeverity.Error, "c", "/nodes/2/config/chunker"),
            ("CNV-703", FindingSeverity.Error, "s", "/nodes/4/config/strategy"));
        await plane.Received(1).ValidateTemplatesAsync(Ana, "main", Arg.Is<IReadOnlyList<TemplateDocument>>(t => t.Single() == Ingestion), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task In_a_draft_they_are_warnings_and_before_a_test_nothing_is_asked()
    {
        var plane = Plane();
        var pass = new ContextPassSeven(plane, new OneTemplate());

        (await pass.ValidateAsync(Ana, Layer(), Nodes, PublicationStage.Draft, Ct)).Should().ContainSingle().Which.Severity.Should().Be(FindingSeverity.Warning);
        (await pass.ValidateAsync(Ana, Layer(), Nodes, PublicationStage.Test, Ct)).Should().BeEmpty();
        (await pass.ValidateAsync(Ana, Layer(settings: "{}"), Nodes, PublicationStage.Publish, Ct)).Should().BeEmpty("a layer without a binding is CNV-107's and CNV-607's");
        await plane.Received(1).GetCatalogueAsync(Arg.Any<Principal>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Without_a_context_plane_or_the_context_compiler_nothing_is_sent()
    {
        var absent = Plane(available: false);
        (await new ContextPassSeven(absent, new OneTemplate()).ValidateAsync(Ana, Layer(), Nodes, PublicationStage.Publish, Ct)).Should().BeEmpty();
        new ContextPassSeven(absent, NoContextTemplates.Instance).Installed.Should().BeFalse();
        await absent.DidNotReceiveWithAnyArgs().GetCatalogueAsync(default!, default!, default);

        var plane = Plane();
        var findings = await new ContextPassSeven(plane, NoContextTemplates.Instance).ValidateAsync(Ana, Layer(strategy: "agentic"), Nodes, PublicationStage.Publish, Ct);
        findings.Should().ContainSingle().Which.Code.Should().Be("CNV-703", "the strategies are read from the catalogue even before templates exist");
        await plane.DidNotReceiveWithAnyArgs().ValidateTemplatesAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task A_prism_rag_that_does_not_answer_is_silent_in_a_draft_and_an_error_at_publication()
    {
        var plane = Plane();
        plane.GetCatalogueAsync(Arg.Any<Principal>(), "main", Arg.Any<CancellationToken>())
            .Returns<ContextCatalogue>(_ => throw new PlaneException(StudioErrors.Create(StudioErrors.ContextUnavailable, "Prism-RAG did not answer.")));
        var pass = new ContextPassSeven(plane, new OneTemplate());

        (await pass.ValidateAsync(Ana, Layer(), Nodes, PublicationStage.Draft, Ct)).Should().BeEmpty();
        var publishing = async () => await pass.ValidateAsync(Ana, Layer(), Nodes, PublicationStage.Publish, Ct);
        (await publishing.Should().ThrowAsync<PlaneException>()).Which.Error.Code.Should().Be(StudioErrors.ContextUnavailable);
    }

    [Fact]
    public async Task A_flow_has_no_pass_seven()
    {
        var plane = Plane();
        var flow = CanvasReader.Read("""{"schemaVersion":"2.0","kind":"flow","settings":{"binding":"main"},"variables":{},"nodes":[{"id":"begin","type":"begin","config":{"mode":"task"}}],"edges":[]}""").Document!;

        (await new ContextPassSeven(plane, new OneTemplate()).PrepareAsync(Ana, flow, PublicationStage.Publish, Ct)).Should().BeNull();
        await plane.DidNotReceiveWithAnyArgs().GetCatalogueAsync(default!, default!, default);
    }

    [Fact]
    public async Task With_the_context_compiler_the_layers_templates_go_named_after_its_design_and_findings_land_on_their_nodes()
    {
        var plane = Plane();
        IReadOnlyList<TemplateDocument>? sent = null;
        plane.ValidateTemplatesAsync(Arg.Any<Principal>(), "main", Arg.Do<IReadOnlyList<TemplateDocument>>(t => sent = t), Arg.Any<CancellationToken>()).Returns(
            [new Finding("TPL-210", FindingSeverity.Error, null, "/templates/0/stages/chunk/chunker", "context.template.finding")
            {
                Arguments = new Dictionary<string, string> { ["template"] = "help-ds", ["message"] = "No chunker 'semantic'." },
            }]);
        IContextLayerCheck check = new ContextPassSeven(plane, new ContextCompiler());

        check.Installed.Should().BeTrue();
        var findings = await check.CheckAsync(Ana, Layer(), "help", Nodes, PublicationStage.Draft, Ct);

        sent!.Select(t => (t.Kind, t.Name)).Should().Equal(("ingestion", "help-ds"), ("retrieval", "help-s"));
        findings.Should().ContainSingle().Which.Should().Match<Finding>(f => f.Code == "CNV-701" && f.NodeId == "c" && f.Pointer == "/nodes/2/config/chunker" && f.Severity == FindingSeverity.Warning);
        (await new ContextPassSeven(plane, new ContextCompiler()).ValidateAsync(Ana, Layer(), Nodes, PublicationStage.Publish, Ct)).Should().ContainSingle().Which.Severity.Should().Be(FindingSeverity.Error);
        sent!.Select(t => t.Name).Should().Equal(["layer-ds", "layer-s"], "without a design, templates are named after the layer");
    }

    [Fact]
    public void A_refusal_at_publication_lands_on_the_node_its_template_came_from()
    {
        var rejection = StudioErrors.Create(StudioErrors.ContextRejected, "The template 'help-ds' was refused.") with
        {
            Fields = [new FieldError("/templates/0/stages/chunk/chunker", "TPL-210", "No chunker 'semantic'."), new FieldError("/templates/7", "TPL-000", "Refused.")],
            Details = new Dictionary<string, string> { ["name"] = "help-ds" },
        };
        var origins = new OneTemplate().Compile(Layer()).Origins;

        var landed = ContextPassSeven.Land(Layer(), Nodes, rejection, origins);

        landed.Select(f => (f.Code, f.NodeId, f.Pointer, f.Severity)).Should().Equal(
            ("CNV-701", (string?)null, "", FindingSeverity.Error),
            ("CNV-701", "c", "/nodes/2/config/chunker", FindingSeverity.Error));
        landed.Should().OnlyContain(f => f.Arguments["template"] == "help-ds");
    }
}
