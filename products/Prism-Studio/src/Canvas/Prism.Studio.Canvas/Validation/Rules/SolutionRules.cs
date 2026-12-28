using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.Validation.Rules;

/// <summary>A value a node names in a field its schema annotates: the node, the field, what the field accepts, the value and its pointer.</summary>
internal sealed record NamedValue(LocatedNode At, AcceptsSpec Accepts, string Value, string Pointer, JsonElement Config);

/// <summary>What passes 5 and 6 share: the values nodes name, by what their fields accept.</summary>
internal static partial class Named
{
    /// <summary>Every literal string a node names in a field annotated with <c>x-accepts</c> of a kind (a reference names nothing yet).</summary>
    public static IEnumerable<NamedValue> All(RuleContext context, params string[] kinds)
    {
        foreach (var located in context.Tree.All)
        {
            if (context.DescriptorOf(located.Node) is not { } descriptor)
            {
                continue;
            }

            foreach (var field in SchemaAnnotations.Read(descriptor.ConfigSchema).Where(f => f.Accepts is { } a && kinds.Contains(a.Kind)))
            {
                foreach (var (pointer, value) in Values(located.Node.Config, field.Pointer, located.Pointer + "/config"))
                {
                    var text = field.Accepts!.Kind == "model" ? ModelTarget(value, field.Accepts) : value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                    if (text is { Length: > 0 } && !text.Contains("{{", StringComparison.Ordinal) && !AcceptedValues.PrismRagSkill(context.Document.Kind, field.Accepts!, text))
                    {
                        yield return new NamedValue(located, field.Accepts!, text, pointer, located.Node.Config);
                    }
                }
            }
        }
    }

    /// <summary>A model target as Prism Gateway reads it: <c>connection/model</c>, <c>route:name</c> or <c>default:kind</c>.</summary>
    public static string? ModelTarget(JsonElement value, AcceptsSpec accepts) =>
        ModelTargets.Of(value, accepts.Arguments.Count > 0 ? accepts.Arguments[0] : "chat");

    /// <summary>The values at a field pointer (<c>*</c> for an array's items), each with its pointer in the document.</summary>
    public static IEnumerable<(string Pointer, JsonElement Value)> Values(JsonElement value, string fieldPointer, string prefix)
    {
        IEnumerable<(string, JsonElement)> at = [(prefix, value)];
        foreach (var segment in fieldPointer.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            at = at.SelectMany(pair =>
            {
                var (p, v) = pair;
                if (segment == "*")
                {
                    return v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select((item, i) => (string.Create(CultureInfo.InvariantCulture, $"{p}/{i}"), item)).ToList() : [];
                }

                var name = segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
                return v.ValueKind == JsonValueKind.Object && v.TryGetProperty(name, out var child) ? [($"{p}/{segment}", child)] : (IEnumerable<(string, JsonElement)>)[];
            }).ToList();
        }

        return at;
    }

