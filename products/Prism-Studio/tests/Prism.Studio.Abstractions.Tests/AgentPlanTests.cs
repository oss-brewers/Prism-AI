using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Plans;

namespace Prism.Studio.Abstractions.Tests;

/// <summary>The hand-written plans of tests/fixtures/plans/agents.</summary>
internal static class AgentFixtures
{
    public static readonly string[] Names = ["minimal", "tools", "full"];

    public static byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "plans", "agents", name + ".json"));

    public static JsonObject Node(string name) => JsonNode.Parse(Bytes(name))!.AsObject();

    public static byte[] Bytes(JsonNode node) => Encoding.UTF8.GetBytes(node.ToJsonString());
}

/// <summary>T2.1: a plan is read against <c>prism.studio/agent/1</c>, and refused with the place of each error.</summary>
public sealed class AgentPlanReaderTests
{
    public static TheoryData<string> Fixtures() => [.. AgentFixtures.Names];

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Each_fixture_reads_and_writes_back_to_the_same_plan(string name)
    {
        AgentPlanReader.Validate(AgentFixtures.Bytes(name)).Should().BeEmpty();
        var plan = AgentPlanReader.Read(AgentFixtures.Bytes(name));
        plan.Plan.Should().Be(AgentPlan.Schema);
        var again = AgentPlanReader.Read(AgentPlanWriter.Write(plan));
        AgentPlanWriter.Write(again).Should().Equal(AgentPlanWriter.Write(plan));
    }

    [Fact]
    public void The_full_fixture_reaches_every_part_of_the_record()
    {
        var plan = AgentPlanReader.Read(AgentFixtures.Bytes("full"));
        plan.Model.Fallbacks.Should().HaveCount(2);
        plan.Limits.MaxActiveTime.Should().Be(TimeSpan.FromMinutes(5));
        plan.Tools.Single().Descriptor.ParallelSafe.Should().BeTrue();
        plan.Mcp.Single().Tools.Should().Equal("search_docs");
        plan.Context.Select(c => c.Kind).Should().Equal("knowledge", "memory");
        plan.Skills.Should().ContainSingle();
        plan.Guardrails.Select(g => g.Stage).Should().Equal("input", "output");
        plan.Sandbox!.CodeExecution.Should().BeTrue();
        plan.Output.Mode.Should().Be("schema");
        plan.Output.Schema!.Value.GetProperty("required").GetArrayLength().Should().Be(2);
        plan.Delegates.Single().PassConversation.Should().BeTrue();
        plan.Handoffs.Single().Agent.Should().EndWith("-p2b3c4d5e6f7a");
        plan.HandoffHistory.Should().Be("KeepAll");
        plan.Compaction!.KeepTurns.Should().Be(8);
        plan.OutputRelease.Should().Be("AfterGuardrails");
        AgentPlanReader.Read(AgentFixtures.Bytes("tools")).Tools[1].Approval.Should().Be(ToolApproval.Always);
    }

    private static IReadOnlyList<PlanError> Errors(Action<JsonObject> change, string fixture = "minimal")
    {
        var node = AgentFixtures.Node(fixture);
        change(node);
        var errors = AgentPlanReader.Validate(AgentFixtures.Bytes(node));
        FluentActions.Invoking(() => AgentPlanReader.Read(AgentFixtures.Bytes(node))).Should().Throw<PlanFormatException>()
            .Which.Errors.Should().BeEquivalentTo(errors);
        return errors;
    }

    [Theory]
    [InlineData("name")]
    [InlineData("instructions")]
    [InlineData("model")]
    [InlineData("plan")]
    public void A_missing_required_part_is_refused_with_its_path(string part) =>
        Errors(n => n.Remove(part)).Should().ContainSingle().Which.Should().Be(new PlanError("$." + part, "is required"));

    [Fact]
    public void A_null_required_part_is_missing() =>
        Errors(n => n["instructions"] = null).Should().ContainSingle(e => e.Path == "$.instructions");

    [Fact]
    public void A_missing_part_deep_in_the_plan_names_its_place() =>
        Errors(n => n["tools"]![1]!["descriptor"]!.AsObject().Remove("parameterSchema"), "tools")
            .Should().ContainSingle().Which.Path.Should().Be("$.tools[1].descriptor.parameterSchema");

    [Fact]
    public void An_unknown_risk_is_refused_with_its_path()
    {
        var error = Errors(n => n["tools"]![0]!["descriptor"]!["risk"] = "Harmless", "tools").Should().ContainSingle().Subject;
        error.Path.Should().Be("$.tools[0].descriptor.risk");
        error.Message.Should().Contain("\"Harmless\"").And.Contain("\"Destructive\"");
    }

    [Theory]
    [InlineData("prism.studio/agent/2", "is prism.studio/agent/2; this Studio reads prism.studio/agent/1")]
    [InlineData("prism.studio/workflow/1", "is prism.studio/workflow/1, not an agent plan")]
    public void A_plan_of_another_schema_is_refused_before_anything_else(string schema, string message) =>
        Errors(n => { n["plan"] = schema; n.Remove("model"); }).Should().ContainSingle().Which.Should().Be(new PlanError("$.plan", message));

    [Fact]
    public void A_wrong_type_a_bad_pattern_and_a_number_out_of_range_are_each_named()
    {
        var errors = Errors(n =>
        {
            n["name"] = "Support Triage";
            n["model"] = new JsonObject { ["target"] = "gpt", ["parameters"] = new JsonObject { ["temperature"] = 3, ["maxOutputTokens"] = 1.5 } };
            n["limits"] = new JsonObject { ["maxSteps"] = "many" };
        });
        errors.Select(e => e.Path).Should().BeEquivalentTo("$.name", "$.model.target", "$.model.parameters.temperature", "$.model.parameters.maxOutputTokens", "$.limits.maxSteps");
        errors.Single(e => e.Path == "$.limits.maxSteps").Message.Should().Be("must be integer; it is a string");
    }

