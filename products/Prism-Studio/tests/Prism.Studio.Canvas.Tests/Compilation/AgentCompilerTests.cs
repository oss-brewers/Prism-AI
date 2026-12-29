using System.Collections.Frozen;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CsCheck;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Plans;

namespace Prism.Studio.Canvas.Tests.Compilation;

/// <summary>What the compiler tests share: Studio's catalogue, and references resolved by hand.</summary>
internal static class Compiling
{
    public static readonly NodeCatalogue Nodes = NodeCatalogue.From([BuiltInNodes.Instance]);
    public static readonly WorkspaceId Workspace = new("acme");

    private static readonly JsonElement Parameters = JsonElement.Parse("""{"type":"object","properties":{"id":{"type":"string"}}}""");

    public static ToolPlan Tool(string slug, string name, string risk, int timeout = 30) => new(slug, "h-" + slug)
    {
        Source = new ToolSourcePlan("http") { Settings = JsonElement.Parse($$"""{"url":"https://api.example.com/{{slug}}"}""") },
        Descriptor = new ToolDescriptorPlan { Name = name, Description = $"Looks {name} up.", ParameterSchema = Parameters, Risk = risk, TimeoutSeconds = timeout, MaxResultBytes = 32768 },
    };

    public static AgentPlan Writer { get; } = new()
    {
        Name = "support--writer-agent",
        Instructions = "Write the report.",
        Model = new ModelPlan("default:chat"),
        Tools = [Tool("files", "save_file", "StateChanging")],
    };

    public static ResolvedReferences References { get; } = new()
    {
        Tools = new Dictionary<string, ToolPlan>
        {
            ["orders-lookup"] = Tool("orders-lookup", "lookup_order", "ReadOnly"),
            ["refund"] = Tool("refund", "refund_order", "Destructive"),
        }.ToFrozenDictionary(),
        McpServers = new Dictionary<string, ResolvedMcpServer>
        {
            ["web-search"] = new("web-search", "mcp-hash-1") { Tools = new Dictionary<string, string> { ["search"] = "ReadOnly", ["fetch"] = "ReadOnly", ["post"] = "StateChanging" } },
        }.ToFrozenDictionary(),
        Guardrails = new Dictionary<string, GuardrailPlan> { ["pii-mask"] = new("pii-mask", "g-hash", "input") }.ToFrozenDictionary(),
        RequiredGuardrails = [new GuardrailPlan("prompt-shield", "ps-hash", "input")],
        Sandboxes = new Dictionary<string, SandboxPlan> { ["standard"] = new("standard", "s-hash") { Isolation = "UserSpaceKernel" } }.ToFrozenDictionary(),
        Skills = new Dictionary<string, SkillPlan> { ["charts"] = new("charts", "3"), ["python"] = new("python", "1") }.ToFrozenDictionary(),
        SkillsWithScripts = new HashSet<string> { "python" },
        Prompts = new Dictionary<string, ResolvedPrompt> { ["house-style"] = new("house-style", 2, "Be brief.") }.ToFrozenDictionary(),
        ContextLayers = new Dictionary<string, ResolvedContextLayer>
        {
            ["handbook"] = new("handbook", "main") { Retrieval = "handbook--retrieval@1", Datasets = ["handbook"], Memories = ["people"] },
        }.ToFrozenDictionary(),
        Designs = new Dictionary<string, ResolvedDesign>
        {
            ["writer-agent"] = new("writer-agent", CanvasKind.Agent, 4)
            {
                Artefacts = [new ArtefactRef(ArtefactKind.Agent, Writer.Name, AgentPlanVersion.Of(Workspace, Writer))],
                AgentPlan = Writer,
                Description = "Writes reports.",
            },
            ["flow-team"] = new("flow-team", CanvasKind.Team, 1) { Artefacts = [new ArtefactRef(ArtefactKind.Workflow, "support--flow-team", "1.0.0")] },
        }.ToFrozenDictionary(),
    };

    public static CompilationResult Compile(string json, ResolvedReferences? references = null, string design = "helper")
    {
        var document = CanvasReader.Read(json).Document!;
        return new AgentCompiler().Compile(new CompilationInput
        {
            Workspace = Workspace,
            SolutionSlug = "support",
            DesignSlug = design,
            Document = document,
            DocumentHash = CanvasWriter.Hash(document),
            References = references ?? References,
            Nodes = Nodes,
            Mode = PublicationMode.Publish,
            VersionNumber = 1,
        });
    }

