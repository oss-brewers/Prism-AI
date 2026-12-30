using System.Text.Json;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.Tests.Nodes;

/// <summary>The node catalogue (T5.3): by kind, and by what the deployment and the workspace have.</summary>
public sealed class NodeCatalogueTests
{
    private static readonly NodeCatalogue Catalogue = NodeCatalogue.From([BuiltInNodes.Instance]);
    private static readonly HashSet<string> Everything = [NodeCapabilities.Context, NodeCapabilities.Sandbox, NodeCapabilities.Memory];

    private static NodeDescriptor Type(string id, CanvasKind kind = CanvasKind.Flow, params string[] requires) =>
        new() { TypeId = id, DisplayName = id, Category = "data", Kinds = [kind], Requires = requires };

    [Theory]
    [InlineData(CanvasKind.Agent)]
    [InlineData(CanvasKind.Team)]
    [InlineData(CanvasKind.Flow)]
    [InlineData(CanvasKind.Context)]
    public void Each_kind_lists_only_its_types(CanvasKind kind)
    {
        var entries = Catalogue.For(kind, Everything);

        entries.Should().NotBeEmpty();
        entries.Should().AllSatisfy(e => e.Descriptor.Kinds.Should().Contain(kind));
        entries.Select(e => e.Descriptor.TypeId).Should().OnlyHaveUniqueItems();
        Catalogue.Of(kind).Should().HaveCount(entries.Count, "with every capability, every type of the kind is offered");
    }

    [Fact]
    public void The_kinds_have_the_types_of_design_03()
    {
        Ids(CanvasKind.Agent).Should().BeEquivalentTo("agent", "tool", "mcp-server", "knowledge", "memory", "skill", "guardrail", "sandbox", "delegate", "handoff");
        Ids(CanvasKind.Team).Should().BeEquivalentTo("lead", "entry", "member", "combine", "manager");
        Ids(CanvasKind.Flow).Should().Contain(["begin", "message", "await-response", "approval", "delay", "wait-event", "subflow", "switch", "categorize", "loop",
            "iteration", "parallel", "agent", "team", "model", "retrieval", "answer", "memory-read", "memory-write", "text", "variable-assigner",
            "variable-aggregator", "data-operations", "list-operations", "document-generator", "tool", "http-request", "code"]);
        Ids(CanvasKind.Context).Should().Contain(["dataset", "route", "parse", "chunk", "enrich", "extract", "compile", "embed", "index", "strategy", "answer-settings"]);

        static IEnumerable<string> Ids(CanvasKind kind) => Catalogue.Of(kind).Select(d => d.TypeId);
    }

    [Fact]
    public void Only_a_retrieval_strategy_of_a_context_layer_is_marked_as_one()
    {
        // The retrieval lane holds more than strategies; a client that may not know node types by name tells a strategy by this hint.
        var context = Catalogue.Of(CanvasKind.Context);
        context.Where(d => d.UiHints.GetValueOrDefault("lane") == "retrieval").Select(d => d.TypeId).Should().BeEquivalentTo("strategy", "answer-settings", "memory");
        context.Where(d => d.UiHints.GetValueOrDefault("strategy") == "true").Select(d => d.TypeId).Should().Equal("strategy");
        new[] { CanvasKind.Agent, CanvasKind.Team, CanvasKind.Flow }.SelectMany(Catalogue.Of).Should().NotContain(d => d.UiHints.ContainsKey("strategy"));
    }

    [Fact]
    public void A_type_that_requires_context_is_absent_without_the_context_plane()
    {
        var withoutContext = new HashSet<string> { NodeCapabilities.Sandbox };

        var flow = Catalogue.For(CanvasKind.Flow, withoutContext).Select(e => e.Descriptor.TypeId).ToList();
        var agent = Catalogue.For(CanvasKind.Agent, withoutContext).Select(e => e.Descriptor.TypeId).ToList();

        flow.Should().NotContain(["retrieval", "answer", "memory-read", "memory-write"]).And.Contain("agent");
        agent.Should().NotContain(["knowledge", "memory"]).And.Contain(["tool", "guardrail"], "an agent without context is complete");
        Catalogue.For(CanvasKind.Context, withoutContext).Should().BeEmpty("a context layer needs the context plane");
    }

    [Fact]
    public void A_type_that_requires_sandbox_is_disabled_with_its_reason_when_the_workspace_lacks_it()
    {
        var workspace = new HashSet<string> { NodeCapabilities.Context, NodeCapabilities.Memory };

        var code = Catalogue.For(CanvasKind.Flow, Everything, workspace).Single(e => e.Descriptor.TypeId == "code");
        var sandbox = Catalogue.For(CanvasKind.Agent, Everything, workspace).Single(e => e.Descriptor.TypeId == "sandbox");

        code.Enabled.Should().BeFalse();
        code.DisabledReason.Should().Contain("sandboxes");
        sandbox.Enabled.Should().BeFalse();
        Catalogue.For(CanvasKind.Flow, Everything, workspace).Single(e => e.Descriptor.TypeId == "message").Enabled.Should().BeTrue();
    }

