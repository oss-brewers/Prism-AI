using System.Collections.Frozen;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Plans;

namespace Prism.Studio.Canvas.Tests.Compilation;

/// <summary>The team compiler (T6.3; L04, section 4): for each pattern, the artefacts and the entry of a three-member team; the limits; nesting.</summary>
public sealed class TeamCompilerTests
{
    private static AgentPlan Agent(string name, string risk = "ReadOnly") =>
        Compiling.Writer with { Name = $"support--{name}", Instructions = $"I am {name}.", Tools = [Compiling.Tool(name, $"do_{name.Replace('-', '_')}", risk)], Limits = new LimitSettings { MaxSteps = 50 } };

    private static ResolvedDesign Design(string slug, AgentPlan plan) =>
        new(slug, CanvasKind.Agent, 1) { Artefacts = [new ArtefactRef(ArtefactKind.Agent, plan.Name, AgentPlanVersion.Of(Compiling.Workspace, plan))], AgentPlan = plan, Description = $"The {slug}." };

    internal static ResolvedReferences References { get; } = Compiling.References with
    {
        Designs = new Dictionary<string, ResolvedDesign>
        {
            ["lead"] = Design("lead", Agent("lead")),
            ["billing"] = Design("billing", Agent("billing", "StateChanging")),
            ["tech"] = Design("tech", Agent("tech")),
            ["legal"] = Design("legal", Agent("legal", "Destructive")),
            ["judge"] = Design("judge", Agent("judge")),
            ["inner-team"] = new("inner-team", CanvasKind.Team, 2)
            {
                Artefacts = [new ArtefactRef(ArtefactKind.Agent, "support--inner-team", new string('c', 64))],
                AgentPlan = Agent("inner-team") with { Name = "support--inner-team" },
            },
            ["flow-team"] = new("flow-team", CanvasKind.Team, 1) { Artefacts = [new ArtefactRef(ArtefactKind.Workflow, "support--flow-team", "1.0.0")] },
        }.ToFrozenDictionary(),
    };

    internal static CompilationResult Compile(string pattern, string nodes, string edges, string extra = "")
    {
        var json = $$"""{"schemaVersion":"2.0","kind":"team","settings":{"pattern":"{{pattern}}"{{extra}}},"nodes":[{{nodes}}],"edges":[{{edges}}]}""";
        var document = CanvasReader.Read(json).Document!;
        return new TeamCompiler().Compile(new CompilationInput
        {
            Workspace = Compiling.Workspace,
            SolutionSlug = "support",
            DesignSlug = "care",
            Document = document,
            DocumentHash = CanvasWriter.Hash(document),
            References = References,
            Nodes = Compiling.Nodes,
            Mode = PublicationMode.Publish,
            VersionNumber = 2,
        });
    }

    private const string Members = """{"id":"m1","type":"member","config":{"design":"billing"}},{"id":"m2","type":"member","config":{"design":"tech"}},{"id":"m3","type":"member","config":{"design":"legal"}}""";

    [Fact]
    public void A_supervisor_team_is_a_copy_of_the_leads_plan_delegating_to_each_connected_member()
    {
        var result = Compile("supervisor", """{"id":"lead","type":"lead","config":{"design":"lead"}},""" + Members,
            """{"from":"lead","to":"m1"},{"from":"lead","to":"m2"},{"from":"lead","to":"m3"}""", ""","limits":{"maxSteps":20,"maxAgents":4,"maxDepth":2}""");

        var entry = result.Entry!.AgentPlan!;
        entry.Name.Should().Be("support--care");
        entry.Instructions.Should().Be("I am lead.");
        entry.Delegates.Select(d => d.Risk).Should().BeEquivalentTo(["StateChanging", "ReadOnly", "Destructive"]);
        entry.Delegates.Should().AllSatisfy(d => ArtefactNames.IsPinned(d.Agent).Should().BeTrue());
        entry.Limits.MaxSteps.Should().Be(20, "the team's lower limit replaces the lead's");
        entry.Limits.MaxAgents.Should().Be(4);
        entry.Limits.MaxDepth.Should().Be(2);
        result.Artefacts.Should().HaveCount(4, "the entry and a pinned copy of each member");
        References.Designs["lead"].AgentPlan!.Delegates.Should().BeEmpty("the lead's own design is unchanged");
    }

