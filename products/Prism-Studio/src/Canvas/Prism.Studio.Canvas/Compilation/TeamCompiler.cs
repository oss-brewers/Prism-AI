using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Nodes;
using Prism.Studio.Plans;

namespace Prism.Studio.Canvas.Compilation;

/// <summary>A small API over the flow plan's records (T6.3), so that a generated flow and a drawn one are the same data.</summary>
internal sealed class FlowPlanBuilder(string name, string version, string documentHash, FlowMode mode)
{
    private readonly List<FlowPlanNode> _nodes = [];
    private readonly List<CanvasEdge> _edges = [];

    public LimitSettings Limits { get; set; } = FlowCompiler.Defaults;

    public CanvasVariables Variables { get; set; } = new();

    public FlowPlanBuilder Node(string id, string type, object config, IReadOnlyList<ResolvedRef>? references = null, FlowPlanGraph? body = null)
    {
        _nodes.Add(new FlowPlanNode(id, type, "1") { Config = JsonSerializer.SerializeToElement(config), References = references ?? [], Body = body });
        return this;
    }

    public FlowPlanBuilder Edge(string from, string to, string? port = null)
    {
        _edges.Add(new CanvasEdge(from, to) { Port = port });
        return this;
    }

    public FlowPlan Build() => new()
    {
        Name = name,
        Version = version,
        DocumentHash = documentHash,
        Mode = mode,
        Limits = Limits,
        Variables = Variables,
        Graph = new FlowPlanGraph(
            [.. _nodes.OrderBy(n => n.Id, StringComparer.Ordinal)],
            [.. _edges.OrderBy(e => e.From, StringComparer.Ordinal).ThenBy(e => e.SourcePort, StringComparer.Ordinal).ThenBy(e => e.To, StringComparer.Ordinal)]),
    };

    public static FlowPlanGraph Body(IEnumerable<FlowPlanNode> nodes, IEnumerable<CanvasEdge> edges) =>
        new([.. nodes.OrderBy(n => n.Id, StringComparer.Ordinal)], [.. edges.OrderBy(e => e.From, StringComparer.Ordinal).ThenBy(e => e.To, StringComparer.Ordinal)]);
}

/// <summary>The team compiler (T6.3; L04, section 4; design 03, section 5), by <c>settings.pattern</c>: a supervisor and a handoff team compile
/// to agent plans, which run at once; a sequential, concurrent and group team to a flow plan whose members are referred to by artefact.</summary>
public sealed class TeamCompiler : IDesignCompiler
{
    /// <inheritdoc />
    public CanvasKind Kind => CanvasKind.Team;

    /// <inheritdoc />
    public CompilationResult Compile(CompilationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var settings = input.Document.Settings;
        var pattern = AgentCompiler.Text(settings, "pattern") ?? throw new InvalidOperationException("A validated team has its pattern.");
        var findings = new List<Finding>();
        var artefacts = pattern switch
        {
            "supervisor" => Supervisor(input, findings),
            "handoff" => Handoff(input, findings),
            "sequential" => Flow(input, Sequential(input)),
            "concurrent" => Flow(input, Concurrent(input)),
            "group" => Flow(input, Group(input)),
            _ => throw new InvalidOperationException($"The pattern '{pattern}' is not one a team has."),
        };
        return new CompilationResult([.. artefacts.DistinctBy(a => a.Ref)], findings);
    }

    // A member node's design, which must have compiled to an agent where the pattern runs agents.
    private static ResolvedDesign Member(CompilationInput input, CanvasNode node) =>
        AgentCompiler.Require(input.References.Designs, AgentCompiler.Text(node.Config, "design"), "design");

    private static string? RoleOf(CompilationInput input, CanvasNode node) => input.Nodes.Find(node.Type, CanvasKind.Team)?.UiHints.GetValueOrDefault("teamRole");

    private static IEnumerable<CanvasNode> Successors(CanvasDocument document, string id) =>
        document.Edges.Where(e => e.From == id).Select(e => document.Nodes.First(n => n.Id == e.To)).OrderBy(n => n.Id, StringComparer.Ordinal);