    /// <summary>The host of an address, its placeholders and references filled; null when it has none.</summary>
    public static string? HostOf(string url) =>
        !url.TrimStart().StartsWith('{') && Uri.TryCreate(Placeholder().Replace(url, "x"), UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : null;

    [GeneratedRegex(@"\{\{[^}]*\}\}|\{[^}]*\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Placeholder();
}

/// <summary>CNV-501: a design named in a field that accepts one exists in the solution, is of an accepted kind, and the builder may read it.</summary>
internal sealed class DesignRefRule() : CanvasRule("CNV-501", 5, FindingSeverity.Error, clientSide: false)
{
    public override void Check(RuleContext context)
    {
        if (context.Validation.Solution is not { } solution)
        {
            return;
        }

        foreach (var named in Named.All(context, "design"))
        {
            var problem = !solution.Designs.TryGetValue(named.Value, out var design) ? "missing"
                : !named.Accepts.Arguments.Contains(CanvasSchema.Name(design.Kind)) ? "kind"
                : !design.Readable ? "unreadable"
                : null;
            if (problem is not null)
            {
                context.Add(named.At.Node.Id, named.Pointer, ("design", named.Value), ("problem", problem), ("kinds", string.Join(", ", named.Accepts.Arguments)));
            }
        }
    }
}

/// <summary>CNV-502: the designs of the solution form no cycle through this document: a team does not contain itself, an agent does not delegate
/// to itself through others, a flow does not call itself.</summary>
internal sealed class DesignCycleRule() : CanvasRule("CNV-502", 5, FindingSeverity.Error, clientSide: false)
{
    public override void Check(RuleContext context)
    {
        if (context.Validation.Solution is not { Current: { } current } solution)
        {
            return;
        }

        foreach (var named in Named.All(context, "design"))
        {
            if (Reaches(solution, named.Value, current, []) is { } path)
            {
                context.Add(named.At.Node.Id, named.Pointer, ("design", named.Value), ("cycle", string.Join(" → ", [current, .. path])));
            }
        }
    }

    private static List<string>? Reaches(SolutionIndex solution, string from, string target, HashSet<string> seen)
    {
        if (from == target)
        {
            return [from];
        }

        if (!seen.Add(from) || !solution.Designs.TryGetValue(from, out var design))
        {
            return null;
        }

        foreach (var next in design.References)
        {
            if (Reaches(solution, next, target, seen) is { } path)
            {
                return [from, .. path];
            }
        }

        return null;
    }
}

/// <summary>CNV-503: a catalogue item named exists and the builder may use it.</summary>
internal sealed class CatalogueRefRule() : CanvasRule("CNV-503", 5, FindingSeverity.Error, clientSide: false)
{
    public override void Check(RuleContext context)
    {
        if (context.Validation.Catalogue is not { } catalogue)
        {
            return;
        }

        foreach (var named in Named.All(context, "catalogue"))
        {
            var kind = named.Accepts.Arguments[0];
            if (catalogue.Holds(kind) && catalogue.Find(kind, named.Value) is not { Usable: true })
            {
                context.Add(named.At.Node.Id, named.Pointer, ("item", named.Value), ("kind", kind));
            }
        }
    }
}

/// <summary>CNV-504: a skill or prompt version named exists.</summary>
internal sealed class ItemVersionRule() : CanvasRule("CNV-504", 5, FindingSeverity.Error, clientSide: false)
{
    public override void Check(RuleContext context)
    {
        if (context.Validation.Catalogue is not { } catalogue)
        {
            return;
        }

        foreach (var named in Named.All(context, "catalogue").Where(n => n.Accepts.Arguments[0] is "skill" or "prompt"))
        {
            if (named.Config.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String && version.GetString() is { Length: > 0 } wanted
                && catalogue.Find(named.Accepts.Arguments[0], named.Value) is { } item && !item.Versions.Contains(wanted))
            {
                context.Add(named.At.Node.Id, named.At.Pointer + "/config/version", ("item", named.Value), ("version", wanted));
            }
        }
    }
}

/// <summary>CNV-505: the names the model sees are unique within one agent: tool names, <c>delegate_to_&lt;agent&gt;</c>, MCP tools.</summary>
internal sealed class ModelNamesRule() : CanvasRule("CNV-505", 5, FindingSeverity.Error, false, CanvasKind.Agent)
{
    public override void Check(RuleContext context)
    {
        var catalogue = context.Validation.Catalogue;
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var named in Named.All(context, "catalogue", "design").Where(n => n.At.Node.Type is "tool" or "mcp-server" or "delegate"))
        {
            var names = named.At.Node.Type switch
            {
                "delegate" => new[] { $"delegate_to_{named.Value}" },
                "mcp-server" => [.. Tools(named, catalogue)],
                _ => catalogue?.Find("tool", named.Value) is { ModelNames.Count: > 0 } tool ? [.. tool.ModelNames] : new[] { named.Value },
            };

            foreach (var name in names)
            {
                if (seen.TryGetValue(name, out var first) && first != named.At.Node.Id)
                {
                    context.Add(named.At.Node.Id, named.At.Pointer, ("name", name), ("other", first));
                }
                else
                {
                    seen[name] = named.At.Node.Id;
                }
            }
        }
    }

    private static IEnumerable<string> Tools(NamedValue named, CatalogueIndex? catalogue)
    {
        if (named.Config.TryGetProperty("tools", out var chosen) && chosen.ValueKind == JsonValueKind.Array)
        {
            return chosen.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()!);
        }

        return catalogue?.Find("mcp-server", named.Value)?.ModelNames ?? [];
    }
}

/// <summary>CNV-506: a credential a tool needs is set, and is of a kind the tool accepts.</summary>
internal sealed class ToolCredentialRule() : CanvasRule("CNV-506", 5, FindingSeverity.Error, clientSide: false)
{
    public override void Check(RuleContext context)
    {
        if (context.Validation.Catalogue is not { } catalogue)
        {
            return;
        }

        foreach (var named in Named.All(context, "catalogue").Where(n => n.Accepts.Arguments[0] == "tool"))
        {
            if (catalogue.Find("tool", named.Value) is not { Credential: { } kind } tool)
            {
                continue;
            }

            var set = named.Config.TryGetProperty("credential", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : tool.DefaultCredential;
            if (set is null || !catalogue.Secrets.TryGetValue(set, out var has) || !string.Equals(has, kind, StringComparison.Ordinal))
            {
                context.Add(named.At.Node.Id, named.At.Pointer + "/config/credential", ("tool", named.Value), ("kind", kind), ("credential", set ?? string.Empty));
            }
        }
    }
}

/// <summary>CNV-507: a skill with scripts is attached only to an agent with a sandbox.</summary>
internal sealed class SkillScriptsRule() : CanvasRule("CNV-507", 5, FindingSeverity.Error, false, CanvasKind.Agent)
{
    public override void Check(RuleContext context)
    {
        if (context.Validation.Catalogue is not { } catalogue)
        {
            return;
        }

        var sandboxed = context.Document.Nodes.Any(n => context.DescriptorOf(n) is { } d && d.UiHints.GetValueOrDefault("port") == "sandbox");
        foreach (var named in Named.All(context, "catalogue").Where(n => n.Accepts.Arguments[0] == "skill"))
        {
            if (!sandboxed && catalogue.Find("skill", named.Value) is { HasScripts: true })
            {
                context.Add(named.At.Node.Id, named.At.Pointer, ("skill", named.Value));
            }
        }
    }
}

/// <summary>CNV-508: a secret named by an environment entry exists.</summary>
internal sealed class SecretExistsRule() : CanvasRule("CNV-508", 5, FindingSeverity.Error, clientSide: false)
{
    public override void Check(RuleContext context)
    {
        if (context.Validation.Catalogue is not { } catalogue || !catalogue.Holds("secret"))
        {
            return;
        }

        var entries = context.Document.Variables.Environment;
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i] is { Secret: true, Credential: { } credential } && !catalogue.Secrets.ContainsKey(credential))
            {
                context.Add(null, string.Create(CultureInfo.InvariantCulture, $"/variables/environment/{i}/credential"), ("secret", credential));
            }
        }
    }
}

