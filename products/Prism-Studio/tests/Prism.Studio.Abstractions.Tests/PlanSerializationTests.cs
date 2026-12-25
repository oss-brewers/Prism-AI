using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Canvas;
using Prism.Studio.Plans;

namespace Prism.Studio.Abstractions.Tests;

/// <summary>T1.1: each plan record round-trips, with the documented property names, and keeps what it does not know.</summary>
public sealed class PlanSerializationTests
{
    internal static AgentPlan FullAgent() => new()
    {
        Name = "support--triage",
        Description = "Sorts a request into a queue.",
        Instructions = "You triage {{sys.query}}.",
        Model = new ModelPlan("route:assistants") { Fallbacks = ["openai/gpt-5-mini"], Parameters = new() { Temperature = 0.2, MaxOutputTokens = 800 } },
        Limits = new LimitSettings { MaxSteps = 12, MaxTokens = 40000, MaxCost = 0.5m, MaxActiveTime = TimeSpan.FromMinutes(5) },
        Tools = [new ToolPlan("crm-lookup", "h1")
        {
            Source = new ToolSourcePlan("http") { Settings = JsonElement.Parse("""{"method":"GET","url":"https://crm.example/{id}"}""") },
            Descriptor = new ToolDescriptorPlan { Name = "crm_lookup", Description = "Finds a customer.", ParameterSchema = JsonElement.Parse("""{"type":"object"}"""), Risk = "ReadOnly" },
            Credential = "crm",
            Approval = ToolApproval.Always,
        }],
        Mcp = [new McpPlan("github", "h2") { Tools = ["search_issues"] }],
        Context = [new ContextBindingPlan("knowledge", "main") { Retrieval = "faq@3", Datasets = ["ds1"] }],
        Skills = [new SkillPlan("triage", "abc")],
        Guardrails = [new GuardrailPlan("pii.mask", "h3", "output") { Settings = JsonElement.Parse("""{"kinds":["email"]}"""), OnFinding = "change" }],
        Sandbox = new SandboxPlan("python", "h4") { Isolation = "UserSpaceKernel", CodeExecution = true, Limits = JsonElement.Parse("""{"cpu":1}""") },
        Output = new OutputPlan("schema") { Name = "ticket", Schema = JsonElement.Parse("""{"type":"object"}""") },
        Delegates = [new DelegatePlan("support--billing-pabc123456789", "v1", "Billing questions.", "ReadOnly")],
        Handoffs = [new HandoffPlan("support--human-pdef123456789", "v2", "A person.")],
        Compaction = new CompactionPlan("summarise") { KeepTurns = 8 },
        OutputRelease = "AfterGuardrails",
    };

    internal static FlowPlan Flow() => new()
    {
        Name = "support--intake",
        Version = "8.0.0",
        DocumentHash = "5d1c",
        Mode = FlowMode.Conversational,
        Variables = new CanvasVariables { Conversation = [new CanvasVariable("priority", "number")], Environment = [new CanvasEnvironmentVariable("CRM", Secret: true) { Credential = "crm" }] },
        Graph = new FlowPlanGraph(
            [new FlowPlanNode("begin", "begin", "1"), new FlowPlanNode("triage", "agent", "1") { Config = JsonElement.Parse("""{"agent":"support--triage"}"""), References = [new ResolvedRef("agent", "support--triage") { Version = "77fa" }] }],
            [new CanvasEdge("begin", "triage")]),
    };

    private static JsonObject Json<T>(T value) => JsonSerializer.SerializeToNode(value, PlanJson.Options)!.AsObject();

    [Fact]
    public void An_agent_plan_round_trips()
    {
        var plan = FullAgent();
        var json = JsonSerializer.Serialize(plan, PlanJson.Options);
        var back = JsonSerializer.Deserialize<AgentPlan>(json, PlanJson.Options)!;
        JsonSerializer.Serialize(back, PlanJson.Options).Should().Be(json);
    }

    [Fact]
    public void A_flow_plan_round_trips()
    {
        var json = JsonSerializer.Serialize(Flow(), PlanJson.Options);
        JsonSerializer.Serialize(JsonSerializer.Deserialize<FlowPlan>(json, PlanJson.Options), PlanJson.Options).Should().Be(json);
    }

