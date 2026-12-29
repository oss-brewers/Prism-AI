using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas.References;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Plans;

namespace Prism.Studio.Canvas.Compilation;

/// <summary>The flow compiler (T6.2; L04, section 5): one flow plan from a document of kind flow, in eight steps, and one agent plan for each
/// inline agent. Nothing is left in the plan to look up at run time but models, credentials and artefacts by name and version.</summary>
public sealed class FlowCompiler : IDesignCompiler
{
    /// <summary>The longest a flow runs when its settings say nothing: L01, section 2.1.</summary>
    public static readonly LimitSettings Defaults = new() { MaxSteps = 500, MaxActiveTime = TimeSpan.FromMinutes(30) };

    /// <inheritdoc />
    public CanvasKind Kind => CanvasKind.Flow;

    /// <inheritdoc />
    public CompilationResult Compile(CompilationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var findings = new List<Finding>();
        var inline = new List<CompiledArtefact>();
        var document = input.Document;

        // Step 1: what begin cannot reach is not compiled.
        var begin = document.Nodes.FirstOrDefault(n => n.Type == "begin") ?? throw new InvalidOperationException("A validated flow has its begin node.");
        var reachable = FlowGraph.Of(document.Graph).ReachableFrom(begin.Id);
        var graph = new CanvasGraph([.. document.Nodes.Where(n => reachable.Contains(n.Id))], [.. document.Edges.Where(e => reachable.Contains(e.From) && reachable.Contains(e.To))]);

        var plan = new FlowPlan
        {
            Name = ArtefactNames.For(input.SolutionSlug, input.DesignSlug),
            Version = Version(input),
            DocumentHash = input.DocumentHash,
            Mode = Mode(begin), // Step 2.
            Limits = Limits(document.Settings),
            Variables = document.Variables,
            Graph = Graph(input, graph, findings, inline),
        };

        var entry = new CompiledArtefact(new ArtefactRef(ArtefactKind.Workflow, plan.Name, plan.Version), FlowPlan.Schema, FlowPlanWriter.Write(plan)) { FlowPlan = plan };
        return new CompilationResult([entry, .. inline.DistinctBy(a => a.Ref)], findings);
    }

    /// <summary>Step 8: <c>&lt;number&gt;.0.0</c>, or <c>0.0.0-test.&lt;first 16 of the document hash&gt;</c> for a test.</summary>
    public static string Version(CompilationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.Mode == PublicationMode.Test
            ? $"0.0.0-test.{input.DocumentHash[..16]}"
            : $"{input.VersionNumber ?? throw new InvalidOperationException("A publication has its version number.")}.0.0";
    }

    // Steps 3 to 7, for a graph and, by recursion, its bodies; in canonical order of node ids.
    private static FlowPlanGraph Graph(CompilationInput input, CanvasGraph graph, List<Finding> findings, List<CompiledArtefact> inline)
    {
        var nodes = new List<FlowPlanNode>();
        foreach (var node in graph.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal))
        {
            var (type, config, references) = Resolve(input, node, findings, inline);
            var descriptor = input.Nodes.Find(node.Type, CanvasKind.Flow);
            nodes.Add(new FlowPlanNode(node.Id, type, input.Nodes.Find(type, CanvasKind.Flow)?.TypeVersion ?? descriptor?.TypeVersion ?? "1")
            {
                Config = JsonSerializer.SerializeToElement(config),
                Body = node.Body is { } body ? Graph(input, body, findings, inline) : null,
                References = references,
            });
        }