/// <summary>CNV-509: at publication only, every design referred to has a published version, or is in the same release.</summary>
internal sealed class PublishedRule() : CanvasRule("CNV-509", 5, FindingSeverity.Error, clientSide: false)
{
    public override void Check(RuleContext context)
    {
        if (context.Validation.Stage != PublicationStage.Publish || context.Validation.Solution is not { } solution)
        {
            return;
        }

        foreach (var named in Named.All(context, "design"))
        {
            if (solution.Designs.TryGetValue(named.Value, out var design) && !design.Published && !solution.Release.Contains(named.Value))
            {
                context.Add(named.At.Node.Id, named.Pointer, ("design", named.Value));
            }
        }
    }
}

/// <summary>The pass 6 rules' base: each runs only with a policy, and turns the policy's findings into its own code at the node's place.</summary>
internal abstract class PolicyRule(string code, FindingSeverity severity = FindingSeverity.Error) : CanvasRule(code, 6, severity, clientSide: false)
{
    public override void Check(RuleContext context)
    {
        if (context.Validation.Policy is { } policy)
        {
            Check(context, policy);
        }
    }

    protected abstract void Check(RuleContext context, IPolicyJudge policy);

    protected static void Report(RuleContext context, string? nodeId, string pointer, IEnumerable<Finding> findings)
    {
        foreach (var finding in findings)
        {
            context.Add(nodeId, pointer, [.. finding.Arguments.Select(a => (a.Key, a.Value)), ("policy", finding.Code)]);
        }
    }
}

/// <summary>CNV-601: a model target is permitted, and a route or default named exists in the workspace's model settings.</summary>
internal sealed class ModelPolicyRule() : PolicyRule("CNV-601")
{
    protected override void Check(RuleContext context, IPolicyJudge policy)
    {
        foreach (var named in Named.All(context, "model"))
        {
            Report(context, named.At.Node.Id, named.Pointer, policy.Model(named.Value));
        }
    }
}