    [Fact]
    public void A_handoff_team_copies_each_member_with_its_handoffs_and_the_entry_takes_the_teams_name()
    {
        var result = Compile("handoff", """{"id":"entry","type":"entry","config":{"design":"lead"}},{"id":"m1","type":"member","config":{"design":"billing"}},{"id":"m2","type":"member","config":{"design":"tech"}}""",
            """{"from":"entry","to":"m1"},{"from":"entry","to":"m2"},{"from":"m1","to":"m2"},{"from":"m2","to":"m1"}""", ""","history":"KeepAll" """);

        var entry = result.Entry!.AgentPlan!;
        entry.Name.Should().Be("support--care");
        entry.Handoffs.Should().HaveCount(2);
        entry.HandoffHistory.Should().Be("KeepAll");
        var copies = result.Artefacts.Skip(1).Select(a => a.AgentPlan!).ToList();
        copies.Should().HaveCount(3);
        copies.Should().AllSatisfy(c => ArtefactNames.IsPinned(c.Name).Should().BeTrue());
        copies.Single(c => c.Instructions == "I am billing.").Handoffs.Single().Agent.Should().Be(copies.Single(c => c.Instructions == "I am tech.").Name, "members that hand off in a circle find each other");
        AgentPlanReader.Read(result.Entry.Content.Span).Name.Should().Be("support--care", "the plan reads back");
    }

    [Fact]
    public void A_sequential_team_is_a_flow_that_passes_each_answer_to_the_next()
    {
        var result = Compile("sequential", Members, """{"from":"m1","to":"m2"},{"from":"m2","to":"m3"}""");

        var plan = result.Entry!.FlowPlan!;
        result.Entry.Ref.Should().Be(new ArtefactRef(ArtefactKind.Workflow, "support--care", "2.0.0"));
        plan.Graph.Nodes.Select(n => n.Id).Should().Equal("begin", "m1", "m2", "m3", "result");
        plan.Graph.Nodes.Single(n => n.Id == "m2").Config.GetProperty("prompt").GetString().Should().Be("{{m1.text}}");
        plan.Graph.Nodes.Single(n => n.Id == "m1").Config.GetProperty("agent").GetString().Should().Be("support--billing", "a member is referred to by artefact");
        plan.Graph.Edges.Select(e => (e.From, e.To)).Should().Equal(("begin", "m1"), ("m1", "m2"), ("m2", "m3"), ("m3", "result"));
        FlowPlanReader.Read(result.Entry.Content.Span).Should().NotBeNull();
    }

    [Theory]
    [InlineData("concatenate", "text")]
    [InlineData("first", "variable-aggregator")]
    [InlineData("vote", "list-operations")]
    public void A_concurrent_team_runs_its_members_in_parallel_and_combines_them(string rule, string combine)
    {
        var result = Compile("concurrent", Members + ",{\"id\":\"c\",\"type\":\"combine\",\"config\":{\"rule\":\"" + rule + "\"}}", """{"from":"m1","to":"c"},{"from":"m2","to":"c"},{"from":"m3","to":"c"}""");

        var plan = result.Entry!.FlowPlan!;
        plan.Graph.Nodes.Single(n => n.Id == "members").Body!.Nodes.Select(n => n.Id).Should().Equal("m1", "m2", "m3");
        plan.Graph.Nodes.Single(n => n.Id == "combine").Type.Should().Be(combine);
    }

    [Fact]
    public void A_concurrent_team_may_combine_with_an_agent()
    {
        var result = Compile("concurrent", Members + """,{"id":"c","type":"combine","config":{"design":"judge"}}""", """{"from":"m1","to":"c"}""");

        var node = result.Entry!.FlowPlan!.Graph.Nodes.Single(n => n.Id == "combine");
        node.Type.Should().Be("agent");
        node.Config.GetProperty("agent").GetString().Should().Be("support--judge");
    }

    [Fact]
    public void A_group_team_loops_a_manager_and_its_speakers_up_to_its_turns()
    {
        var byRule = Compile("group", Members + """,{"id":"chair","type":"manager","config":{"rule":"round-robin"}}""", """{"from":"chair","to":"m1"}""", ""","maxTurns":6""");
        var byAgent = Compile("group", Members + """,{"id":"chair","type":"manager","config":{"design":"judge"}}""", """{"from":"chair","to":"m1"}""");

        var loop = byRule.Entry!.FlowPlan!.Graph.Nodes.Single(n => n.Id == "turns");
        loop.Config.GetProperty("maxCount").GetInt32().Should().Be(6);
        loop.Body!.Nodes.Single(n => n.Id == "next").Type.Should().Be("data-operations");
        loop.Body.Nodes.Single(n => n.Id == "speaker").Type.Should().Be("switch");
        loop.Body.Edges.Should().Contain(e => e.From == "speaker" && e.To == "m2" && e.Port == "m2");
        byAgent.Entry!.FlowPlan!.Graph.Nodes.Single(n => n.Id == "turns").Body!.Nodes.Single(n => n.Id == "next").Type.Should().Be("agent");
        byRule.Entry.FlowPlan.Variables.Conversation.Select(v => v.Key).Should().Equal("transcript", "turn");
        loop.Body.Nodes.Single(n => n.Id == "record-m2").Config.GetProperty("assignments")[0].GetProperty("value").GetString().Should().Be("{{m2.text}}");
        byAgent.Entry.FlowPlan.Graph.Nodes.Single(n => n.Id == "turns").Config.GetProperty("until").GetRawText().Should().Contain("{{next.structured.done}}");
    }