        var edges = graph.Edges
            .OrderBy(e => e.From, StringComparer.Ordinal).ThenBy(e => e.SourcePort, StringComparer.Ordinal).ThenBy(e => e.To, StringComparer.Ordinal)
            .Select(e => new CanvasEdge(e.From, e.To) { Port = e.Port is CanvasEdge.DefaultPort ? null : e.Port })
            .ToList();
        return new FlowPlanGraph(nodes, edges);
    }

    // Step 3 by the table of L04, section 5; step 4 for an inline agent; step 6 keeps onError where it is.
    private static (string Type, JsonObject Config, IReadOnlyList<ResolvedRef> References) Resolve(CompilationInput input, CanvasNode node, List<Finding> findings, List<CompiledArtefact> inline)
    {
        var config = node.Config.ValueKind == JsonValueKind.Object ? JsonNode.Parse(node.Config.GetRawText())!.AsObject() : [];
        var references = new List<ResolvedRef>();
        var r = input.References;
        switch (node.Type)
        {
            case "agent" when AgentCompiler.Text(node.Config, "design") is { Length: > 0 } slug:
                {
                    var design = AgentCompiler.Require(r.Designs, slug, "design");
                    config.Remove("design");
                    config["agent"] = design.Entry.Name;
                    config["agentVersion"] = design.Entry.Version;
                    references.Add(new ResolvedRef("agent", design.Entry.Name) { Version = design.Entry.Version });
                    return ("agent", config, references);
                }

            case "agent":
                {
                    // An agent set up in the node: compiled alone, under the node's inline name; the node refers to it. Its prompt is the message the
                    // flow sends it, a template, and stays on the node.
                    var hub = new JsonObject();
                    foreach (var key in new[] { "instructions", "model", "fallbacks", "parameters", "limits", "output", "compaction" })
                    {
                        if (config[key] is { } value)
                        {
                            hub[key] = value.DeepClone();
                            config.Remove(key);
                        }
                    }

                    var synthetic = new CanvasDocument { Kind = CanvasKind.Agent, Nodes = [new CanvasNode("agent", "agent") { Config = JsonSerializer.SerializeToElement(hub) }] };
                    var pinned = new List<CompiledArtefact>();
                    var name = ArtefactNames.Inline(input.SolutionSlug, input.DesignSlug, node.Id);
                    var plan = AgentCompiler.Plan(input with { Document = synthetic }, name, findings, pinned);
                    var version = AgentPlanVersion.Of(input.Workspace, plan);
                    inline.Add(new CompiledArtefact(new ArtefactRef(ArtefactKind.Agent, name, version), AgentPlan.Schema, AgentPlanWriter.Write(plan)) { AgentPlan = plan });
                    inline.AddRange(pinned);
                    config["agent"] = name;
                    config["agentVersion"] = version;
                    references.Add(new ResolvedRef("agent", name) { Version = version });
                    return ("agent", config, references);
                }

            case "team":
                {
                    var team = AgentCompiler.Require(r.Designs, AgentCompiler.Text(node.Config, "design"), "design");
                    config.Remove("design");
                    if (team.Entry.Kind == ArtefactKind.Agent)
                    {
                        if (config["question"] is { } question)
                        {
                            config.Remove("question");
                            config["prompt"] = question.DeepClone();
                        }

                        config["agent"] = team.Entry.Name;
                        config["agentVersion"] = team.Entry.Version;
                        references.Add(new ResolvedRef("agent", team.Entry.Name) { Version = team.Entry.Version });
                        return ("agent", config, references);
                    }

                    config["flow"] = team.Entry.Name;
                    config["flowVersion"] = team.Entry.Version;
                    references.Add(new ResolvedRef("workflow", team.Entry.Name) { Version = team.Entry.Version });
                    return ("subflow", config, references);
                }

            case "subflow":
                {
                    var flow = AgentCompiler.Require(r.Designs, AgentCompiler.Text(node.Config, "design"), "design");
                    config.Remove("design");
                    config["flow"] = flow.Entry.Name;
                    config["flowVersion"] = flow.Entry.Version;
                    references.Add(new ResolvedRef("workflow", flow.Entry.Name) { Version = flow.Entry.Version });
                    return ("subflow", config, references);
                }

            case "tool":
                {
                    var tool = AgentCompiler.Require(r.Tools, AgentCompiler.Text(node.Config, "tool"), "tool");
                    var inlined = JsonSerializer.SerializeToElement(tool, PlanJson.Options);
                    config["tool"] = JsonNode.Parse(inlined.GetRawText());
                    references.Add(new ResolvedRef("tool", tool.Ref) { Version = tool.Hash, Inline = inlined });
                    return ("tool", config, references);
                }

            case "code":
                {
                    if (AgentCompiler.Text(node.Config, "profile") is { Length: > 0 } profile)
                    {
                        var sandbox = AgentCompiler.Require(r.Sandboxes, profile, "sandbox profile") with { CodeExecution = true };
                        var inlined = JsonSerializer.SerializeToElement(sandbox, PlanJson.Options);
                        config.Remove("profile");
                        config["sandbox"] = JsonNode.Parse(inlined.GetRawText());
                        references.Add(new ResolvedRef("sandbox", sandbox.Profile) { Version = sandbox.Hash, Inline = inlined });
                    }

                    return ("code", config, references);
                }

            case "retrieval" or "answer":
                {
                    var layer = AgentCompiler.Require(r.ContextLayers, AgentCompiler.Text(node.Config, "layer"), "context layer");
                    config.Remove("layer");
                    config["binding"] = layer.Binding;
                    if (layer.Retrieval is { } retrieval)
                    {
                        config["retrieval"] = retrieval;
                    }

                    // The layer's datasets, which the node retrieves from as the run's principal and which an app's principal scope is made of (T10.6).
                    config["datasets"] = new JsonArray([.. layer.Datasets.Select(d => (JsonNode)d)]);
                    references.Add(new ResolvedRef("context", layer.Binding) { Version = layer.Retrieval });
                    return (node.Type, config, references);
                }

            case "memory-read" or "memory-write":
                {
                    var layer = AgentCompiler.Require(r.ContextLayers, AgentCompiler.Text(node.Config, "memory"), "context layer");
                    config["binding"] = layer.Binding;
                    config["memory"] = layer.Memories.Count > 0 ? layer.Memories[0] : layer.Slug;
                    references.Add(new ResolvedRef("context", layer.Binding));
                    return (node.Type, config, references);
                }

            default:
                // model, categorize (a route stays a route), http-request (a credential stays a name), and every other type: unchanged.
                return (node.Type, config, references);
        }
    }

    private static FlowMode Mode(CanvasNode begin) => AgentCompiler.Text(begin.Config, "mode") switch
    {
        "task" => FlowMode.Task,
        "webhook" => FlowMode.Webhook,
        _ => FlowMode.Conversational,
    };

    private static LimitSettings Limits(JsonElement settings)
    {
        var limits = settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("limits", out var l) && l.ValueKind == JsonValueKind.Object
            ? l.Deserialize<LimitSettings>(PlanJson.Options) ?? new LimitSettings()
            : new LimitSettings();
        return limits with { MaxSteps = limits.MaxSteps ?? Defaults.MaxSteps, MaxActiveTime = limits.MaxActiveTime ?? Defaults.MaxActiveTime };
    }
}