/// <summary>CNV-602: a tool is allowed, and its risk is at or below the ceiling.</summary>
internal sealed class ToolPolicyRule() : PolicyRule("CNV-602")
{
    protected override void Check(RuleContext context, IPolicyJudge policy)
    {
        foreach (var named in Named.All(context, "catalogue").Where(n => n.Accepts.Arguments[0] == "tool"))
        {
            if (context.Validation.Catalogue?.Find("tool", named.Value) is { Risk: { } risk } tool)
            {
                Report(context, named.At.Node.Id, named.Pointer, policy.Tool(tool.ModelNames.Count > 0 ? tool.ModelNames[0] : tool.Slug, risk));
            }
        }
    }
}

/// <summary>CNV-603: an MCP server is on an allowed host.</summary>
internal sealed class McpPolicyRule() : PolicyRule("CNV-603")
{
    protected override void Check(RuleContext context, IPolicyJudge policy)
    {
        foreach (var named in Named.All(context, "catalogue").Where(n => n.Accepts.Arguments[0] == "mcp-server"))
        {
            if (context.Validation.Catalogue?.Find("mcp-server", named.Value) is { Host: { } host })
            {
                Report(context, named.At.Node.Id, named.Pointer, policy.McpServer(host));
            }
        }
    }
}

/// <summary>CNV-604: a sandbox profile's isolation is at or above the least allowed, and its limits within the widest.</summary>
internal sealed class SandboxPolicyRule() : PolicyRule("CNV-604")
{
    protected override void Check(RuleContext context, IPolicyJudge policy)
    {
        foreach (var named in Named.All(context, "catalogue").Where(n => n.Accepts.Arguments[0] == "sandbox"))
        {
            if (context.Validation.Catalogue?.Find("sandbox", named.Value) is { Isolation: { } isolation } profile)
            {
                Report(context, named.At.Node.Id, named.Pointer, policy.Sandbox(profile.Slug, isolation, profile.Limits));
            }
        }
    }
}

