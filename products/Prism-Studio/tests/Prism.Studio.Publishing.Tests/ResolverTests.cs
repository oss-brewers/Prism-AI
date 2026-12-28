using System.Text.Json;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Catalogue;
using Prism.Studio.Design;
using Prism.Studio.Planes;
using Prism.Studio.Plans;
using Prism.Studio.Publishing.Publication;
using Prism.Studio.Publishing.Resolution;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Publishing.Tests;

/// <summary>A resolver over readers that the test fills: what each holds, and what the caller may not use.</summary>
internal sealed class Rig
{
    public static readonly WorkspaceId Acme = new("acme");

    public static readonly NodeCatalogue Nodes = NodeCatalogue.From([BuiltInNodes.Instance]);

    public static readonly AgentPlan Billing = new()
    {
        Name = "support--billing",
        Instructions = "Answer about invoices.",
        Model = new ModelPlan("default:chat"),
        Tools = [Rig.Tool("refund", "r-hash", "StateChanging")],
    };

    public IDesignReader Designs { get; } = Substitute.For<IDesignReader>();

    public static ToolPlan Tool(string slug, string hash, string risk = "ReadOnly") => new(slug, hash)
    {
        Source = new ToolSourcePlan("http"),
        Descriptor = new ToolDescriptorPlan { Name = slug, Description = $"The {slug} tool.", ParameterSchema = PlanJson.EmptyObject, Risk = risk },
    };

    public ICatalogueReader Catalogue { get; } = Substitute.For<ICatalogueReader>();

    public IModelPlane Models { get; } = Substitute.For<IModelPlane>();

    public IWorkspaceContext Context { get; } = Substitute.For<IWorkspaceContext>();

    public Rig()
    {
        var principal = new Principal(Acme, "user:" + Guid.NewGuid().ToString("D"), PrincipalKind.User);
        Context.Principal.Returns(principal);
        Context.RequirePrincipal().Returns(principal);
        Designs.LatestAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Lookup.Missing<DesignVersionInfo>());
        Catalogue.FindToolAsync(default!, default).ReturnsForAnyArgs(Lookup.Missing<ToolPlan>());
        Catalogue.FindMcpServerAsync(default!, default).ReturnsForAnyArgs(Lookup.Missing<McpServerEntry>());
        Catalogue.FindSkillAsync(default!, default, default).ReturnsForAnyArgs(Lookup.Missing<SkillEntry>());
        Catalogue.FindPromptAsync(default!, default, default).ReturnsForAnyArgs(Lookup.Missing<PromptEntry>());
        Catalogue.FindGuardrailAsync(default!, default).ReturnsForAnyArgs(Lookup.Missing<GuardrailPlan>());
        Catalogue.FindSandboxAsync(default!, default).ReturnsForAnyArgs(Lookup.Missing<SandboxPlan>());
        Catalogue.RequiredGuardrailsAsync(default).ReturnsForAnyArgs([]);
        Models.ResolveAsync(default!, default!, default).ReturnsForAnyArgs(new RouteInfo([]));
    }

    public IContextPlane? ContextPlane { get; set; }

    public ReferenceResolver Resolver(bool withModels = true) => new(Designs, Catalogue, Context, withModels ? [Models] : [], ContextPlane is { } plane ? [plane] : null);

    public void Holds(string slug, AgentPlan plan, int number = 3) =>
        Designs.LatestAsync("support", slug, Arg.Any<CancellationToken>()).Returns(Lookup.Found(new DesignVersionInfo(slug, "agent", number)
        {
            Artefacts = [new ArtefactRef(ArtefactKind.Agent, plan.Name, AgentPlanVersion.Of(Acme, plan))],
            EntryAgentPlan = AgentPlanWriter.Write(plan),
            Description = "Answers about invoices.",
        }));

    public static CanvasDocument Agent(string attachments, string hub = """{"instructions":"Help.","model":"default"}""") =>
        CanvasReader.Read("{\"schemaVersion\":\"2.0\",\"kind\":\"agent\",\"nodes\":[{\"id\":\"agent\",\"type\":\"agent\",\"config\":" + hub + "}"
            + (attachments.Length > 0 ? "," + attachments : "") + "],\"edges\":[]}").Document!;

    public static CanvasDocument Flow(string nodes) =>
        CanvasReader.Read("{\"schemaVersion\":\"2.0\",\"kind\":\"flow\",\"nodes\":[{\"id\":\"begin\",\"type\":\"begin\",\"config\":{\"mode\":\"task\"}}," + nodes + "],\"edges\":[]}").Document!;

    public Task<Result<ResolutionResult>> ResolveAsync(CanvasDocument document, ResolutionScope? scope = null, bool withModels = true) =>
        Resolver(withModels).ResolveAsync(document, Nodes, scope ?? new ResolutionScope(ResolutionMode.Publish, "support"), CancellationToken.None);
}