    private static List<CompiledArtefact> Supervisor(CompilationInput input, List<Finding> findings)
    {
        var document = input.Document;
        var leadNode = document.Nodes.First(n => RoleOf(input, n) == "lead");
        var lead = Member(input, leadNode);
        if (lead.AgentPlan is not { } leadPlan)
        {
            findings.Add(AgentCompiler.Found("CNV-501", leadNode.Id, ("design", lead.Slug), ("fix", "the lead of a supervisor team is an agent")));
            return [];
        }

        var artefacts = new List<CompiledArtefact>();
        var memo = new Dictionary<string, string>(StringComparer.Ordinal);
        var delegates = new List<DelegatePlan>(leadPlan.Delegates);
        foreach (var memberNode in Successors(document, leadNode.Id))
        {
            var member = Member(input, memberNode);
            if (member.AgentPlan is not { } memberPlan || member.Entry.Kind != ArtefactKind.Agent)
            {
                findings.Add(AgentCompiler.Found("CNV-501", memberNode.Id, ("design", member.Slug), ("fix", "use this team in a flow")));
                continue;
            }

            var copy = memberPlan with { Name = ArtefactNames.Pinned(member.Entry.Name, member.Entry.Version) };
            var copyVersion = AgentPlanVersion.Of(input.Workspace, copy);
            artefacts.Add(Artefact(input, copy, copyVersion));
            delegates.Add(new DelegatePlan(copy.Name, copyVersion, member.Description ?? member.Slug, DelegateRisk.Of(memberPlan, input.References.McpServers, null, memo, member.Entry.Version)));
        }

        var plan = leadPlan with
        {
            Name = ArtefactNames.For(input.SolutionSlug, input.DesignSlug),
            Delegates = [.. delegates.OrderBy(d => d.Agent, StringComparer.Ordinal)],
            Limits = Lower(leadPlan.Limits, TeamLimits(input.Document.Settings)),
        };
        return [Artefact(input, plan, AgentPlanVersion.Of(input.Workspace, plan)), .. artefacts];
    }

    private static List<CompiledArtefact> Handoff(CompilationInput input, List<Finding> findings)
    {
        var document = input.Document;
        var members = document.Nodes.Where(n => RoleOf(input, n) is "entry" or "member").OrderBy(n => n.Id, StringComparer.Ordinal).ToList();
        var resolved = new Dictionary<string, ResolvedDesign>(StringComparer.Ordinal);
        foreach (var node in members)
        {
            var member = Member(input, node);
            if (member.AgentPlan is null || member.Entry.Kind != ArtefactKind.Agent)
            {
                findings.Add(AgentCompiler.Found("CNV-501", node.Id, ("design", member.Slug), ("fix", "a member of a handoff team is an agent")));
                return [];
            }

            resolved[node.Id] = member;
        }

        // Each member's copy is named by the team, the node and the member's own version: the names do not depend on one another, so members
        // that hand off to each other in a circle have names, and the runtime finds each by its pinned name (L05, section 3.3).
        string CopyName(string nodeId) => ArtefactNames.Pinned(ArtefactNames.Inline(input.SolutionSlug, input.DesignSlug, nodeId), resolved[nodeId].Entry.Version);
        var history = AgentCompiler.Text(input.Document.Settings, "history") ?? "DropHandoffCalls";
        var artefacts = new List<CompiledArtefact>();
        CompiledArtefact? entry = null;
        foreach (var node in members)
        {
            var member = resolved[node.Id];
            var handoffs = Successors(document, node.Id).Where(t => resolved.ContainsKey(t.Id))
                .Select(t => new HandoffPlan(CopyName(t.Id), resolved[t.Id].Entry.Version, resolved[t.Id].Description ?? resolved[t.Id].Slug))
                .ToList();
            var copy = member.AgentPlan! with { Name = CopyName(node.Id), Handoffs = handoffs, HandoffHistory = history };
            artefacts.Add(Artefact(input, copy, AgentPlanVersion.Of(input.Workspace, copy)));
            if (RoleOf(input, node) == "entry")
            {
                var head = copy with { Name = ArtefactNames.For(input.SolutionSlug, input.DesignSlug), Limits = Lower(copy.Limits, TeamLimits(input.Document.Settings)) };
                entry = Artefact(input, head, AgentPlanVersion.Of(input.Workspace, head));
            }
        }

        return entry is null ? artefacts : [entry, .. artefacts];
    }

    private static FlowPlan Sequential(CompilationInput input)
    {
        var document = input.Document;
        var builder = Builder(input);
        var members = Chain(document, input);
        builder.Node("begin", "begin", new { mode = "task" });
        var previous = "begin";
        var prompt = "{{sys.query}}";
        foreach (var node in members)
        {
            var member = Member(input, node);
            builder.Node(node.Id, "agent", AgentConfig(member, prompt), [Ref(member)]).Edge(previous, node.Id);
            prompt = $"{{{{{node.Id}.text}}}}";
            previous = node.Id;
        }

        builder.Node("result", "message", new { text = members.Count > 0 ? $"{{{{{members[^1].Id}.text}}}}" : "{{sys.query}}" }).Edge(previous, "result");
        return builder.Build();
    }