/// <summary>CNV-605: limits are within the ceiling: a design's <c>settings.limits</c>, and an agent's own.</summary>
internal sealed class LimitsPolicyRule() : PolicyRule("CNV-605")
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    protected override void Check(RuleContext context, IPolicyJudge policy)
    {
        var document = context.Document;
        if (document.Settings.ValueKind == JsonValueKind.Object && document.Settings.TryGetProperty("limits", out var limits) && Read(limits) is { } own)
        {
            Report(context, null, "/settings/limits", policy.Limits(own));
        }

        foreach (var located in context.Tree.All.Where(l => context.DescriptorOf(l.Node) is { Role: NodeRole.Hub }))
        {
            if (located.Node.Config.ValueKind == JsonValueKind.Object && located.Node.Config.TryGetProperty("limits", out var agent) && Read(agent) is { } set)
            {
                Report(context, located.Node.Id, located.Pointer + "/config/limits", policy.Limits(set));
            }
        }
    }

    private static LimitSettings? Read(JsonElement limits)
    {
        try
        {
            return limits.ValueKind == JsonValueKind.Object ? limits.Deserialize<LimitSettings>(Options) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>CNV-606: every guardrail the workspace requires is present on every agent (information: the compiler adds those missing).</summary>
internal sealed class RequiredGuardrailRule() : PolicyRule("CNV-606", FindingSeverity.Info)
{
    protected override void Check(RuleContext context, IPolicyJudge policy)
    {
        if (context.Kind != CanvasKind.Agent || policy.RequiredGuardrails.Count == 0)
        {
            return;
        }

        var present = Named.All(context, "catalogue").Where(n => n.Accepts.Arguments[0] == "guardrail").Select(n => n.Value).ToHashSet(StringComparer.Ordinal);
        var hub = context.Tree.All.FirstOrDefault(l => context.DescriptorOf(l.Node) is { Role: NodeRole.Hub });
        foreach (var guardrail in policy.RequiredGuardrails.Where(g => !present.Contains(g)))
        {
            context.Add(FindingSeverity.Info, hub?.Node.Id, hub?.Pointer ?? "/nodes", ("guardrail", guardrail));
        }
    }
}

/// <summary>CNV-607: a context layer may be attached, and its binding is allowed.</summary>
internal sealed class ContextPolicyRule() : PolicyRule("CNV-607")
{
    protected override void Check(RuleContext context, IPolicyJudge policy)
    {
        var document = context.Document;
        if (document.Kind == CanvasKind.Context && document.Settings.ValueKind == JsonValueKind.Object && document.Settings.TryGetProperty("binding", out var own) && own.ValueKind == JsonValueKind.String)
        {
            Report(context, null, "/settings/binding", policy.Context(own.GetString()!));
        }

        foreach (var named in Named.All(context, "design").Where(n => n.Accepts.Arguments.SequenceEqual(["context"])))
        {
            if (context.Validation.Solution?.Designs.GetValueOrDefault(named.Value) is { Binding: { } binding })
            {
                Report(context, named.At.Node.Id, named.Pointer, policy.Context(binding));
            }
        }
    }
}

/// <summary>CNV-608: <c>http-request</c> and HTTP tools address only allowed hosts.</summary>
internal sealed class HostPolicyRule() : PolicyRule("CNV-608")
{
    protected override void Check(RuleContext context, IPolicyJudge policy)
    {
        foreach (var located in context.Tree.All.Where(l => l.Node.Type == "http-request"))
        {
            if (located.Node.Config.ValueKind == JsonValueKind.Object && located.Node.Config.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String && Named.HostOf(url.GetString()!) is { } host)
            {
                Report(context, located.Node.Id, located.Pointer + "/config/url", policy.Host(host));
            }
        }

        foreach (var named in Named.All(context, "catalogue").Where(n => n.Accepts.Arguments[0] == "tool"))
        {
            if (context.Validation.Catalogue?.Find("tool", named.Value) is { Host: { } host })
            {
                Report(context, named.At.Node.Id, named.Pointer, policy.Host(host));
            }
        }
    }
}

/// <summary>CNV-510, a warning (T7.3; L05, section 9): an agent set up in a flow's node may use more tokens than the whole flow, so that the flow's
/// limit, not the agent's, ends it.</summary>
internal sealed class AgentTokensRule() : CanvasRule("CNV-510", 5, FindingSeverity.Warning, false, CanvasKind.Flow)
{
    public override void Check(RuleContext context)
    {
        if (Tokens(context.Document.Settings) is not { } flow)
        {
            return;
        }

        foreach (var node in All(context.Document.Graph).Where(n => n.Type == "agent"))
        {
            if (Tokens(node.Config) is { } agent && agent > flow)
            {
                context.Add(node.Id, "/config/limits/maxTokens", ("agentTokens", agent.ToString(CultureInfo.InvariantCulture)), ("flowTokens", flow.ToString(CultureInfo.InvariantCulture)));
            }
        }
    }

    // The maxTokens of a settings' or a node's limits.
    private static long? Tokens(JsonElement holder) =>
        holder.ValueKind == JsonValueKind.Object && holder.TryGetProperty("limits", out var limits) && limits.ValueKind == JsonValueKind.Object
            && limits.TryGetProperty("maxTokens", out var tokens) && tokens.ValueKind == JsonValueKind.Number && tokens.TryGetInt64(out var value)
            ? value
            : null;

    private static IEnumerable<CanvasNode> All(CanvasGraph graph) => graph.Nodes.SelectMany(n => n.Body is { } body ? [n, .. All(body)] : new[] { n });
}

/// <summary>CNV-511 (T9.5; L07, section 9): a warning on a design that an app of kind <c>api</c> serves and that can ask a person, by a node
/// that waits for an answer or an approval, or a tool that always asks for one. A client of the OpenAI form cannot answer: the run parks, and
/// its request is answered only through the run's routes. An approval the policy may ask for is not known to the design and is not reported.</summary>
internal sealed class AskInApiRule() : CanvasRule("CNV-511", 5, FindingSeverity.Warning, clientSide: false)
{
    /// <summary>The node types that ask a person whatever their configuration.</summary>
    private static readonly HashSet<string> Asking = new(StringComparer.Ordinal) { "await-response", "approval" };

    public override void Check(RuleContext context)
    {
        if (context.Validation.Solution is not { ServedByApi: true })
        {
            return;
        }

        foreach (var located in context.Tree.All)
        {
            var node = located.Node;
            if (Asking.Contains(node.Type))
            {
                context.Add(node.Id, located.Pointer, ("node", node.Name ?? node.Id));
            }
            else if (node.Config.ValueKind == JsonValueKind.Object && node.Config.TryGetProperty("approval", out var approval) && approval.ValueKind == JsonValueKind.String
                && approval.GetString() == "always")
            {
                context.Add(node.Id, located.Pointer + "/config/approval", ("node", node.Name ?? node.Id));
            }
        }
    }
}