    public static string Agent(string attachments = "", string edges = "", string hub = """{"instructions":"Help customers.","model":"default"}""") =>
        $$"""{"schemaVersion":"2.0","kind":"agent","nodes":[{"id":"agent","type":"agent","config":{{hub}}}{{(attachments.Length > 0 ? "," + attachments : "")}}],"edges":[{{edges}}]}""";
}

/// <summary>The agent compiler (T6.1; L04, section 3): for each attachment, the plan element it gives; the overrides' limits; the steps.</summary>
public sealed class AgentCompilerTests
{
    private static AgentPlan Plan(string json, ResolvedReferences? references = null) => Compiling.Compile(json, references).Entry!.AgentPlan!;

    [Fact]
    public void The_hub_gives_the_instructions_the_model_its_parameters_limits_output_and_compaction()
    {
        var plan = Plan(Compiling.Agent(hub: """
            {"instructions":"Help.","prompt":"house-style","model":{"route":"fast"},"fallbacks":["anthropic/claude","default"],"parameters":{"temperature":0.2,"maxOutputTokens":800},
             "limits":{"maxSteps":12,"maxCost":0.5},"output":{"mode":"schema","schema":{"type":"object"}},"compaction":{"strategy":"summary","window":6}}
            """));

        plan.Name.Should().Be("support--helper");
        plan.Instructions.Should().Be("Be brief.\n\nHelp.", "a catalogue prompt is placed before the node's own instructions");
        plan.Model.Target.Should().Be("route:fast");
        plan.Model.Fallbacks.Should().Equal("anthropic/claude", "default:chat");
        plan.Model.Parameters.Temperature.Should().Be(0.2);
        plan.Model.Parameters.MaxOutputTokens.Should().Be(800);
        plan.Limits.MaxSteps.Should().Be(12);
        plan.Limits.MaxCost.Should().Be(0.5m);
        plan.Output.Mode.Should().Be("schema");
        plan.Compaction!.Strategy.Should().Be("summary");
        plan.Compaction.KeepTurns.Should().Be(6);
        Plan(Compiling.Agent()).Output.Should().Be(OutputPlan.Text);
    }

    [Fact]
    public void A_tool_gives_its_plan_with_overrides_that_only_lower_or_tighten()
    {
        var plan = Plan(Compiling.Agent(
            """{"id":"t","type":"tool","config":{"tool":"orders-lookup","timeoutSeconds":10,"maxResultBytes":99999999,"approval":"always","credential":"crm"}}""",
            """{"from":"t","to":"agent","port":"tools"}"""));

        var tool = plan.Tools.Single();
        tool.Ref.Should().Be("orders-lookup");
        tool.Descriptor.TimeoutSeconds.Should().Be(10, "a timeout may be lowered");
        tool.Descriptor.MaxResultBytes.Should().Be(32768, "a result limit may not be raised");
        tool.Approval.Should().Be(ToolApproval.Always);
        tool.Credential.Should().Be("crm");
        Plan(Compiling.Agent("""{"id":"t","type":"tool","config":{"tool":"orders-lookup","timeoutSeconds":600}}""", """{"from":"t","to":"agent"}"""))
            .Tools.Single().Descriptor.TimeoutSeconds.Should().Be(30, "a timeout may not be raised");
    }