    [Fact]
    public void An_agent_plan_has_the_documented_names()
    {
        var json = Json(FullAgent());
        json.Select(p => p.Key).Should().BeEquivalentTo(
            "plan", "name", "description", "instructions", "model", "limits", "tools", "mcp", "context", "skills", "guardrails", "sandbox",
            "output", "delegates", "handoffs", "handoffHistory", "compaction", "outputRelease");
        json["plan"]!.GetValue<string>().Should().Be("prism.studio/agent/1");
        json["tools"]![0]!["approval"]!.GetValue<string>().Should().Be("always");
        json["tools"]![0]!["descriptor"]!["parameterSchema"].Should().NotBeNull();
        json["model"]!["parameters"]!["maxOutputTokens"]!.GetValue<int>().Should().Be(800);
        json["limits"]!["maxCost"]!.GetValue<decimal>().Should().Be(0.5m);
    }

    [Fact]
    public void A_flow_plan_has_the_documented_names()
    {
        var json = Json(Flow());
        json["plan"]!.GetValue<string>().Should().Be("prism.studio/flow/1");
        json["mode"]!.GetValue<string>().Should().Be("conversational");
        json["graph"]!["nodes"]![1]!["typeVersion"]!.GetValue<string>().Should().Be("1");
        json["graph"]!["edges"]![0]!.AsObject().Select(p => p.Key).Should().BeEquivalentTo("from", "to");
        json["variables"]!["environment"]![0]!["credential"]!.GetValue<string>().Should().Be("crm");
    }

    [Fact]
    public void An_unknown_property_is_kept()
    {
        var json = Json(FullAgent());
        json["futureSetting"] = new JsonObject { ["a"] = 1 };
        var back = JsonSerializer.Deserialize<AgentPlan>(json.ToJsonString(), PlanJson.Options)!;
        back.Extensions.Should().ContainKey("futureSetting");
        Json(back)["futureSetting"]!["a"]!.GetValue<int>().Should().Be(1);

        var flow = Json(Flow());
        flow["x"] = true;
        Json(JsonSerializer.Deserialize<FlowPlan>(flow.ToJsonString(), PlanJson.Options)!)["x"]!.GetValue<bool>().Should().BeTrue();
    }

    [Fact]
    public void The_smallest_agent_plan_takes_its_defaults()
    {
        var plan = JsonSerializer.Deserialize<AgentPlan>("""{"name":"a--b","instructions":"Hi.","model":{"target":"default:chat"}}""", PlanJson.Options)!;
        plan.Plan.Should().Be(AgentPlan.Schema);
        plan.Output.Should().Be(OutputPlan.Text);
        plan.HandoffHistory.Should().Be("DropHandoffCalls");
        plan.OutputRelease.Should().Be("Streaming");
        plan.Tools.Should().BeEmpty();
    }

    [Fact]
    public void A_context_plan_round_trips()
    {
        var plan = new ContextPlan
        {
            Binding = "main",
            Datasets = [new DatasetRequest("faq") { EmbeddingModel = "openai/text-embedding-3-small" }],
            Sources = [new SourceRequest("faq", "web") { Settings = JsonElement.Parse("""{"url":"https://x"}"""), Schedule = "0 * * * *" }],
            Memories = [new MemoryRequest("users") { Extraction = "facts" }],
            Templates = [new TemplateDocument("retrieval", "faq-search", JsonElement.Parse("""{"strategy":"hybrid"}""")) { Identity = "sha256:1" }],
            Skills = [new SkillPackage("extract", "v1") { Files = [new SkillFile("SKILL.md", "h", "skill")] }],
            Pins = [new DatasetPin("faq") { Templates = ["t1", "t2"] }],
        };
        var json = JsonSerializer.Serialize(plan, PlanJson.Options);
        JsonSerializer.Serialize(JsonSerializer.Deserialize<ContextPlan>(json, PlanJson.Options), PlanJson.Options).Should().Be(json);
    }

    [Fact]
    public void An_enum_given_as_a_number_is_refused() =>
        FluentActions.Invoking(() => JsonSerializer.Deserialize<FlowPlan>("""{"name":"a","version":"1.0.0","documentHash":"h","mode":1,"graph":{"nodes":[],"edges":[]}}""", PlanJson.Options))
            .Should().Throw<JsonException>();
}

public sealed class PlanDefaultsTests
{
    [Fact]
    public void A_node_without_configuration_writes_an_empty_object()
    {
        var node = new Prism.Studio.Plans.FlowPlanNode("begin", "begin", "1");
        System.Text.Json.JsonSerializer.Serialize(node, Prism.Studio.Plans.PlanJson.Options).Should().Contain("\"config\":{}");
        new Prism.Studio.Plans.ToolSourcePlan("builtin").Settings.GetRawText().Should().Be("{}");
    }
}