    [Theory]
    [InlineData(NodeCapabilities.Context, "context layers")]
    [InlineData(NodeCapabilities.Memory, "memories")]
    [InlineData("gpu", "'gpu'")]
    public void A_disabled_type_says_what_the_workspace_lacks(string capability, string said)
    {
        NodeCatalogue.Reason(capability).Should().Contain(said);
    }

    [Fact]
    public void A_type_is_found_by_its_id_and_kind()
    {
        Catalogue.Find("agent", CanvasKind.Agent)!.Role.Should().Be(NodeRole.Hub);
        Catalogue.Find("agent", CanvasKind.Flow)!.Role.Should().Be(NodeRole.Step);
        Catalogue.Find("tool", CanvasKind.Agent)!.Role.Should().Be(NodeRole.Attachment);
        Catalogue.Find("lead", CanvasKind.Flow).Should().BeNull();
        Catalogue.Find("nothing", CanvasKind.Flow).Should().BeNull();
    }

    [Fact]
    public void Two_types_of_one_id_in_one_kind_are_refused_but_one_in_each_kind_is_not()
    {
        var twice = () => new NodeCatalogue([Type("x"), Type("x")]);
        var twoKinds = new NodeCatalogue([Type("x"), Type("x", CanvasKind.Agent)]);

        twice.Should().Throw<ArgumentException>().WithMessage("*'x'*flow*");
        twoKinds.Descriptors.Should().HaveCount(2);
    }

    [Fact]
    public void The_entity_tag_changes_when_a_type_is_added_and_not_otherwise()
    {
        var before = new NodeCatalogue([Type("a"), Type("b")]);
        var same = new NodeCatalogue([Type("b"), Type("a")]);
        var more = new NodeCatalogue([Type("a"), Type("b"), Type("c")]);

        same.ETag.Should().Be(before.ETag, "the order the sources gave does not matter");
        more.ETag.Should().NotBe(before.ETag);
        more.ETagFor(CanvasKind.Flow, Everything).Should().NotBe(before.ETagFor(CanvasKind.Flow, Everything));
        before.ETagFor(CanvasKind.Flow, Everything).Should().Be(same.ETagFor(CanvasKind.Flow, Everything)).And.StartWith("\"").And.EndWith("\"");
    }

    [Fact]
    public void The_entity_tag_of_an_answer_changes_with_the_kind_and_with_what_is_enabled()
    {
        var catalogue = new NodeCatalogue([Type("a"), Type("s", CanvasKind.Flow, NodeCapabilities.Sandbox), Type("t", CanvasKind.Team)]);
        var all = catalogue.ETagFor(CanvasKind.Flow, Everything);

        catalogue.ETagFor(CanvasKind.Team, Everything).Should().NotBe(all);
        catalogue.ETagFor(null, Everything).Should().NotBe(all);
        catalogue.ETagFor(CanvasKind.Flow, Everything, new HashSet<string>()).Should().NotBe(all, "the sandbox type is disabled now");
        catalogue.ETagFor(CanvasKind.Flow, new HashSet<string>()).Should().NotBe(all, "the sandbox type is absent now");
    }

    [Fact]
    public void Without_a_kind_every_type_is_listed_once()
    {
        var entries = Catalogue.For(null, Everything);

        entries.Should().HaveCount(Catalogue.Descriptors.Count);
    }

    [Fact]
    public void A_source_a_provider_was_given_is_read_once_at_first_use()
    {
        var source = Substitute.For<INodeDescriptorSource>();
        source.Describe().Returns([Type("only")]);
        var provider = new NodeCatalogueProvider([source]);

        provider.Catalogue.Should().BeSameAs(provider.Catalogue);
        provider.Catalogue.Find("only", CanvasKind.Flow).Should().NotBeNull();
        source.Received(1).Describe();
    }

    [Fact]
    public void The_built_in_files_hold_each_kind_once()
    {
        foreach (var kind in Enum.GetValues<CanvasKind>())
        {
            BuiltInNodes.OfFile(kind).Should().NotBeEmpty();
        }

        BuiltInNodes.Instance.Describe().Sum(d => d.Kinds.Count).Should().Be(Enum.GetValues<CanvasKind>().Sum(k => BuiltInNodes.OfFile(k).Count));
        JsonSerializer.Serialize(NodeRole.Attachment).Should().Be("\"attachment\"");
    }
}