    [Fact]
    public void Each_attachment_gives_its_element()
    {
        var plan = Plan(Compiling.Agent(
            """
            {"id":"m","type":"mcp-server","config":{"server":"web-search","tools":["search"]}},
            {"id":"m2","type":"mcp-server","config":{"server":"web-search"}},
            {"id":"k","type":"knowledge","config":{"layer":"handbook","mode":"tools"}},
            {"id":"mem","type":"memory","config":{"layer":"handbook","access":"both"}},
            {"id":"s","type":"skill","config":{"skill":"charts"}},
            {"id":"g","type":"guardrail","config":{"guardrail":"pii-mask","stage":"output","action":"redact"}},
            {"id":"box","type":"sandbox","config":{"profile":"standard","runCode":false}},
            {"id":"d","type":"delegate","config":{"design":"writer-agent","shareConversation":true}},
            {"id":"h","type":"handoff","config":{"design":"writer-agent","description":"Takes over."}}
            """, ""));

        plan.Mcp.Select(m => (m.Server, string.Join(",", m.Tools), m.PinnedToolsHash)).Should().Equal(("web-search", "search", "mcp-hash-1"), ("web-search", "fetch,post,search", "mcp-hash-1"));
        plan.Context.Select(c => (c.Kind, c.Binding)).Should().Equal(("knowledge", "main"), ("memory", "main"));
        plan.Context[0].Mode.Should().Be("tools");
        plan.Context[0].Retrieval.Should().Be("handbook--retrieval@1");
        plan.Context[1].Memory.Should().Be("people");
        plan.Context[1].Access.Should().Be("both");
        plan.Skills.Single().Should().Be(new SkillPlan("charts", "3"));
        plan.Guardrails.Select(g => (g.Id, g.Stage, g.OnFinding)).Should().Equal(("pii-mask", "output", "redact"), ("prompt-shield", "input", "block"));
        plan.Sandbox!.Profile.Should().Be("standard");
        plan.Sandbox.CodeExecution.Should().BeFalse();
        plan.Delegates.Single().Description.Should().Be("Writes reports.", "the target design's description when the node gives none");
        plan.Delegates.Single().PassConversation.Should().BeTrue();
        plan.Delegates.Single().Risk.Should().Be("StateChanging");
        plan.Handoffs.Single().Description.Should().Be("Takes over.");
        plan.Delegates.Single().Agent.Should().MatchRegex("^support--writer-agent-p[0-9a-f]{12}$");
    }

    [Fact]
    public void The_required_guardrails_are_added_once_and_every_list_is_in_key_order()
    {
        var plan = Plan(Compiling.Agent(
            """{"id":"z","type":"tool","config":{"tool":"refund"}},{"id":"a","type":"tool","config":{"tool":"orders-lookup"}},{"id":"g","type":"guardrail","config":{"guardrail":"pii-mask"}}""", ""));

        plan.Tools.Select(t => t.Ref).Should().Equal("orders-lookup", "refund");
        plan.Guardrails.Select(g => g.Id).Should().Equal("pii-mask", "prompt-shield");
        var already = Compiling.References with { Guardrails = new Dictionary<string, GuardrailPlan> { ["prompt-shield"] = new("prompt-shield", "ps-hash", "input") } };
        Plan(Compiling.Agent("""{"id":"g","type":"guardrail","config":{"guardrail":"prompt-shield"}}""", ""), already).Guardrails.Should().ContainSingle();
    }

    [Fact]
    public void What_only_the_whole_plan_shows_is_a_finding()
    {
        var twice = Compiling.Compile(Compiling.Agent("""{"id":"a","type":"tool","config":{"tool":"orders-lookup"}},{"id":"b","type":"tool","config":{"tool":"orders-lookup"}}""", ""));
        var scripts = Compiling.Compile(Compiling.Agent("""{"id":"s","type":"skill","config":{"skill":"python"}}""", ""));
        var boxed = Compiling.Compile(Compiling.Agent("""{"id":"s","type":"skill","config":{"skill":"python"}},{"id":"box","type":"sandbox","config":{"profile":"standard"}}""", ""));

        twice.Findings.Should().ContainSingle(f => f.Code == "CNV-505").Which.Arguments["name"].Should().Be("lookup_order");
        scripts.Findings.Should().ContainSingle(f => f.Code == "CNV-507");
        boxed.Findings.Should().BeEmpty();
        twice.HasErrors.Should().BeTrue();
    }

    [Fact]
    public void A_team_that_compiled_to_a_workflow_cannot_be_a_delegate()
    {
        var result = Compiling.Compile(Compiling.Agent("""{"id":"d","type":"delegate","config":{"design":"flow-team"}}""", ""));

        var finding = result.Findings.Should().ContainSingle().Which;
        finding.Code.Should().Be("CNV-501");
        finding.Arguments["fix"].Should().Be("use this team in a flow");
    }