/// <summary>T6.4: each kind of reference found, missing, and not permitted to this builder; a refusal names the kind, the name and why
/// (L04, section 8; L09, section 2.3).</summary>
public sealed class ResolverTests
{
    [Fact]
    public async Task A_context_layers_catalogue_skill_comes_with_its_files_and_a_skill_of_prism_rags_own_is_not_looked_up()
    {
        var rig = new Rig();
        var version = new string('d', 64);
        var files = new List<SkillFile> { new("SKILL.md", new string('e', 64), "skill") };
        rig.Catalogue.FindSkillAsync("contracts", null, Arg.Any<CancellationToken>()).Returns(Lookup.Found(new SkillEntry(new SkillPlan("contracts", version), HasScripts: false) { Files = files }));
        var document = CanvasReader.Read("""
            {"schemaVersion":"2.0","kind":"context","settings":{"binding":"main"},"nodes":[{"id":"x","type":"extract","config":{"skill":"contracts"}},
             {"id":"y","type":"extract","config":{"skill":"builtin/claims"}},{"id":"z","type":"extract","config":{"skill":"notes@2"}}],"edges":[]}
            """).Document!;

        var result = await rig.ResolveAsync(document);

        result.IsSuccess.Should().BeTrue(result.IsSuccess ? "" : string.Join("; ", result.Error!.Fields.Select(f => f.Message)));
        result.Value.References.SkillFiles["contracts"].Should().BeSameAs(files);
        result.Value.Pins.Skills.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>("contracts", version));
        await rig.Catalogue.Received(1).FindSkillAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>());

        var plan = ContextCompiler.Plan(new CompilationInput
        {
            Workspace = Rig.Acme,
            SolutionSlug = "support",
            DesignSlug = "kb",
            Document = document,
            DocumentHash = CanvasWriter.Hash(document),
            References = result.Value.References,
            Nodes = Rig.Nodes,
            Mode = PublicationMode.Publish,
            VersionNumber = 1,
        }).Plan;
        plan.Skills.Should().ContainSingle().Which.Files.Should().BeSameAs(files);
        plan.Templates.Select(t => t.Body.GetProperty("skill").GetString()).Should().Equal($"contracts@sha256:{version}", "builtin/claims", "notes@2");

        var agent = await rig.ResolveAsync(Rig.Agent("""{"id":"s","type":"skill","config":{"skill":"builtin/claims"}}"""));
        agent.IsSuccess.Should().BeFalse("only a context layer names Prism-RAG's skills; an agent's is a catalogue skill");
    }

    [Fact]
    public async Task Everything_an_agent_names_is_found_and_handed_to_the_compiler_as_values_with_its_pins()
    {
        var rig = new Rig();
        rig.Holds("billing", Rig.Billing);
        var tool = Rig.Tool("orders", "t-hash");
        rig.Catalogue.FindToolAsync("orders", default).ReturnsForAnyArgs(Lookup.Found(tool));
        rig.Catalogue.FindMcpServerAsync("files", default).ReturnsForAnyArgs(Lookup.Found(new McpServerEntry("files", "m-hash", "m-hash") { Tools = new Dictionary<string, string> { ["read"] = "ReadOnly" } }));
        rig.Catalogue.FindSkillAsync("charts", null, default).ReturnsForAnyArgs(Lookup.Found(new SkillEntry(new SkillPlan("charts", "s-1"), HasScripts: true)));
        rig.Catalogue.FindPromptAsync("greeting", null, default).ReturnsForAnyArgs(Lookup.Found(new PromptEntry("greeting", 4, "Be kind.")));
        rig.Catalogue.FindGuardrailAsync("pii", default).ReturnsForAnyArgs(Lookup.Found(new GuardrailPlan("pii.mask", "g-hash", "input")));
        rig.Catalogue.FindSandboxAsync("small", default).ReturnsForAnyArgs(Lookup.Found(new SandboxPlan("small", "x-hash") { Isolation = "SharedKernel" }));
        rig.Catalogue.RequiredGuardrailsAsync(default).ReturnsForAnyArgs([new GuardrailPlan("topic.allow", "q-hash", "input")]);
        rig.Catalogue.CredentialExistsAsync("orders-key", default).ReturnsForAnyArgs(true);
        var document = Rig.Agent("""
            {"id":"t","type":"tool","config":{"tool":"orders","credential":"orders-key"}},{"id":"m","type":"mcp-server","config":{"server":"files"}},
            {"id":"s","type":"skill","config":{"skill":"charts"}},{"id":"g","type":"guardrail","config":{"guardrail":"pii"}},
            {"id":"x","type":"sandbox","config":{"profile":"small"}},{"id":"d","type":"delegate","config":{"design":"billing"}}
            """, """{"instructions":"Help.","model":"default","prompt":"greeting"}""");

        var result = await rig.ResolveAsync(document);

        result.IsSuccess.Should().BeTrue(result.IsSuccess ? "" : string.Join("; ", result.Error!.Fields.Select(f => f.Message)));
        var (references, pins) = result.Value;
        references.Designs["billing"].Version.Should().Be(3);
        references.Designs["billing"].AgentPlan!.Name.Should().Be("support--billing", "the entry's plan, so that the delegate's risk can be derived");
        references.Tools["orders"].Should().Be(tool);
        references.McpServers["files"].AcceptedHash.Should().Be("m-hash");
        references.Skills["charts"].Version.Should().Be("s-1");
        references.SkillsWithScripts.Should().Contain("charts");
        references.Prompts["greeting"].Text.Should().Be("Be kind.");
        references.Guardrails["pii"].Id.Should().Be("pii.mask");
        references.RequiredGuardrails.Select(g => g.Id).Should().Equal("topic.allow");
        references.Sandboxes["small"].Isolation.Should().Be("SharedKernel");
        pins.Designs.Should().Equal(new Dictionary<string, int> { ["billing"] = 3 });
        pins.Tools["orders"].Should().Be("t-hash");
        pins.Prompts["greeting"].Should().Be(4);
        pins.RequiredGuardrails.Should().Equal("q-hash");
        pins.Models.Should().Equal("default:chat");
        pins.Credentials.Should().Equal("orders-key");

        // What the resolver gives is what the compiler needs: the agent compiles against it.
        var compiled = new AgentCompiler().Compile(new CompilationInput
        {
            Workspace = Rig.Acme,
            SolutionSlug = "support",
            DesignSlug = "helper",
            Document = document,
            DocumentHash = CanvasWriter.Hash(document),
            References = references,
            Nodes = Rig.Nodes,
            Mode = PublicationMode.Publish,
            VersionNumber = 1,
        });
        compiled.Entry!.AgentPlan!.Instructions.Should().StartWith("Be kind.");
    }

    public static TheoryData<string, string, string> Kinds => new()
    {
        { """{"id":"t","type":"tool","config":{"tool":"orders"}}""", "catalogue:tool", "orders" },
        { """{"id":"m","type":"mcp-server","config":{"server":"files"}}""", "catalogue:mcp-server", "files" },
        { """{"id":"s","type":"skill","config":{"skill":"charts"}}""", "catalogue:skill", "charts" },
        { """{"id":"g","type":"guardrail","config":{"guardrail":"pii"}}""", "catalogue:guardrail", "pii" },
        { """{"id":"x","type":"sandbox","config":{"profile":"small"}}""", "catalogue:sandbox", "small" },
        { """{"id":"d","type":"delegate","config":{"design":"billing"}}""", "design:agent,team", "billing" },
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_reference_that_is_not_there_is_refused_naming_the_kind_the_name_and_why(string node, string kind, string name)
    {
        var result = await new Rig().ResolveAsync(Rig.Agent(node));

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("studio.publish.unresolved");
        result.Error!.Details.Should().Contain(new Dictionary<string, string> { ["kind"] = kind, ["name"] = name, ["reason"] = "missing" });
        result.Error!.Fields.Should().ContainSingle().Which.Field.Should().StartWith("/nodes/1/config/");
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_reference_the_builder_may_not_use_is_refused_as_not_permitted(string node, string kind, string name)
    {
        var rig = new Rig();
        rig.Designs.LatestAsync(default!, default!, default).ReturnsForAnyArgs(Lookup.NotPermitted<DesignVersionInfo>());
        rig.Catalogue.FindToolAsync(default!, default).ReturnsForAnyArgs(Lookup.NotPermitted<ToolPlan>());
        rig.Catalogue.FindMcpServerAsync(default!, default).ReturnsForAnyArgs(Lookup.NotPermitted<McpServerEntry>());
        rig.Catalogue.FindSkillAsync(default!, default, default).ReturnsForAnyArgs(Lookup.NotPermitted<SkillEntry>());
        rig.Catalogue.FindGuardrailAsync(default!, default).ReturnsForAnyArgs(Lookup.NotPermitted<GuardrailPlan>());
        rig.Catalogue.FindSandboxAsync(default!, default).ReturnsForAnyArgs(Lookup.NotPermitted<SandboxPlan>());

        var result = await rig.ResolveAsync(Rig.Agent(node));

        result.Error!.Details.Should().Contain(new Dictionary<string, string> { ["kind"] = kind, ["name"] = name, ["reason"] = "not_permitted" });
        result.Error!.Message.Should().Contain("may not use");
    }

    [Fact]
    public async Task A_prompt_a_credential_and_a_design_without_a_version_are_refused_each_with_its_reason()
    {
        var rig = new Rig();
        rig.Designs.LatestAsync("support", "billing", default).ReturnsForAnyArgs(Lookup.Unpublished<DesignVersionInfo>());
        rig.Catalogue.FindPromptAsync(default!, default, default).ReturnsForAnyArgs(Lookup.NotPermitted<PromptEntry>());

        var result = await rig.ResolveAsync(Rig.Agent("""
            {"id":"d","type":"delegate","config":{"design":"billing"}},{"id":"t","type":"tool","config":{"tool":"orders","credential":"nobody"}}
            """, """{"instructions":"Help.","model":"default","prompt":"greeting"}"""));

        result.Error!.Fields.Select(f => (f.Field, f.Code)).Should().BeEquivalentTo([
            ("/nodes/0/config/prompt", "not_permitted"), ("/nodes/1/config/design", "unpublished"), ("/nodes/2/config/tool", "missing"), ("/nodes/2/config/credential", "missing"),
        ]);
        result.Error!.Fields.Single(f => f.Code == "unpublished").Message.Should().Contain("publish it first, or publish both in a release");
    }

    [Fact]
    public async Task An_mcp_server_whose_tools_moved_on_is_refused_with_its_own_code()
    {
        var rig = new Rig();
        rig.Catalogue.FindMcpServerAsync("files", default).ReturnsForAnyArgs(Lookup.Found(new McpServerEntry("files", "accepted", "moved")));

        var result = await rig.ResolveAsync(Rig.Agent("""{"id":"m","type":"mcp-server","config":{"server":"files"}}"""));

        result.Error!.Code.Should().Be("studio.mcp.tools_changed");
        result.Error!.Kind.Should().Be(ErrorKind.Conflict);
    }

    [Fact]
    public async Task A_document_that_names_a_context_layer_needs_prism_rag_which_is_not_installed_until_t10()
    {
        var result = await new Rig().ResolveAsync(Rig.Agent("""{"id":"k","type":"knowledge","config":{"layer":"handbook"}},{"id":"t","type":"tool","config":{"tool":"orders"}}"""));

        result.Error!.Code.Should().Be("studio.context.not_installed", "a context layer outranks the other failures");
        result.Error!.Details["kind"].Should().Be("design:context");
        result.Error!.Fields.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_context_layer_resolves_to_its_binding_and_the_identities_of_its_live_version_and_for_a_test_its_latest()
    {
        var rig = new Rig { ContextPlane = Substitute.For<IContextPlane>() };
        rig.ContextPlane.IsAvailable.Returns(true);
        var artefacts = ContextArtefacts.Of("main", new ContextPublication
        {
            Templates = [new TemplateIdentity("ingestion", "kb-r", "sha256:" + new string('1', 64)), new TemplateIdentity("retrieval", "kb-s", "sha256:" + new string('2', 64))],
            Datasets = new Dictionary<string, string> { ["handbook"] = "ds_1" },
            Memories = new Dictionary<string, string> { ["support"] = "mem_1" },
        }).ToJson();
        rig.Designs.ContextLayerAsync("support", "kb", false, Arg.Any<CancellationToken>()).Returns(Lookup.Found(new ContextLayerVersion("kb", 2, artefacts)));
        rig.Designs.ContextLayerAsync("support", "kb", true, Arg.Any<CancellationToken>()).Returns(Lookup.Found(new ContextLayerVersion("kb", 3, artefacts)));
        rig.Designs.ContextLayerAsync("support", "draft-only", Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(Lookup.Unpublished<ContextLayerVersion>());
        rig.Designs.ContextLayerAsync("support", "odd", Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(Lookup.Found(new ContextLayerVersion("odd", 1, "[]")));
        var agent = Rig.Agent("""{"id":"k","type":"knowledge","config":{"layer":"kb"}}""");

        var published = await rig.ResolveAsync(agent);

        published.IsSuccess.Should().BeTrue(published.IsSuccess ? "" : published.Error!.Message);
        var layer = published.Value.References.ContextLayers["kb"];
        layer.Should().BeEquivalentTo(new ResolvedContextLayer("kb", "main") { Retrieval = "kb-s@sha256:" + new string('2', 64), Datasets = ["ds_1"], Memories = ["mem_1"] });
        published.Value.Pins.ContextLayers.Should().Equal(new Dictionary<string, int> { ["kb"] = 2 });
        (await rig.ResolveAsync(agent, new ResolutionScope(ResolutionMode.Test, "support"))).Value.Pins.ContextLayers["kb"].Should().Be(3, "a test runs a layer's latest");

        var unpublished = await rig.ResolveAsync(Rig.Agent("""{"id":"k","type":"knowledge","config":{"layer":"draft-only"}}"""));
        unpublished.Error!.Code.Should().Be("studio.publish.unresolved");
        unpublished.Error!.Details["reason"].Should().Be("unpublished");
        (await rig.ResolveAsync(Rig.Agent("""{"id":"k","type":"knowledge","config":{"layer":"odd"}}"""))).Error!.Details["reason"].Should().Be("unpublished", "a version without a layer's artefacts");
    }

    [Fact]
    public async Task A_context_layers_own_models_are_prism_rags_and_not_looked_up_in_the_model_plane()
    {
        var rig = new Rig();
        rig.Models.ResolveAsync(default!, default!, default).ReturnsForAnyArgs((RouteInfo?)null);
        var layer = CanvasReader.Read("""
            {"schemaVersion":"2.0","kind":"context","settings":{"binding":"main"},"nodes":[{"id":"ds","type":"dataset","config":{"dataset":"d","embedding":"openai/text-embedding-3-small"}}],"edges":[]}
            """).Document!;

        var result = await rig.ResolveAsync(layer);

        result.IsSuccess.Should().BeTrue(result.IsSuccess ? "" : result.Error!.Message);
        await rig.Models.DidNotReceiveWithAnyArgs().ResolveAsync(default!, default!, default);
    }

    [Fact]
    public async Task A_release_resolves_a_design_it_publishes_to_the_version_it_is_about_to_get()
    {
        var rig = new Rig();
        rig.Holds("billing", Rig.Billing, number: 3);
        var next = new ResolvedDesign("billing", CanvasKind.Agent, 4) { Artefacts = [new ArtefactRef(ArtefactKind.Agent, "support--billing", new string('b', 64))], AgentPlan = Rig.Billing };

        var result = await rig.ResolveAsync(Rig.Agent("""{"id":"d","type":"delegate","config":{"design":"billing"}}"""),
            new ResolutionScope(ResolutionMode.Release, "support") { Release = new Dictionary<string, ResolvedDesign> { ["billing"] = next } });

        result.Value.Pins.Designs["billing"].Should().Be(4);
        await rig.Designs.DidNotReceiveWithAnyArgs().LatestAsync(default!, default!, default);
    }

    [Fact]
    public async Task A_test_with_my_other_drafts_resolves_a_design_to_a_test_publication_of_its_draft()
    {
        var rig = new Rig();
        var drafted = new ResolvedDesign("billing", CanvasKind.Agent, 0) { Artefacts = [new ArtefactRef(ArtefactKind.Agent, "support--billing", new string('d', 64))], AgentPlan = Rig.Billing };
        var asked = new List<string>();

        var result = await rig.ResolveAsync(Rig.Agent("""{"id":"d","type":"delegate","config":{"design":"billing"}}"""),
            new ResolutionScope(ResolutionMode.TestWithDrafts, "support") { TestDraft = (slug, _) => { asked.Add(slug); return Task.FromResult(Lookup.Found(drafted)); } });

        result.Value.References.Designs["billing"].Artefacts[0].Version.Should().Be(new string('d', 64));
        asked.Should().Equal("billing");
    }

    [Fact]
    public async Task A_flow_resolves_its_agents_tools_sandboxes_and_models_in_bodies_too()
    {
        var rig = new Rig();
        rig.Holds("billing", Rig.Billing);
        rig.Catalogue.FindSandboxAsync("small", default).ReturnsForAnyArgs(Lookup.Found(new SandboxPlan("small", "x-hash") { Isolation = "SharedKernel" }));

        var result = await rig.ResolveAsync(Rig.Flow("""
            {"id":"a","type":"agent","config":{"design":"billing"}},
            {"id":"loop","type":"iteration","config":{"items":"{{begin.items}}"},"body":{"nodes":[{"id":"c","type":"code","config":{"profile":"small","language":"python","code":"x"}}],"edges":[]}}
            """));

        result.IsSuccess.Should().BeTrue(result.IsSuccess ? "" : string.Join("; ", result.Error!.Fields.Select(f => f.Field + " " + f.Message)));
        result.Value.Pins.Designs.Keys.Should().Equal("billing");
        result.Value.Pins.Sandboxes.Keys.Should().Equal("small");
    }
}

/// <summary>T6.4: a design is pinned to the version that was latest at resolution, and a later publication of the target does not change a stored
/// pin.</summary>
public sealed class PinTests
{
    [Fact]
    public async Task A_stored_pin_keeps_the_version_that_was_latest_at_resolution()
    {
        var rig = new Rig();
        rig.Holds("billing", Rig.Billing, number: 3);
        var document = Rig.Agent("""{"id":"d","type":"delegate","config":{"design":"billing"}}""");
        var first = (await rig.ResolveAsync(document)).Value.Pins;
        var stored = first.ToJson().ToJsonString();

        rig.Holds("billing", Rig.Billing with { Instructions = "Newer." }, number: 4);
        var later = (await rig.ResolveAsync(document)).Value.Pins;

        Pins.Read(stored).Designs["billing"].Should().Be(3, "what a version stored does not move");
        later.Designs["billing"].Should().Be(4);
        later.Hash().Should().NotBe(first.Hash(), "a publication after the target's sees a change, and is not answered as unchanged");
        Pins.Read(stored).Hash().Should().Be(first.Hash(), "the stored pins read back to the same hash");
    }

    [Fact]
    public void A_stored_null_reads_as_empty_pins()
    {
        var pins = Pins.Read("null");

        pins.Designs.Should().BeEmpty();
        pins.Hash().Should().Be(new Pins().Hash());
    }

    [Fact]
    public void Pins_are_written_in_key_order_whatever_the_order_they_were_found_in()
    {
        var a = new Pins { Tools = new Dictionary<string, string> { ["b"] = "2", ["a"] = "1" } };
        var b = new Pins { Tools = new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" } };

        a.Hash().Should().Be(b.Hash());
        JsonSerializer.Serialize(Pins.Read(a.ToJson().ToJsonString()).Tools).Should().Be("""{"a":"1","b":"2"}""");
    }
}

/// <summary>T6.4: a model target is checked with the model plane before compilation; a route the workspace does not have is refused.</summary>
public sealed class ModelTargetTests
{
    [Fact]
    public async Task A_route_that_the_workspace_does_not_have_is_refused_before_compilation()
    {
        var rig = new Rig();
        rig.Models.ResolveAsync(default!, "route:fast", default).ReturnsForAnyArgs(callInfo => callInfo.ArgAt<string>(1) == "route:fast" ? null : new RouteInfo([]));

        var result = await rig.ResolveAsync(Rig.Agent("", """{"instructions":"Help.","model":"fast"}"""));

        result.Error!.Code.Should().Be("studio.publish.unresolved");
        result.Error!.Details.Should().Contain(new Dictionary<string, string> { ["kind"] = "model", ["name"] = "route:fast", ["reason"] = "unknown_model" });
    }

    [Fact]
    public async Task A_model_target_is_kept_as_written_and_unchecked_where_the_host_has_no_model_plane()
    {
        var result = await new Rig().ResolveAsync(Rig.Agent("", """{"instructions":"Help.","model":{"target":"openai/gpt-x"}}"""), withModels: false);

        result.Value.Pins.Models.Should().Equal("openai/gpt-x");
    }
}

/// <summary>T6.4: a value named a hundred times is looked up once.</summary>
public sealed class ResolverCostTests
{
    [Fact]
    public async Task A_value_named_a_hundred_times_is_looked_up_once()
    {
        var rig = new Rig();
        rig.Catalogue.FindToolAsync("orders", default).ReturnsForAnyArgs(Lookup.Found(Rig.Tool("orders", "t")));
        rig.Holds("billing", Rig.Billing);
        var nodes = string.Join(",", Enumerable.Range(0, 100).Select(i =>
            "{\"id\":\"a" + i + "\",\"type\":\"agent\",\"config\":{\"design\":\"billing\",\"model\":\"default\"}},{\"id\":\"t" + i + "\",\"type\":\"tool\",\"config\":{\"tool\":\"orders\"}}"));

        var result = await rig.ResolveAsync(Rig.Flow(nodes));

        result.IsSuccess.Should().BeTrue();
        await rig.Catalogue.ReceivedWithAnyArgs(1).FindToolAsync(default!, default);
        await rig.Designs.ReceivedWithAnyArgs(1).LatestAsync(default!, default!, default);
        await rig.Models.ReceivedWithAnyArgs(1).ResolveAsync(default!, default!, default);
    }
}