    [Fact]
    public void A_supervisor_team_inside_a_supervisor_team_is_delegated_to_by_its_entry_and_a_workflow_team_is_refused()
    {
        var nested = Compile("supervisor", """{"id":"lead","type":"lead","config":{"design":"lead"}},{"id":"inner","type":"member","config":{"design":"inner-team"}}""", """{"from":"lead","to":"inner"}""");
        var workflow = Compile("supervisor", """{"id":"lead","type":"lead","config":{"design":"lead"}},{"id":"wf","type":"member","config":{"design":"flow-team"}}""", """{"from":"lead","to":"wf"}""");

        nested.Entry!.AgentPlan!.Delegates.Single().Agent.Should().StartWith("support--inner-team-p");
        workflow.Findings.Should().ContainSingle(f => f.Code == "CNV-501").Which.Arguments["fix"].Should().Be("use this team in a flow");
        new TeamCompiler().Kind.Should().Be(CanvasKind.Team);
    }
}

/// <summary>One golden team canvas for each pattern (T6.3): each compiles to the artefacts committed beside it, as one canonical array, the entry
/// first; a workflow pattern's plan reads back with the flow plan reader.</summary>
public sealed class TeamGoldenTests
{
    private static readonly string Folder = Validation.ValidatorParityTests.Source("tests", "fixtures", "canvases");

    private static AgentPlan Agent(string slug, string risk = "ReadOnly") =>
        Compiling.Writer with { Name = $"support--{slug}", Instructions = $"I am the {slug}.", Tools = [Compiling.Tool(slug, $"do_{slug.Replace('-', '_')}", risk)] };

    private static ResolvedDesign Design(string slug, string risk = "ReadOnly", CanvasKind kind = CanvasKind.Agent)
    {
        var plan = Agent(slug, risk);
        return new(slug, kind, 1) { Artefacts = [new ArtefactRef(ArtefactKind.Agent, plan.Name, AgentPlanVersion.Of(Compiling.Workspace, plan))], AgentPlan = plan, Description = $"The {slug}." };
    }

    private static ResolvedReferences References { get; } = Compiling.References with
    {
        Designs = new[]
        {
            Design("triage-agent"), Design("billing-agent", "StateChanging"), Design("tech-team", kind: CanvasKind.Team), Design("legal-agent", "Destructive"),
            Design("reception-agent"), Design("sales-agent"), Design("support-agent", "StateChanging"), Design("critic-agent"), Design("author-agent"),
            Design("drafter-agent"), Design("reviewer-agent"), Design("editor-agent"),
        }.ToFrozenDictionary(d => d.Slug, StringComparer.Ordinal),
    };

    public static TheoryData<string> Teams => [.. Directory.GetFiles(Folder, "team-*.json")
        .Select(Path.GetFileName).Where(n => !n!.Contains(".canonical.", StringComparison.Ordinal) && !n.Contains(".plan.", StringComparison.Ordinal))
        .Select(n => n![..^".json".Length]).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Teams))]
    public void A_golden_team_canvas_compiles_to_its_committed_artefacts(string name)
    {
        var document = CanvasReader.Read(File.ReadAllText(Path.Combine(Folder, name + ".json"))).Document!;
        var result = new TeamCompiler().Compile(new CompilationInput
        {
            Workspace = Compiling.Workspace,
            SolutionSlug = "support",
            DesignSlug = name,
            Document = document,
            DocumentHash = CanvasWriter.Hash(document),
            References = References,
            Nodes = Compiling.Nodes,
            Mode = PublicationMode.Publish,
            VersionNumber = 1,
        });
        result.HasErrors.Should().BeFalse(string.Join("; ", result.Findings.Select(f => f.Code)));

        var all = new System.Text.Json.Nodes.JsonArray([.. result.Artefacts.Select(a => System.Text.Json.Nodes.JsonNode.Parse(a.Content.Span))]);
        var bytes = Canonical.Bytes(all);
        var path = Path.Combine(Folder, name + ".plan.json");
        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_UPDATE_GOLDEN") == "1")
        {
            File.WriteAllBytes(path, bytes);
        }

        bytes.Should().Equal(File.ReadAllBytes(path));
        foreach (var artefact in result.Artefacts)
        {
            if (artefact.Ref.Kind == ArtefactKind.Workflow)
            {
                FlowPlanWriter.Write(FlowPlanReader.Read(artefact.Content.Span)).Should().Equal(artefact.Content.ToArray(), "a generated flow reads back as a drawn one");
            }
            else
            {
                AgentPlanWriter.Write(AgentPlanReader.Read(artefact.Content.Span)).Should().Equal(artefact.Content.ToArray());
            }
        }
    }
}