    private static FlowPlan Concurrent(CompilationInput input)
    {
        var document = input.Document;
        var builder = Builder(input);
        var members = document.Nodes.Where(n => RoleOf(input, n) == "member").OrderBy(n => n.Id, StringComparer.Ordinal).ToList();
        var combine = document.Nodes.FirstOrDefault(n => RoleOf(input, n) == "combine");
        var branches = members.Select(m => new FlowPlanNode(m.Id, "agent", "1") { Config = JsonSerializer.SerializeToElement(AgentConfig(Member(input, m), "{{sys.query}}")), References = [Ref(Member(input, m))] });
        var rule = combine is null ? "concatenate" : AgentCompiler.Text(combine.Config, "rule") ?? "concatenate";
        var judged = combine is not null && AgentCompiler.Text(combine.Config, "design") is { Length: > 0 };

        // The members' outputs are read where they are, inside the Parallel; with the rule first it goes on at the first answer.
        builder.Node("begin", "begin", new { mode = "task" })
            .Node("members", "parallel", new { waitFor = !judged && rule == "first" ? "first" : "all" }, body: FlowPlanBuilder.Body(branches, []))
            .Edge("begin", "members");
        var outputs = string.Join("\n\n", members.Select(m => $"{m.Id}: {{{{{m.Id}.text}}}}"));
        if (judged)
        {
            var judge = Member(input, combine!);
            builder.Node("combine", "agent", AgentConfig(judge, outputs), [Ref(judge)]);
        }
        else
        {
            switch (rule)
            {
                case "first":
                    builder.Node("combine", "variable-aggregator", new { sources = members.Select(m => $"{{{{{m.Id}.text}}}}").ToArray() })
                        .Node("result", "message", new { text = "{{combine.value}}" }).Edge("combine", "result");
                    break;
                case "vote":
                    builder.Node("combine", "list-operations", new { operation = "mode", items = members.Select(m => $"{{{{{m.Id}.text}}}}").ToArray() })
                        .Node("result", "message", new { text = "{{combine.first}}" }).Edge("combine", "result");
                    break;
                default:
                    builder.Node("combine", "text", new { operation = "merge", text = outputs });
                    break;
            }
        }

        builder.Edge("members", "combine");
        return builder.Build();
    }

    // A group's transcript starts with the task.
    private static readonly string[] OpeningTranscript = ["{{sys.query}}"];

    // STU-DEP-9: the group pattern runs as a Studio flow until Prism-Agents has it as a tested orchestration.
    private static FlowPlan Group(CompilationInput input)
    {
        var document = input.Document;
        var builder = Builder(input);
        var maxTurns = AgentCompiler.Int(document.Settings, "maxTurns") ?? 12;
        var members = document.Nodes.Where(n => RoleOf(input, n) == "member").OrderBy(n => n.Id, StringComparer.Ordinal).ToList();
        var manager = document.Nodes.FirstOrDefault(n => RoleOf(input, n) == "manager");
        builder.Variables = new CanvasVariables
        {
            Conversation = [new CanvasVariable("transcript", NodeValueTypes.Array), new CanvasVariable("turn", NodeValueTypes.Number)],
        };

        // The body: the manager names the next speaker (round-robin without one); a switch sends the turn to that member, whose
        // answer is appended to the transcript as the turn is counted. A manager agent answers with the fields speaker and done.
        var body = new List<FlowPlanNode>();
        var edges = new List<CanvasEdge>();
        var managerDesign = manager is not null && AgentCompiler.Text(manager.Config, "design") is { Length: > 0 } ? Member(input, manager) : null;
        var said = managerDesign is null ? "next" : "next.structured";
        body.Add(managerDesign is null
            ? new FlowPlanNode("next", "data-operations", "1") { Config = JsonSerializer.SerializeToElement(new { operation = "round-robin", over = members.Select(m => m.Id).ToArray(), turn = "{{conv.turn}}" }) }
            : new FlowPlanNode("next", "agent", "1")
            {
                Config = JsonSerializer.SerializeToElement(AgentConfig(managerDesign, "{{conv.transcript | json}}")),
                References = [Ref(managerDesign)],
            });
        body.Add(new FlowPlanNode("speaker", "switch", "1")
        {
            Config = JsonSerializer.SerializeToElement(new { cases = members.Select(m => new { name = m.Id, rule = new { left = $"{{{{{said}.speaker}}}}", @operator = "equals", right = m.Id } }).ToArray() }),
        });
        edges.Add(new CanvasEdge("next", "speaker"));
        foreach (var member in members)
        {
            var design = Member(input, member);
            var record = $"record-{member.Id}";
            body.Add(new FlowPlanNode(member.Id, "agent", "1") { Config = JsonSerializer.SerializeToElement(AgentConfig(design, "{{conv.transcript | json}}")), References = [Ref(design)] });
            body.Add(new FlowPlanNode(record, "variable-assigner", "1")
            {
                Config = JsonSerializer.SerializeToElement(new
                {
                    assignments = new object[]
                    {
                        new { variable = "conv.transcript", operation = "append", value = $"{{{{{member.Id}.text}}}}" },
                        new { variable = "conv.turn", operation = "add", value = 1 },
                    },
                }),
            });
            edges.Add(new CanvasEdge("speaker", member.Id) { Port = member.Id });
            edges.Add(new CanvasEdge(member.Id, record));
        }

        builder.Node("begin", "begin", new { mode = "task" })
            .Node("start", "variable-assigner", new { assignments = new object[] { new { variable = "conv.transcript", operation = "set", value = OpeningTranscript }, new { variable = "conv.turn", operation = "set", value = 0 } } })
            .Node("turns", "loop", new { maxCount = maxTurns, until = new { any = new object[] { new { left = $"{{{{{said}.done}}}}", @operator = "equals", right = true }, new { left = "{{conv.turn}}", @operator = "gte", right = maxTurns } } } },
                body: FlowPlanBuilder.Body(body, edges))
            .Node("result", "message", new { text = "{{conv.transcript | last}}" })
            .Edge("begin", "start").Edge("start", "turns").Edge("turns", "result");
        return builder.Build();
    }

