using System.Globalization;
using System.Text.Json;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Nodes;
using Prism.Studio.Plans;

namespace Prism.Studio.Canvas.Compilation;

/// <summary>A model target as Prism Gateway reads it, from what a field holds: <c>connection/model</c>, <c>route:name</c> or <c>default:kind</c>.</summary>
public static class ModelTargets
{
    /// <summary>The target a field's value names, or null when it names none: a string (<c>default</c>, a route's name, or a target as
    /// written) or an object with <c>route</c>, <c>target</c> or <c>default</c>.</summary>
    public static string? Of(JsonElement value, string kind = "chat")
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString()!;
            return text.Length == 0 ? null
                : text == "default" ? $"default:{kind}"
                : text.Contains('/', StringComparison.Ordinal) || text.StartsWith("route:", StringComparison.Ordinal) || text.StartsWith("default:", StringComparison.Ordinal) ? text
                : $"route:{text}";
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            if (value.TryGetProperty("route", out var route) && route.ValueKind == JsonValueKind.String)
            {
                return $"route:{route.GetString()}";
            }

            if (value.TryGetProperty("target", out var target) && target.ValueKind == JsonValueKind.String)
            {
                return target.GetString();
            }

            if (value.TryGetProperty("default", out var defaults) && defaults.ValueKind == JsonValueKind.String)
            {
                return $"default:{defaults.GetString()}";
            }
        }

        return null;
    }
}

/// <summary>A delegate's risk (L04, section 3.1), which Prism-Agents cannot derive for an agent a source supplies: the highest of its tools',
/// its MCP tools', StateChanging for code or a memory it writes, its delegates' and its handoffs'. Memoised by artefact version.</summary>
public static class DelegateRisk
{
    /// <summary>The risks in order.</summary>
    public static IReadOnlyList<string> Order { get; } = ["ReadOnly", "StateChanging", "Destructive"];

    /// <summary>A plan's risk.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="servers">The MCP servers, for their tools' risks.</param>
    /// <param name="handoffs">The plan of a handoff target by its artefact name, when it is known.</param>
    /// <param name="memo">Risks already computed, by artefact version.</param>
    /// <param name="version">The plan's artefact version, for the memo.</param>
    public static string Of(AgentPlan plan, IReadOnlyDictionary<string, ResolvedMcpServer> servers, Func<string, AgentPlan?>? handoffs = null,
        IDictionary<string, string>? memo = null, string? version = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(servers);
        if (version is not null && memo is not null && memo.TryGetValue(version, out var known))
        {
            return known;
        }

        var risk = 0;
        foreach (var tool in plan.Tools)
        {
            risk = Math.Max(risk, Rank(tool.Descriptor.Risk));
        }

        foreach (var mcp in plan.Mcp)
        {
            if (servers.TryGetValue(mcp.Server, out var server))
            {
                var selected = mcp.Tools.Count > 0 ? mcp.Tools : [.. server.Tools.Keys];
                foreach (var name in selected)
                {
                    risk = Math.Max(risk, server.Tools.TryGetValue(name, out var r) ? Rank(r) : 0);
                }
            }
        }

        if (plan.Sandbox is { CodeExecution: true })
        {
            risk = Math.Max(risk, 1);
        }

        if (plan.Context.Any(c => c.Kind == "memory" && c.Access != "read"))
        {
            risk = Math.Max(risk, 1);
        }

        foreach (var delegated in plan.Delegates)
        {
            risk = Math.Max(risk, Rank(delegated.Risk));
        }

        foreach (var handoff in plan.Handoffs)
        {
            if (handoffs?.Invoke(handoff.Agent) is { } target)
            {
                risk = Math.Max(risk, Rank(Of(target, servers, handoffs, memo, handoff.Version)));
            }
        }

        var result = Order[risk];
        if (version is not null && memo is not null)
        {
            memo[version] = result;
        }

        return result;
    }

    /// <summary>The rank of a risk: 0 read-only, 1 state-changing, 2 destructive; an unknown risk counts as destructive.</summary>
    public static int Rank(string risk) => Order.ToList().FindIndex(r => string.Equals(r, risk, StringComparison.OrdinalIgnoreCase)) is var i and >= 0 ? i : 2;
}