    [Fact]
    public void A_reference_the_input_does_not_hold_is_a_defect_not_a_finding()
    {
        var act = () => Compiling.Compile(Compiling.Agent("""{"id":"t","type":"tool","config":{"tool":"nowhere"}}""", ""));

        act.Should().Throw<InvalidOperationException>().WithMessage("*tool 'nowhere'*");
        var noHub = () => Compiling.Compile("""{"schemaVersion":"2.0","kind":"agent","nodes":[],"edges":[]}""");
        noHub.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void The_entry_is_the_agent_plan_and_its_version_is_the_workspaces_hash_of_its_bytes()
    {
        var result = Compiling.Compile(Compiling.Agent());

        var entry = result.Entry!;
        entry.Ref.Kind.Should().Be(ArtefactKind.Agent);
        entry.Ref.Name.Should().Be("support--helper");
        entry.Ref.Version.Should().Be(AgentPlanVersion.Of(Compiling.Workspace, entry.AgentPlan!));
        entry.Schema.Should().Be(AgentPlan.Schema);
        Encoding.UTF8.GetString(entry.Content.Span).Should().Be(Encoding.UTF8.GetString(AgentPlanWriter.Write(entry.AgentPlan!)));
        new AgentCompiler().Kind.Should().Be(CanvasKind.Agent);
    }
}

/// <summary>A delegate's risk (L04, section 3.1), with nesting.</summary>
public sealed class DelegateRiskTests
{
    private static readonly IReadOnlyDictionary<string, ResolvedMcpServer> Servers = Compiling.References.McpServers;

    private static AgentPlan Plan(params ToolPlan[] tools) => new() { Name = "a", Instructions = "", Model = new ModelPlan("default:chat"), Tools = tools };

    [Fact]
    public void The_risk_is_the_highest_of_what_the_plan_can_do()
    {
        DelegateRisk.Of(Plan(), Servers).Should().Be("ReadOnly");
        DelegateRisk.Of(Plan(Compiling.Tool("a", "a", "ReadOnly"), Compiling.Tool("b", "b", "Destructive")), Servers).Should().Be("Destructive");
        DelegateRisk.Of(Plan() with { Mcp = [new McpPlan("web-search", "h") { Tools = ["search"] }] }, Servers).Should().Be("ReadOnly");
        DelegateRisk.Of(Plan() with { Mcp = [new McpPlan("web-search", "h")] }, Servers).Should().Be("StateChanging", "every accepted tool, when none is selected");
        DelegateRisk.Of(Plan() with { Sandbox = new SandboxPlan("p", "h") { Isolation = "x", CodeExecution = true } }, Servers).Should().Be("StateChanging");
        DelegateRisk.Of(Plan() with { Sandbox = new SandboxPlan("p", "h") { Isolation = "x" } }, Servers).Should().Be("ReadOnly");
        DelegateRisk.Of(Plan() with { Context = [new ContextBindingPlan("memory", "main") { Access = "write" }] }, Servers).Should().Be("StateChanging");
        DelegateRisk.Of(Plan() with { Context = [new ContextBindingPlan("memory", "main")] }, Servers).Should().Be("ReadOnly");
    }

    [Fact]
    public void A_delegates_and_a_handoffs_risk_carry_up_and_are_memoised()
    {
        var risky = Plan(Compiling.Tool("rm", "rm", "Destructive")) with { Name = "risky" };
        var parent = Plan() with { Delegates = [new DelegatePlan("x", "v", "d", "StateChanging")], Handoffs = [new HandoffPlan("risky", "rv", "h")] };
        var memo = new Dictionary<string, string>();

        DelegateRisk.Of(parent, Servers, name => name == "risky" ? risky : null, memo, "pv").Should().Be("Destructive");
        memo.Should().ContainKeys("pv", "rv");
        DelegateRisk.Of(Plan(), Servers, memo: memo, version: "pv").Should().Be("Destructive", "a version computed once is read from the memo");
        DelegateRisk.Rank("Unknown").Should().Be(2);
    }
}

/// <summary>A pinned copy differs from the target's plan only in its name (L04, section 3).</summary>
public sealed class PinnedCopyTests
{
    [Fact]
    public void A_delegates_target_is_emitted_again_under_its_pinned_name()
    {
        var result = Compiling.Compile(Compiling.Agent("""{"id":"d","type":"delegate","config":{"design":"writer-agent"}},{"id":"h","type":"handoff","config":{"design":"writer-agent"}}""", ""));

        var copy = result.Artefacts.Should().ContainSingle(a => ArtefactNames.IsPinned(a.Ref.Name), "one copy for one target, however often it is named").Which;
        var target = Compiling.References.Designs["writer-agent"];
        copy.Ref.Name.Should().Be(ArtefactNames.Pinned(target.Entry.Name, target.Entry.Version));
        (copy.AgentPlan! with { Name = Compiling.Writer.Name }).Should().BeEquivalentTo(Compiling.Writer);
        copy.Ref.Version.Should().Be(AgentPlanVersion.Of(Compiling.Workspace, copy.AgentPlan!));
        result.Entry!.AgentPlan!.Delegates.Single().Version.Should().Be(copy.Ref.Version);
        result.Artefacts[0].Should().Be(result.Entry, "the entry comes first");
    }
}

/// <summary>Determinism (T6.1): any permutation of a document's nodes and edges gives the same plan and the same version.</summary>
public sealed class CompilerDeterminismTests
{
    private const string Document = """
        {"schemaVersion":"2.0","kind":"agent","nodes":[
          {"id":"agent","type":"agent","config":{"instructions":"Help.","model":"default"}},
          {"id":"t1","type":"tool","config":{"tool":"orders-lookup"}},{"id":"t2","type":"tool","config":{"tool":"refund"}},
          {"id":"g","type":"guardrail","config":{"guardrail":"pii-mask"}},{"id":"s","type":"skill","config":{"skill":"charts"}},
          {"id":"m","type":"mcp-server","config":{"server":"web-search","tools":["fetch","search"]}},{"id":"d","type":"delegate","config":{"design":"writer-agent"}}],
         "edges":[{"from":"t1","to":"agent"},{"from":"t2","to":"agent"},{"from":"g","to":"agent"},{"from":"s","to":"agent"},{"from":"m","to":"agent"},{"from":"d","to":"agent"}]}
        """;