    [Fact]
    public void A_structured_output_needs_its_name_and_schema() =>
        Errors(n => n["output"] = new JsonObject { ["mode"] = "schema" }).Select(e => e.Path).Should().Equal("$.output.name", "$.output.schema");

    [Fact]
    public void Two_tools_of_one_name_are_refused() =>
        Errors(n => n["tools"]![1]!["descriptor"]!["name"] = "lookup_order", "tools").Should().ContainSingle()
            .Which.Path.Should().Be("$.tools[1].descriptor.name");

    [Fact]
    public void A_delegate_or_handoff_is_named_by_its_pinned_name()
    {
        var errors = Errors(n =>
        {
            n["delegates"]![0]!["agent"] = "support--billing";
            n["handoffs"]![0]!["agent"] = "support--human-desk";
        }, "full");
        errors.Select(e => e.Path).Should().Equal("$.delegates[0].agent", "$.handoffs[0].agent");
    }

    [Fact]
    public void Malformed_json_and_a_plan_that_is_not_an_object_are_refused()
    {
        AgentPlanReader.Validate("{ \"plan\": "u8).Should().ContainSingle().Which.Path.Should().Be("$");
        AgentPlanReader.Validate("[]"u8).Should().ContainSingle().Which.Message.Should().Be("must be object; it is an array");
    }

    [Fact]
    public void Members_this_version_does_not_know_are_kept()
    {
        var node = AgentFixtures.Node("minimal");
        node["x-later"] = new JsonObject { ["kept"] = true };
        var plan = AgentPlanReader.Read(AgentFixtures.Bytes(node));
        plan.Extensions.Should().ContainKey("x-later");
        JsonNode.Parse(AgentPlanWriter.Write(plan))!["x-later"]!["kept"]!.GetValue<bool>().Should().BeTrue();
    }

    [Fact]
    public void The_exception_names_the_first_errors_and_counts_the_rest()
    {
        var errors = Enumerable.Range(0, 7).Select(i => new PlanError($"$.p{i}", "is required")).ToList();
        var exception = new PlanFormatException(AgentPlan.Schema, errors);
        exception.Message.Should().Contain("$.p4: is required").And.EndWith("and 2 more").And.NotContain("$.p5");
        exception.Schema.Should().Be(AgentPlan.Schema);
    }

    [Fact]
    public void The_schema_is_published_with_the_package()
    {
        var schema = PlanSchema.Of(AgentPlan.Schema);
        schema.GetProperty("title").GetString().Should().Be(AgentPlan.Schema);
        FluentActions.Invoking(() => PlanSchema.Of("prism.studio/nothing/1")).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void The_validator_follows_only_local_references()
    {
        var schema = JsonElement.Parse("""{ "$ref": "https://elsewhere.example/schema" }""");
        FluentActions.Invoking(() => PlanSchema.Validate(schema, JsonElement.Parse("1"))).Should().Throw<InvalidOperationException>();
        PlanSchema.Validate(JsonElement.Parse("""{ "type": ["string", "null"], "maxLength": 2 }"""), JsonElement.Parse("null")).Should().BeEmpty();
        PlanSchema.Validate(JsonElement.Parse("""{ "type": "boolean" }"""), JsonElement.Parse("true")).Should().BeEmpty();
        PlanSchema.Validate(JsonElement.Parse("""{ "type": "string", "minLength": 3 }"""), JsonElement.Parse("\"ab\"")).Single().Message.Should().Be("must be at least 3 characters");
        PlanSchema.Validate(JsonElement.Parse("""{ "type": "secret" }"""), JsonElement.Parse("1")).Should().ContainSingle();
    }
}

/// <summary>T2.1: an agent's version is the hash of its workspace and its canonical plan (design 04, section 2; STU-DEP-5).</summary>
public sealed class AgentPlanVersionTests
{
    [Fact]
    public void Equal_plans_in_one_workspace_have_one_version()
    {
        var first = AgentPlanReader.Read(AgentFixtures.Bytes("tools"));
        var reordered = AgentFixtures.Node("tools");
        var members = reordered.ToList();
        reordered.Clear();
        foreach (var (key, value) in Enumerable.Reverse(members))
        {
            reordered[key] = value?.DeepClone();
        }

        var second = AgentPlanReader.Read(AgentFixtures.Bytes(reordered));
        var acme = new WorkspaceId("acme");
        AgentPlanVersion.Of(acme, first).Should().Be(AgentPlanVersion.Of(acme, second)).And.HaveLength(64).And.MatchRegex("^[0-9a-f]{64}$");
    }

    [Fact]
    public void The_same_plan_in_two_workspaces_has_two_versions()
    {
        var plan = AgentPlanReader.Read(AgentFixtures.Bytes("minimal"));
        AgentPlanVersion.Of(new WorkspaceId("acme"), plan).Should().NotBe(AgentPlanVersion.Of(new WorkspaceId("globex"), plan));
    }

    [Fact]
    public void A_change_to_the_plan_is_a_new_version()
    {
        var plan = AgentPlanReader.Read(AgentFixtures.Bytes("minimal"));
        var acme = new WorkspaceId("acme");
        AgentPlanVersion.Of(acme, plan).Should().NotBe(AgentPlanVersion.Of(acme, plan with { Instructions = plan.Instructions + " Be kind." }));
    }
}