/// <summary>The agent compiler (T6.1; L04, section 3): one agent plan from a document of kind agent, in seven steps, and for each delegate and
/// handoff the target's plan again under its pinned name, as an artefact of this version.</summary>
public sealed class AgentCompiler : IDesignCompiler
{
    /// <inheritdoc />
    public CanvasKind Kind => CanvasKind.Agent;

    /// <inheritdoc />
    public CompilationResult Compile(CompilationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var findings = new List<Finding>();
        var pinned = new List<CompiledArtefact>();
        var plan = Plan(input, ArtefactNames.For(input.SolutionSlug, input.DesignSlug), findings, pinned);
        var version = AgentPlanVersion.Of(input.Workspace, plan);
        var entry = new CompiledArtefact(new ArtefactRef(ArtefactKind.Agent, plan.Name, version), AgentPlan.Schema, AgentPlanWriter.Write(plan)) { AgentPlan = plan };
        return new CompilationResult([entry, .. pinned.DistinctBy(p => p.Ref)], findings);
    }

    /// <summary>The plan of an agent document under a name; the pinned copies of its targets are added to <paramref name="pinned"/>.</summary>
    internal static AgentPlan Plan(CompilationInput input, string name, List<Finding> findings, List<CompiledArtefact> pinned)
    {
        var document = input.Document;
        var references = input.References;
        var hub = document.Nodes.FirstOrDefault(n => input.Nodes.Find(n.Type, CanvasKind.Agent)?.Role == NodeRole.Hub)
                  ?? throw new InvalidOperationException("A validated agent document has its agent node.");
        var config = hub.Config;

        // Steps 1 and 2: the hub, and a catalogue prompt before its own instructions.
        var instructions = Text(config, "instructions") ?? string.Empty;
        if (Text(config, "prompt") is { Length: > 0 } promptSlug)
        {
            var prompt = Require(references.Prompts, promptSlug, "prompt");
            instructions = instructions.Length == 0 ? prompt.Text : $"{prompt.Text}\n\n{instructions}";
        }

        var plan = new AgentPlan
        {
            Name = name,
            Instructions = instructions,
            Model = Model(config),
            Limits = Limits(config),
            Output = Output(config),
            Compaction = Compaction(config),
        };

        // Step 3: each attachment, in the order of node ids.
        var tools = new List<ToolPlan>();
        var mcp = new List<McpPlan>();
        var context = new List<ContextBindingPlan>();
        var skills = new List<SkillPlan>();
        var guardrails = new List<GuardrailPlan>();
        var delegates = new List<DelegatePlan>();
        var handoffs = new List<HandoffPlan>();
        SandboxPlan? sandbox = null;
        var memo = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in document.Nodes.Where(n => n != hub).OrderBy(n => n.Id, StringComparer.Ordinal))
        {
            var c = node.Config;
            switch (node.Type)
            {
                case "tool":
                    tools.Add(Tool(Require(references.Tools, Text(c, "tool"), "tool"), c));
                    break;
                case "mcp-server":
                    var server = Require(references.McpServers, Text(c, "server"), "MCP server");
                    mcp.Add(new McpPlan(server.Slug, server.AcceptedHash) { Tools = Strings(c, "tools") is { Count: > 0 } chosen ? chosen : [.. server.Tools.Keys.Order(StringComparer.Ordinal)] });
                    break;
                case "knowledge":
                    var layer = Require(references.ContextLayers, Text(c, "layer"), "context layer");
                    context.Add(new ContextBindingPlan("knowledge", layer.Binding)
                    {
                        Retrieval = layer.Retrieval,
                        Datasets = layer.Datasets,
                        Mode = Text(c, "mode") ?? "provider",
                        OnFailure = Text(c, "onFailure") ?? "continue",
                    });
                    break;
                case "memory":
                    var memoryLayer = Require(references.ContextLayers, Text(c, "layer"), "context layer");
                    context.Add(new ContextBindingPlan("memory", memoryLayer.Binding)
                    {
                        Memory = Text(c, "memory") ?? (memoryLayer.Memories.Count > 0 ? memoryLayer.Memories[0] : memoryLayer.Slug),
                        Access = Text(c, "access") ?? "read",
                    });
                    break;
                case "skill":
                    skills.Add(Require(references.Skills, Text(c, "skill"), "skill"));
                    break;
                case "guardrail":
                    var guardrail = Require(references.Guardrails, Text(c, "guardrail"), "guardrail");
                    guardrails.Add(guardrail with { Stage = Text(c, "stage") ?? guardrail.Stage, OnFinding = Text(c, "action") ?? guardrail.OnFinding });
                    break;
                case "sandbox":
                    sandbox = Require(references.Sandboxes, Text(c, "profile"), "sandbox profile") with { CodeExecution = Bool(c, "runCode") ?? true };
                    break;
                case "delegate":
                case "handoff":
                    var target = Require(references.Designs, Text(c, "design"), "design");
                    if (target.AgentPlan is not { } targetPlan || target.Entry.Kind != ArtefactKind.Agent)
                    {
                        findings.Add(Found("CNV-501", node.Id, ("design", target.Slug), ("fix", "use this team in a flow")));
                        break;
                    }

                    var copy = targetPlan with { Name = ArtefactNames.Pinned(target.Entry.Name, target.Entry.Version) };
                    var copyVersion = AgentPlanVersion.Of(input.Workspace, copy);
                    pinned.Add(new CompiledArtefact(new ArtefactRef(ArtefactKind.Agent, copy.Name, copyVersion), AgentPlan.Schema, AgentPlanWriter.Write(copy)) { AgentPlan = copy });
                    var description = Text(c, "description") is { Length: > 0 } d ? d : target.Description ?? target.Slug;
                    if (node.Type == "delegate")
                    {
                        var risk = DelegateRisk.Of(targetPlan, references.McpServers, Lookup(references), memo, target.Entry.Version);
                        delegates.Add(new DelegatePlan(copy.Name, copyVersion, description, risk)
                        {
                            PassConversation = Bool(c, "shareConversation") ?? false,
                            FailureEndsRun = Bool(c, "failureEndsRun") ?? false,
                        });
                    }
                    else
                    {
                        handoffs.Add(new HandoffPlan(copy.Name, copyVersion, description));
                    }

                    break;
            }
        }

