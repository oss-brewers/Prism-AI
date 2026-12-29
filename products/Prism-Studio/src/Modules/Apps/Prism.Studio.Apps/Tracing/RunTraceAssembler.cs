using System.Globalization;
using System.Text.Json;
using Prism.Studio.Apps.Projection;
using Prism.Studio.Planes;

namespace Prism.Studio.Apps.Tracing;

/// <summary>What the trace of one of Prism-Agents' runs is made from: its events in order, its record, and the same for each child run it started
/// (a team's members, an agent it delegated to), by the child's run identifier.</summary>
/// <param name="Run">The run.</param>
/// <param name="Events">Its stored events, in order.</param>
/// <param name="Record">Its record; null where the component could not give it.</param>
public sealed record AgentRunMaterial(RunId Run, IReadOnlyList<ComponentEvent> Events, AgentRunRecord? Record)
{
    /// <summary>The child runs, by run identifier.</summary>
    public IReadOnlyDictionary<string, AgentRunMaterial> Children { get; init; } = new Dictionary<string, AgentRunMaterial>(StringComparer.Ordinal);
}

/// <summary>
/// Assembles a run's trace (T11.1; L09, section 3.3) from what its components recorded, as a pure function of the events, the records and whether
/// the caller may read content. For a flow, Prism AI Workflow's node events give each node's activations (status, port, duration, usage, retries, a
/// dry run, and input and output summaries); an agent node's child run is read from Prism-Agents and joined under its node, since Prism-Agents' node
/// forwards nothing into the instance. For an agent, Prism-Agents' events give its steps with their model calls, tool calls and guardrail verdicts,
/// its journal the tools' arguments and results and the passages that reached the model with their scores, and its child runs the tree of a team.
/// </summary>
public static class RunTraceAssembler
{
    /// <summary>The child runs an agent's run started, in order: its delegations.</summary>
    public static IReadOnlyList<string> ChildRunsOfAgent(IEnumerable<ComponentEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        return [.. events.Where(e => e.Type == "delegation.started").Select(e => Text(e.Payload, "childRun")).OfType<string>().Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The child runs a flow's agent nodes started, in order.</summary>
    public static IReadOnlyList<string> ChildRunsOfFlow(IEnumerable<ComponentEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        return [.. events.Select(e => AgentNodeRun(e)?.Run).OfType<string>().Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The trace of an agent's run.</summary>
    public static RunTrace Agent(string status, AgentRunMaterial root, bool content)
    {
        ArgumentNullException.ThrowIfNull(root);
        var nodes = new List<(string Agent, TraceActivation Activation)>();
        var step = RunStep(root, content, nodeId: null, nodes);
        var record = root.Record;
        var usage = record is not null
            ? new TraceUsage { InputTokens = record.InputTokens, OutputTokens = record.OutputTokens, Cost = Money(record.Cost), Currency = record.Cost is null ? null : record.Currency }
            : step.Usage;
        return new RunTrace(root.Run.Value, status, "agents")
        {
            Nodes = [.. nodes.GroupBy(n => n.Agent, StringComparer.Ordinal).Select(g => new TraceNode(g.Key, [.. g.Select(n => n.Activation)]))],
            Steps = [step],
            Usage = usage,
            Failure = AgentFailure(root, content, nodeId: record?.Agent),
            DryRun = record?.DryRun ?? root.Events.Any(e => Flag(e.Payload, "dryRun")),
            TraceId = TraceIdOf(record?.TraceParent),
            ContentHidden = !content,
        };
    }

    /// <summary>The trace of a flow's run: the instance's events, and the child runs of its agent nodes by run identifier.</summary>
    public static RunTrace Flow(string status, string runId, IReadOnlyList<ComponentEvent> events, IReadOnlyDictionary<string, AgentRunMaterial> children, bool content)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(children);
        var order = new List<string>();
        var activations = new Dictionary<string, List<Activation>>(StringComparer.Ordinal);
        var open = new Dictionary<string, Activation>(StringComparer.Ordinal);
        var steps = new List<Activation>();
        TraceFailure? failure = null;
        var dryRun = false;
        foreach (var item in events)
        {
            var p = item.Payload;
            var properties = Properties(p);
            switch (item.Type)
            {
                case "workflow.started":
                    dryRun |= p.ValueKind == JsonValueKind.Object && p.TryGetProperty("context", out var context) && Flag(context, "dryRun");
                    break;
                case "custom.node-started" when Text(properties, "NodeId") is { } started:
                    if (!activations.TryGetValue(started, out var list))
                    {
                        activations[started] = list = [];
                        order.Add(started);
                    }

                    var activation = new Activation(started, list.Count + 1) { Step = Number(properties, "Step"), At = item.At };
                    list.Add(activation);
                    steps.Add(activation);
                    open[started] = activation;
                    break;
                case "custom.node-completed" when Text(properties, "NodeId") is { } completed:
                    var done = Current(completed);
                    done.Status = "completed";
                    done.Port = Text(properties, "Port");
                    done.DurationMs = Duration(properties, "Duration");
                    done.Usage = NodeUsage(properties);
                    done.Retries = Number(properties, "Retries") is { } retries and > 0 ? (int)retries : null;
                    done.DryRun = Flag(properties, "DryRun") ? true : null;
                    dryRun |= done.DryRun == true;
                    if (content)
                    {
                        done.Input = Summary(Text(properties, "Inputs"));
                        done.Output = Summary(Text(properties, "Outputs"));
                    }

                    open.Remove(completed);
                    break;
                case "custom.node-failed" when Text(properties, "NodeId") is { } failed:
                    var broken = Current(failed);
                    broken.Code = Text(properties, "Code");
                    broken.Message = content ? Text(properties, "Message") : null;
                    if (Flag(properties, "Handled"))
                    {
                        // The error policy chose a port in its place: the activation completes, on that port, with the next event.
                        broken.Handled = true;
                        break;
                    }

                    broken.Status = "failed";
                    broken.DurationMs = Duration(properties, "Duration");
                    open.Remove(failed);
                    failure ??= new TraceFailure(broken.Code ?? "node.failed", Retryable(broken.Code)) { NodeId = failed, Message = broken.Message };
                    break;
                case "request.pending" when AgentNodeRun(item) is { } delegated:
                    Current(delegated.Node).ChildRunId = delegated.Run;
                    break;
                case "request.pending" when Text(p, "portId") is { } port && (port.StartsWith("input:", StringComparison.Ordinal) || port.StartsWith("approval:", StringComparison.Ordinal)):
                    Current(port[(port.IndexOf(':', StringComparison.Ordinal) + 1)..]).Status = "waiting";
                    break;
                case "approval.requested" when WorkflowEventProjector.NodeOf(Text(p, "executorId")) is { } gate && open.ContainsKey(gate):
                    open[gate].Status = "waiting";
                    break;
                case "approval.decided" or "request.answered":
                    foreach (var waiting in open.Values.Where(a => a.Status == "waiting"))
                    {
                        waiting.Status = "running";
                    }

                    break;
                case "workflow.terminated" when Text(p, "status") is { } ended && ended != "Completed" && ended != "Cancelled":
                    failure ??= new TraceFailure("run.failed", false) { Message = content ? Text(p, "reason") : null };
                    break;
            }
        }

        var nodes = new List<(string Agent, TraceActivation Activation)>();
        var treeSteps = steps.Select(a =>
        {
            var child = a.ChildRunId is { } run ? children.TryGetValue(run, out var material) ? RunStep(material, content, a.NodeId, nodes) : Unread(run, a.NodeId) : null;
            return new TraceStep($"{a.NodeId}#{a.Number.ToString(CultureInfo.InvariantCulture)}", "node", a.NodeId, a.Status)
            {
                NodeId = a.NodeId,
                DurationMs = a.DurationMs,
                Usage = a.Usage,
                Input = a.Input,
                Output = a.Output,
                Code = a.Code,
                DryRun = a.DryRun,
                Steps = child is null ? null : [child],
            };
        }).ToList();

        // A member's failure inside an agent node is the reason the node failed: its code and rule say more than the node's.
        if (failure is { NodeId: { } failedNode } && steps.LastOrDefault(s => s.NodeId == failedNode && s.ChildRunId is not null) is { ChildRunId: { } failedRun }
            && children.TryGetValue(failedRun, out var failedMaterial) && AgentFailure(failedMaterial, content, failedNode) is { } inner)
        {
            failure = inner;
        }

        return new RunTrace(runId, status, "workflow")
        {
            Nodes = [.. order.Select(n => new TraceNode(n, [.. activations[n].Select(a => a.ToActivation())]))],
            Steps = treeSteps,
            Usage = Sum(steps.Select(s => s.Usage)),
            Failure = failure,
            DryRun = dryRun,
            ContentHidden = !content,
        };

        Activation Current(string node)
        {
            if (open.TryGetValue(node, out var current))
            {
                return current;
            }

            // An event of a node whose start the read did not see: an activation of its own, so that nothing is lost.
            if (!activations.TryGetValue(node, out var known))
            {
                activations[node] = known = [];
                order.Add(node);
            }

            var made = new Activation(node, known.Count + 1);
            known.Add(made);
            steps.Add(made);
            open[node] = made;
            return made;
        }
    }

    // One run of Prism-Agents as a step of kind run, with its steps, and each of its delegations as a child run inside the step that made it.
    private static TraceStep RunStep(AgentRunMaterial material, bool content, string? nodeId, List<(string Agent, TraceActivation Activation)> nodes, int depth = 0)
    {
        var record = material.Record;
        var agent = record?.Agent ?? material.Events.Select(e => Text(e.Payload, "agent")).FirstOrDefault(a => a is not null) ?? material.Run.Value;
        var stepsByNumber = new Dictionary<long, Builder>();
        var top = new List<Builder>();
        var tools = new Dictionary<string, Builder>(StringComparer.Ordinal);
        var delegations = new Dictionary<string, Builder>(StringComparer.Ordinal);
        DateTimeOffset? first = null, last = null;
        string? ended = null;
        TraceUsage? endedUsage = null;

        // What happened outside any step: under one step of the run itself.
        Builder Root()
        {
            var r = new Builder($"{material.Run.Value}/run", "node", agent, "running");
            top.Add(r);
            stepsByNumber[-1] = r;
            return r;
        }

        foreach (var item in material.Events)
        {
            first ??= item.At;
            last = item.At;
            var p = item.Payload;
            var number = Number(p, "step");
            Builder Parent() => number is { } n && stepsByNumber.TryGetValue(n, out var s) ? s : stepsByNumber.Count > 0 ? stepsByNumber.Values.Last() : Root();

            switch (item.Type)
            {
                case "step.started":
                    var step = new Builder($"{material.Run.Value}/step/{number ?? stepsByNumber.Count}", "node", $"Step {(number ?? stepsByNumber.Count).ToString(CultureInfo.InvariantCulture)}", "running")
                    {
                        NodeId = agent,
                        At = item.At,
                    };
                    stepsByNumber[number ?? stepsByNumber.Count] = step;
                    top.Add(step);
                    break;
                case "step.completed":
                    var closed = Parent();
                    closed.Status = "completed";
                    closed.Usage = Usage(p);
                    closed.DurationMs = closed.At is { } at ? (long)(item.At - at).TotalMilliseconds : null;
                    break;
                case "model.completed":
                    Parent().Children.Add(new Builder($"{material.Run.Value}/model/{number}/{Parent().Children.Count}", "model", Text(p, "model") ?? "model", "completed")
                    {
                        Usage = Usage(p),
                        DurationMs = Duration(p, "latency"),
                        Attempts = Number(p, "attempts") is { } a and > 1 ? (int)a : null,
                    });
                    break;
                case "tool.started" when Text(p, "callId") is { } call:
                    var tool = new Builder($"{material.Run.Value}/tool/{call}", "tool", Text(p, "tool") ?? "tool", "running") { DryRun = Flag(p, "dryRun") ? true : null };
                    tools[call] = tool;
                    Parent().Children.Add(tool);
                    break;
                case "tool.completed" when Text(p, "callId") is { } call:
                    if (!tools.TryGetValue(call, out var returned))
                    {
                        tools[call] = returned = new Builder($"{material.Run.Value}/tool/{call}", "tool", Text(p, "tool") ?? "tool", "running");
                        Parent().Children.Add(returned);
                    }

                    returned.Status = ToolStatus(Text(p, "outcome"));
                    returned.DurationMs = Duration(p, "duration");
                    returned.Code = Text(p, "errorCode");
                    returned.DryRun = returned.DryRun == true || Text(p, "outcome") is "notExecuted" ? true : null;
                    break;
                case "guardrail.verdict":
                    Parent().Children.Add(new Builder($"{material.Run.Value}/guardrail/{Parent().Children.Count}", "guardrail", Text(p, "guardrail") ?? "guardrail", Text(p, "verdict") ?? "judged")
                    {
                        Stage = Text(p, "stage"),
                    });
                    break;
                case "delegation.started" when Text(p, "childRun") is { } child:
                    var delegated = new Builder($"{child}/delegation", "run", Text(p, "childAgent") ?? child, "running") { RunId = child };
                    delegations[child] = delegated;
                    Parent().Children.Add(delegated);
                    break;
                case "delegation.completed" when Text(p, "childRun") is { } child && delegations.TryGetValue(child, out var back):
                    back.Status = Lower(Text(p, "status")) ?? "completed";
                    back.Code = Text(p, "errorCode");
                    break;
                case "run.completed" or "run.failed" or "run.cancelled":
                    ended = item.Type["run.".Length..];
                    endedUsage = RunUsage(p);
                    break;
                case "run.suspended" when ended is null:
                    ended = "suspended";
                    break;
            }
        }

        // The journal: each tool call's arguments and result for a caller who may read content, and its attempts; the passages by the step that
        // first supplied them.
        foreach (var call in record?.ToolCalls ?? [])
        {
            if (!tools.TryGetValue(call.CallId, out var tool))
            {
                tools[call.CallId] = tool = new Builder($"{material.Run.Value}/tool/{call.CallId}", "tool", call.Tool, ToolState(call.State));
                (stepsByNumber.TryGetValue(call.Step, out var owner) ? owner : stepsByNumber.Values.LastOrDefault() ?? Root()).Children.Add(tool);
            }

            tool.Attempts = call.Attempts > 1 ? call.Attempts : tool.Attempts;
            tool.Code ??= call.ErrorCode;
            if (content)
            {
                tool.Input = call.Arguments;
                tool.Output = call.Result;
            }
        }

        foreach (var group in (record?.Sources ?? []).GroupBy(s => s.Step))
        {
            var owner = stepsByNumber.TryGetValue(group.Key, out var s) ? s : stepsByNumber.Values.LastOrDefault() ?? Root();
            var origin = group.Select(g => g.Origin).FirstOrDefault(o => o is not null);
            owner.Children.Add(new Builder($"{material.Run.Value}/retrieval/{group.Key.ToString(CultureInfo.InvariantCulture)}", "retrieval", origin ?? "retrieval", "completed")
            {
                Passages = [.. group.Select(p => new TracePassage(p.Number, p.DocumentName ?? p.Document, p.Score) { Pages = p.Pages })],
            });
        }

        var status = record is not null ? StatusOf(record.Status) : ended ?? "running";
        var usage = record is not null
            ? new TraceUsage { InputTokens = record.InputTokens, OutputTokens = record.OutputTokens, Cost = Money(record.Cost), Currency = record.Cost is null ? null : record.Currency }
            : endedUsage;
        var duration = record is { StartedAt: { } began, FinishedAt: { } finished } ? (long)(finished - began).TotalMilliseconds
            : first is { } f && last is { } l && ended is not null ? (long)(l - f).TotalMilliseconds : (long?)null;
        nodes.Add((nodeId ?? agent, new TraceActivation(status) { DurationMs = duration, Usage = usage, ChildRunId = nodeId is null && depth == 0 ? null : material.Run.Value }));

        // Each delegation's own run, read with the parent's: its steps beneath it.
        foreach (var (child, builder) in delegations)
        {
            builder.Resolved = material.Children.TryGetValue(child, out var childMaterial) && depth < MaximumDepth
                ? RunStep(childMaterial, content, nodeId: childMaterial.Record?.Agent ?? builder.Name, nodes, depth + 1)
                : null;
        }

        return new TraceStep($"{material.Run.Value}", "run", agent, status)
        {
            NodeId = nodeId,
            RunId = material.Run.Value,
            DurationMs = duration,
            Usage = usage,
            DryRun = record?.DryRun == true ? true : null,
            Steps = [.. top.Select(b => b.Build())],
        };
    }

    /// <summary>How deep a tree of child runs is read.</summary>
    public const int MaximumDepth = 6;

    private static TraceStep Unread(string run, string node) => new($"{run}", "run", node, "unknown") { NodeId = node, RunId = run };

    private static TraceFailure? AgentFailure(AgentRunMaterial material, bool content, string? nodeId)
    {
        if (material.Record?.Error is { } error)
        {
            return new TraceFailure(error.Code, error.Retryable)
            {
                NodeId = nodeId,
                Message = content ? error.Message : null,
                Rule = error.Metadata.GetValueOrDefault("rule"),
                SetIn = error.Metadata.GetValueOrDefault("setting") ?? error.Metadata.GetValueOrDefault("source"),
            };
        }

        var failed = material.Events.LastOrDefault(e => e.Type == "run.failed");
        if (failed is null)
        {
            // A member that failed inside: the run failed because its child did.
            return material.Children.Values.Select(c => AgentFailure(c, content, c.Record?.Agent)).FirstOrDefault(f => f is not null);
        }

        var e = failed.Payload.ValueKind == JsonValueKind.Object && failed.Payload.TryGetProperty("error", out var found) && found.ValueKind == JsonValueKind.Object ? found : default;
        var metadata = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("metadata", out var m) && m.ValueKind == JsonValueKind.Object ? m : default;
        return new TraceFailure(Text(e, "code") ?? "run.failed", Flag(e, "retryable"))
        {
            NodeId = nodeId,
            Message = content ? Text(e, "message") : null,
            Rule = Text(metadata, "rule"),
            SetIn = Text(metadata, "setting") ?? Text(metadata, "source"),
        };
    }

    // A flow's node failure can succeed when run again unless the code says the input or the design is wrong.
    private static bool Retryable(string? code) => code is not null && (code.Contains("transient", StringComparison.Ordinal) || code.Contains("timeout", StringComparison.Ordinal)
                                                                        || code.Contains("unavailable", StringComparison.Ordinal) || code.Contains("unreachable", StringComparison.Ordinal));

    private static (string Node, string? Run)? AgentNodeRun(ComponentEvent item)
    {
        if (item.Type != "request.pending" || Text(item.Payload, "portId") is not { } port || !port.StartsWith("agent.", StringComparison.Ordinal) || !port.EndsWith("/run", StringComparison.Ordinal))
        {
            return null;
        }

        var data = item.Payload.TryGetProperty("data", out var d) ? d : default;
        return WorkflowEventProjector.NodeOf(port) is { } node ? (node, Text(data, "run") ?? Text(data, "Run")) : null;
    }

    /// <summary>The trace identifier of a W3C trace context.</summary>
    public static string? TraceIdOf(string? traceParent) =>
        traceParent?.Split('-') is [_, { Length: 32 } trace, ..] ? trace : null;

    private static string StatusOf(string status) => status switch
    {
        "WaitingForInput" or "WaitingForApproval" or "Waiting" => "waiting",
        _ => status.ToLowerInvariant(),
    };

    private static string ToolStatus(string? outcome) => outcome switch
    {
        "succeeded" or "Succeeded" => "completed",
        "failed" or "Failed" => "failed",
        "denied" or "Denied" or "rejected" or "Rejected" => "denied",
        "notExecuted" or "NotExecuted" => "completed",
        _ => outcome?.ToLowerInvariant() ?? "completed",
    };

    private static string ToolState(string state) => state switch
    {
        "Completed" => "completed",
        "Failed" => "failed",
        "Denied" or "Rejected" => "denied",
        _ => "running",
    };

    private static string? Lower(string? text) => text is null ? null : char.ToLowerInvariant(text[0]) + text[1..];

    private static TraceUsage? Usage(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object
            ? new TraceUsage
            {
                InputTokens = Number(u, "inputTokens"),
                OutputTokens = Number(u, "outputTokens"),
                Cost = Decimal(u, "cost") is { } c ? Money(c) : null,
                Currency = Decimal(u, "cost") is null ? null : Text(u, "currency"),
            }
            : null;

    private static TraceUsage? RunUsage(JsonElement payload)
    {
        var usage = Usage(payload);
        var cost = Decimal(payload, "cost");
        return usage is null && cost is null ? null : (usage ?? new TraceUsage()) with { Cost = Money(cost), Currency = cost is null ? null : Text(payload, "currency") };
    }

    private static TraceUsage? NodeUsage(JsonElement properties)
    {
        if (properties.ValueKind != JsonValueKind.Object || !properties.TryGetProperty("Usage", out var u) || u.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var cost = Decimal(u, "Cost") ?? Decimal(u, "cost");
        return new TraceUsage
        {
            InputTokens = Number(u, "InputTokens") ?? Number(u, "inputTokens"),
            OutputTokens = Number(u, "OutputTokens") ?? Number(u, "outputTokens"),
            Cost = Money(cost),
            Currency = cost is null ? null : Text(u, "Currency") ?? Text(u, "currency"),
        };
    }

    // The sum of usages: the tokens, and the cost only where every usage that has tokens has a cost, since an unknown part is not zero.
    private static TraceUsage? Sum(IEnumerable<TraceUsage?> usages)
    {
        var known = usages.OfType<TraceUsage>().ToList();
        if (known.Count == 0)
        {
            return null;
        }

        var costs = known.Select(u => u.Cost is { } c ? decimal.Parse(c, CultureInfo.InvariantCulture) : (decimal?)null).ToList();
        var complete = costs.All(c => c is not null);
        return new TraceUsage
        {
            InputTokens = known.Sum(u => u.InputTokens ?? 0),
            OutputTokens = known.Sum(u => u.OutputTokens ?? 0),
            Cost = complete ? Money(costs.Sum()) : null,
            Currency = complete ? known.Select(u => u.Currency).FirstOrDefault(c => c is not null) : null,
        };
    }

    /// <summary>A cost as the wire writes money: a decimal string, invariant.</summary>
    public static string? Money(decimal? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static JsonElement? Summary(string? text)
    {
        if (text is null)
        {
            return null;
        }

        try
        {
            return JsonElement.Parse(text);
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(text);
        }
    }

    // The node pack's event properties, with their names as the event's type declares them, whatever casing they were written in.
    private static JsonElement Properties(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object)
        {
            return default;
        }

        return JsonSerializer.SerializeToElement(props.EnumerateObject().ToDictionary(
            p => p.Name.Length > 0 ? char.ToUpperInvariant(p.Name[0]) + p.Name[1..] : p.Name, p => p.Value, StringComparer.Ordinal));
    }

    private static string? Text(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText()
            : null;

    private static bool Flag(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static long? Number(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var n) ? n : null;

    private static decimal? Decimal(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDecimal() : null;

    private static long? Duration(JsonElement payload, string name) =>
        Text(payload, name) is { } text && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var span) ? (long)span.TotalMilliseconds : null;

    // A node's activation as the flow's events build it.
    private sealed class Activation(string nodeId, int number)
    {
        public string NodeId { get; } = nodeId;

        public int Number { get; } = number;

        public string Status { get; set; } = "running";

        public long? Step { get; init; }

        public DateTimeOffset? At { get; init; }

        public string? Port { get; set; }

        public long? DurationMs { get; set; }

        public int? Retries { get; set; }

        public TraceUsage? Usage { get; set; }

        public JsonElement? Input { get; set; }

        public JsonElement? Output { get; set; }

        public bool? DryRun { get; set; }

        public string? Code { get; set; }

        public string? Message { get; set; }

        public bool? Handled { get; set; }

        public string? ChildRunId { get; set; }

        public TraceActivation ToActivation() => new(Status)
        {
            Step = Step,
            Port = Port,
            DurationMs = DurationMs,
            Retries = Retries,
            Usage = Usage,
            Input = Input,
            Output = Output,
            DryRun = DryRun,
            Code = Code,
            Message = Message,
            Handled = Handled,
            ChildRunId = ChildRunId,
        };
    }

    // A step of an agent's run as its events build it.
    private sealed class Builder(string id, string kind, string name, string status)
    {
        public string Id { get; } = id;

        public string Kind { get; } = kind;

        public string Name { get; } = name;

        public string Status { get; set; } = status;

        public string? NodeId { get; init; }

        public string? RunId { get; init; }

        public DateTimeOffset? At { get; init; }

        public long? DurationMs { get; set; }

        public TraceUsage? Usage { get; set; }

        public JsonElement? Input { get; set; }

        public JsonElement? Output { get; set; }

        public int? Attempts { get; set; }

        public string? Code { get; set; }

        public string? Stage { get; init; }

        public bool? DryRun { get; set; }

        public IReadOnlyList<TracePassage>? Passages { get; init; }

        public List<Builder> Children { get; } = [];

        // A delegation's own run, read with its parent; it stands in the delegation's place.
        public TraceStep? Resolved { get; set; }

        public TraceStep Build() => Resolved is { } run
            ? run with { Status = run.Status is "unknown" or "running" ? Status : run.Status }
            : new TraceStep(Id, Kind, Name, Status)
            {
                NodeId = NodeId,
                RunId = RunId,
                DurationMs = DurationMs,
                Usage = Usage,
                Input = Input,
                Output = Output,
                Attempts = Attempts,
                Code = Code,
                Stage = Stage,
                DryRun = DryRun,
                Passages = Passages,
                Steps = Children.Count == 0 ? null : [.. Children.Select(c => c.Build())],
            };
    }
}