    private static List<CanvasNode> Chain(CanvasDocument document, CompilationInput input)
    {
        var members = document.Nodes.Where(n => RoleOf(input, n) == "member").ToList();
        var first = members.FirstOrDefault(m => !document.Edges.Any(e => e.To == m.Id)) ?? members.OrderBy(m => m.Id, StringComparer.Ordinal).FirstOrDefault();
        var chain = new List<CanvasNode>();
        for (var at = first; at is not null && !chain.Contains(at); at = Successors(document, at.Id).FirstOrDefault())
        {
            chain.Add(at);
        }

        return chain;
    }

    private static FlowPlanBuilder Builder(CompilationInput input) =>
        new(ArtefactNames.For(input.SolutionSlug, input.DesignSlug), FlowCompiler.Version(input), input.DocumentHash, FlowMode.Task)
        {
            Limits = Lower(FlowCompiler.Defaults, TeamLimits(input.Document.Settings)),
        };

    private static JsonObject AgentConfig(ResolvedDesign member, string prompt) => new()
    {
        ["agent"] = member.Entry.Name,
        ["agentVersion"] = member.Entry.Version,
        ["prompt"] = prompt,
    };

    private static ResolvedRef Ref(ResolvedDesign member) =>
        new(member.Entry.Kind == ArtefactKind.Agent ? "agent" : "workflow", member.Entry.Name) { Version = member.Entry.Version };

    private static List<CompiledArtefact> Flow(CompilationInput input, FlowPlan plan) =>
        [new CompiledArtefact(new ArtefactRef(ArtefactKind.Workflow, plan.Name, plan.Version), FlowPlan.Schema, FlowPlanWriter.Write(plan)) { FlowPlan = plan }];

    private static CompiledArtefact Artefact(CompilationInput input, AgentPlan plan, string version) =>
        new(new ArtefactRef(ArtefactKind.Agent, plan.Name, version), AgentPlan.Schema, AgentPlanWriter.Write(plan)) { AgentPlan = plan };

    private static LimitSettings TeamLimits(JsonElement settings) =>
        settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("limits", out var l) && l.ValueKind == JsonValueKind.Object
            ? l.Deserialize<LimitSettings>(PlanJson.Options) ?? new LimitSettings()
            : new LimitSettings();

    // The team's limits replace the plan's where they are lower; agents and depth come from the team.
    private static LimitSettings Lower(LimitSettings own, LimitSettings team) => new()
    {
        MaxSteps = Min(own.MaxSteps, team.MaxSteps),
        MaxTokens = Min(own.MaxTokens, team.MaxTokens),
        MaxCost = own.MaxCost is { } a && team.MaxCost is { } b ? Math.Min(a, b) : own.MaxCost ?? team.MaxCost,
        MaxActiveTime = own.MaxActiveTime is { } c && team.MaxActiveTime is { } d ? (c < d ? c : d) : own.MaxActiveTime ?? team.MaxActiveTime,
        MaxDepth = team.MaxDepth ?? own.MaxDepth,
        MaxAgents = team.MaxAgents ?? own.MaxAgents,
    };

    private static T? Min<T>(T? a, T? b)
        where T : struct, IComparable<T> =>
        a is { } x && b is { } y ? (x.CompareTo(y) <= 0 ? x : y) : a ?? b;
}