        // Step 4: the workspace's required guardrails that the agent does not have with the same id and stage.
        foreach (var required in references.RequiredGuardrails)
        {
            if (!guardrails.Any(g => g.Id == required.Id && g.Stage == required.Stage))
            {
                guardrails.Add(required);
            }
        }

        // Step 5: every list by its key, so that the plan does not depend on drawing order.
        plan = plan with
        {
            Tools = [.. tools.OrderBy(t => t.Ref, StringComparer.Ordinal)],
            Mcp = [.. mcp.OrderBy(m => m.Server, StringComparer.Ordinal)],
            Context = [.. context.OrderBy(c => c.Kind, StringComparer.Ordinal).ThenBy(c => c.Binding, StringComparer.Ordinal).ThenBy(c => c.Memory, StringComparer.Ordinal)],
            Skills = [.. skills.OrderBy(s => s.Name, StringComparer.Ordinal)],
            Guardrails = [.. guardrails.OrderBy(g => g.Id, StringComparer.Ordinal).ThenBy(g => g.Stage, StringComparer.Ordinal)],
            Delegates = [.. delegates.OrderBy(d => d.Agent, StringComparer.Ordinal)],
            Handoffs = [.. handoffs.OrderBy(h => h.Agent, StringComparer.Ordinal)],
            Sandbox = sandbox,
        };

        // Step 6: what only the whole plan shows.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var modelName in plan.Tools.Select(t => t.Descriptor.Name).Concat(plan.Mcp.SelectMany(m => m.Tools)).Concat(plan.Delegates.Select(d => $"delegate_to_{d.Agent}")))
        {
            if (!seen.Add(modelName))
            {
                findings.Add(Found("CNV-505", hub.Id, ("name", modelName)));
            }
        }

        foreach (var skill in plan.Skills.Where(s => references.SkillsWithScripts.Contains(s.Name)))
        {
            if (plan.Sandbox is null)
            {
                findings.Add(Found("CNV-507", hub.Id, ("skill", skill.Name)));
            }
        }