    [Fact]
    public void Any_permutation_of_nodes_and_edges_gives_the_same_plan_and_version()
    {
        var expected = Compiling.Compile(Document).Entry!;
        Gen.Int.Array[7].Sample(keys =>
        {
            var json = JsonNode.Parse(Document)!;
            var nodes = json["nodes"]!.AsArray().Select((n, i) => (n!.DeepClone(), keys[i])).OrderBy(p => p.Item2).Select(p => p.Item1).ToList();
            var edges = json["edges"]!.AsArray().Select(e => e!.DeepClone()).Reverse().ToList();
            json["nodes"] = new JsonArray([.. nodes]);
            json["edges"] = new JsonArray([.. edges]);

            var entry = Compiling.Compile(json.ToJsonString()).Entry!;

            entry.Ref.Should().Be(expected.Ref);
            entry.Content.ToArray().Should().Equal(expected.Content.ToArray());
        }, iter: 100);
    }

    [Fact]
    public void Another_workspace_gives_another_version_of_the_same_plan()
    {
        var plan = Compiling.Compile(Document).Entry!.AgentPlan!;

        AgentPlanVersion.Of(new WorkspaceId("globex"), plan).Should().NotBe(AgentPlanVersion.Of(Compiling.Workspace, plan));
    }
}

/// <summary>Each golden agent canvas of T5.1 compiles to the plan committed beside it, byte for byte. With <c>PRISM_STUDIO_UPDATE_GOLDEN=1</c>
/// the committed plans are written again, for review.</summary>
public sealed class CompilerGoldenTests
{
    private static readonly string Folder = Validation.ValidatorParityTests.Source("tests", "fixtures", "canvases");

    public static TheoryData<string> Agents => [.. Directory.GetFiles(Folder, "agent-*.json")
        .Select(Path.GetFileName).Where(n => !n!.Contains(".canonical.", StringComparison.Ordinal) && !n.Contains(".plan.", StringComparison.Ordinal))
        .Select(n => n![..^".json".Length]).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Agents))]
    public void A_golden_agent_canvas_compiles_to_its_committed_plan(string name)
    {
        var references = Compiling.References with
        {
            Tools = new Dictionary<string, ToolPlan>(Compiling.References.Tools) { ["orders-lookup"] = Compiling.Tool("orders-lookup", "lookup_order", "ReadOnly") },
        };
        var result = Compiling.Compile(File.ReadAllText(Path.Combine(Folder, name + ".json")), references, name);
        var bytes = result.Entry!.Content.ToArray();
        var path = Path.Combine(Folder, name + ".plan.json");
        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_UPDATE_GOLDEN") == "1")
        {
            File.WriteAllBytes(path, bytes);
        }

        bytes.Should().Equal(File.ReadAllBytes(path));
        AgentPlanWriter.Write(AgentPlanReader.Read(bytes)).Should().Equal(bytes, "the committed plan reads back as the plan");
    }
}