        // Step 7: the name was given.
        return plan;
    }

    // A handoff target's plan by the name a plan gives it: a design's entry name, or the pinned name of its copy.
    private static Func<string, AgentPlan?> Lookup(ResolvedReferences references)
    {
        var byName = new Dictionary<string, AgentPlan>(StringComparer.Ordinal);
        foreach (var design in references.Designs.Values.Where(d => d.AgentPlan is not null && d.Entry.Kind == ArtefactKind.Agent))
        {
            byName.TryAdd(design.Entry.Name, design.AgentPlan!);
            byName.TryAdd(ArtefactNames.Pinned(design.Entry.Name, design.Entry.Version), design.AgentPlan!);
        }

        return name => byName.GetValueOrDefault(name);
    }

    private static ToolPlan Tool(ToolPlan tool, JsonElement c)
    {
        var descriptor = tool.Descriptor;
        if (Int(c, "timeoutSeconds") is { } timeout && timeout < descriptor.TimeoutSeconds)
        {
            descriptor = descriptor with { TimeoutSeconds = timeout };
        }

        if (Int(c, "maxResultBytes") is { } bytes && bytes < descriptor.MaxResultBytes)
        {
            descriptor = descriptor with { MaxResultBytes = bytes };
        }

        return tool with
        {
            Descriptor = descriptor,
            Approval = Text(c, "approval") == "always" ? ToolApproval.Always : tool.Approval,
            Credential = Text(c, "credential") ?? tool.Credential,
        };
    }

    private static ModelPlan Model(JsonElement config)
    {
        var target = config.TryGetProperty("model", out var m) ? ModelTargets.Of(m) : null;
        var fallbacks = config.TryGetProperty("fallbacks", out var f) && f.ValueKind == JsonValueKind.Array
            ? f.EnumerateArray().Select(v => ModelTargets.Of(v)).OfType<string>().ToList()
            : [];
        var parameters = new ModelParametersPlan();
        if (config.TryGetProperty("parameters", out var p) && p.ValueKind == JsonValueKind.Object)
        {
            parameters = new ModelParametersPlan
            {
                Temperature = Double(p, "temperature"),
                TopP = Double(p, "topP"),
                PresencePenalty = Double(p, "presencePenalty"),
                FrequencyPenalty = Double(p, "frequencyPenalty"),
                MaxOutputTokens = Int(p, "maxOutputTokens"),
                ReasoningEffort = Text(p, "reasoningEffort"),
            };
        }

        return new ModelPlan(target ?? "default:chat") { Fallbacks = fallbacks, Parameters = parameters };
    }

    private static LimitSettings Limits(JsonElement config) =>
        config.TryGetProperty("limits", out var l) && l.ValueKind == JsonValueKind.Object
            ? new LimitSettings
            {
                MaxSteps = Int(l, "maxSteps"),
                MaxTokens = Int(l, "maxTokens"),
                MaxCost = l.TryGetProperty("maxCost", out var cost) && cost.ValueKind == JsonValueKind.Number ? cost.GetDecimal() : null,
                MaxActiveTime = Text(l, "maxActiveTime") is { } time && TimeSpan.TryParse(time, CultureInfo.InvariantCulture, out var span) ? span : null,
                MaxDepth = Int(l, "maxDepth"),
                MaxAgents = Int(l, "maxAgents"),
            }
            : new LimitSettings();

    private static OutputPlan Output(JsonElement config) =>
        config.TryGetProperty("output", out var o) && o.ValueKind == JsonValueKind.Object && Text(o, "mode") == "schema" && o.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.Object
            ? new OutputPlan("schema") { Schema = schema.Clone(), Name = Text(o, "name") ?? "output" }
            : OutputPlan.Text;

    private static CompactionPlan? Compaction(JsonElement config) =>
        config.TryGetProperty("compaction", out var c) && c.ValueKind == JsonValueKind.Object && Text(c, "strategy") is { } strategy && strategy != "none"
            ? new CompactionPlan(strategy) { KeepTurns = Int(c, "window") ?? 12 }
            : null;

    internal static T Require<T>(IReadOnlyDictionary<string, T> values, string? slug, string kind) =>
        slug is not null && values.TryGetValue(slug, out var value)
            ? value
            : throw new InvalidOperationException($"The resolver did not give the {kind} '{slug}': a validated, resolved document names only what it gives.");

    internal static string? Text(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static bool? Bool(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    internal static int? Int(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static double? Double(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static List<string> Strings(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? [.. v.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!).Order(StringComparer.Ordinal)]
            : [];

    internal static Finding Found(string code, string? nodeId, params (string Key, string Value)[] arguments)
    {
        var rule = RuleCatalogue.Find(code)!;
        return new Finding(code, rule.Severity, nodeId, nodeId is null ? string.Empty : "/nodes", rule.MessageKey)
        {
            Arguments = arguments.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal),
            FixKey = rule.FixKey,
        };
    }
}
