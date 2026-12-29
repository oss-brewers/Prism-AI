using System.Globalization;
using System.Text.Json;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;
using Prism.Studio.Plans;

namespace Prism.Studio.Canvas.Validation.Rules;

/// <summary>CNV-301: a node's type is in the catalogue for the document's kind.</summary>
internal sealed class KnownTypeRule() : CanvasRule("CNV-301", 3, FindingSeverity.Error, clientSide: true)
{
    public override void Check(RuleContext context)
    {
        foreach (var located in context.Tree.All.Where(l => context.DescriptorOf(l.Node) is null))
        {
            context.Add(located.Node.Id, located.Pointer + "/type", ("type", located.Node.Type));
        }
    }
}

/// <summary>CNV-302: a capability a type requires is present in the deployment (an error) and in the workspace (an error before a test or at
/// publication, a warning in a draft).</summary>
internal sealed class CapabilityRule() : CanvasRule("CNV-302", 3, FindingSeverity.Error, clientSide: true)
{
    public override void Check(RuleContext context)
    {
        var deployment = context.Validation.Capabilities;
        var workspace = context.Validation.WorkspaceCapabilities ?? deployment;
        foreach (var located in context.Tree.All)
        {
            if (context.DescriptorOf(located.Node) is not { } descriptor)
            {
                continue;
            }

            var missing = descriptor.Requires.Where(c => !deployment.Contains(c)).ToList();
            if (missing.Count > 0)
            {
                context.Add(located.Node.Id, located.Pointer, ("capability", string.Join(", ", missing)));
                continue;
            }

            var withheld = descriptor.Requires.Where(c => !workspace.Contains(c)).ToList();
            if (withheld.Count > 0)
            {
                var severity = context.Validation.Stage == PublicationStage.Draft ? FindingSeverity.Warning : FindingSeverity.Error;
                context.Add(severity, located.Node.Id, located.Pointer, ("capability", string.Join(", ", withheld)), ("workspace", "true"));
            }
        }
    }
}

/// <summary>CNV-303: a node's configuration matches its type's schema: a required field is set, and a field has its type, one of its values
/// and its bounds (as the client checks them); deeper, the whole schema.</summary>
internal sealed class ConfigSchemaRule() : CanvasRule("CNV-303", 3, FindingSeverity.Error, clientSide: true)
{
    public override void Check(RuleContext context)
    {
        foreach (var located in context.Tree.All)
        {
            if (context.DescriptorOf(located.Node) is not { } descriptor)
            {
                continue;
            }

            var schema = descriptor.ConfigSchema;
            var config = located.Node.Config.ValueKind == JsonValueKind.Object ? located.Node.Config : JsonElement.Parse("{}");
            var pointer = located.Pointer + "/config";
            var flagged = new HashSet<string>(StringComparer.Ordinal);
            if (schema.TryGetProperty("required", out var required))
            {
                foreach (var name in required.EnumerateArray().Select(r => r.GetString()!))
                {
                    if (!config.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null || (value.ValueKind == JsonValueKind.String && value.GetString()!.Length == 0))
                    {
                        flagged.Add(name);
                        context.Add(located.Node.Id, $"{pointer}/{name}", ("field", name));
                    }
                }
            }

            if (!schema.TryGetProperty("properties", out var properties))
            {
                continue;
            }

            foreach (var property in properties.EnumerateObject().Where(p => p.Name != "onError"))
            {
                if (!config.TryGetProperty(property.Name, out var value) || value.ValueKind == JsonValueKind.Null || flagged.Contains(property.Name))
                {
                    continue;
                }

                // A whole reference keeps its type; whether the field takes it is pass 4's (CNV-407), not a string against the schema's type.
                if (value.ValueKind == JsonValueKind.String && ReferenceParser.Parse(value.GetString()!).Whole is not null)
                {
                    continue;
                }

                if (!Shallow(property.Value, value))
                {
                    flagged.Add(property.Name);
                    context.Add(located.Node.Id, $"{pointer}/{property.Name}", ("field", property.Name));
                    continue;
                }

                // Below the field, the whole schema: a fault there is named at its own place.
                foreach (var fault in PlanSchema.Validate(property.Value, value).Where(f => f.Path != "$"))
                {
                    context.Add(located.Node.Id, CanvasSchema.Pointer(fault.Path, $"{pointer}/{property.Name}"), ("field", property.Name), ("fault", fault.Message));
                }
            }
        }
    }

    private static bool Shallow(JsonElement schema, JsonElement value)
    {
        if (schema.TryGetProperty("type", out var type) && !TypeMatches(type, value))
        {
            return false;
        }

        if (schema.TryGetProperty("enum", out var options) && options.ValueKind == JsonValueKind.Array && !options.EnumerateArray().Any(o => JsonElement.DeepEquals(o, value)))
        {
            return false;
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            var number = value.GetDouble();
            if ((schema.TryGetProperty("minimum", out var min) && number < min.GetDouble()) || (schema.TryGetProperty("maximum", out var max) && number > max.GetDouble()))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TypeMatches(JsonElement type, JsonElement value) =>
        type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Any(t => Is(t.GetString(), value)) : Is(type.GetString(), value);

    private static bool Is(string? type, JsonElement value) => type switch
    {
        null => true,
        "string" => value.ValueKind == JsonValueKind.String,
        "integer" => value.ValueKind == JsonValueKind.Number && Math.Floor(value.GetDouble()) == value.GetDouble(),
        "number" => value.ValueKind == JsonValueKind.Number,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "array" => value.ValueKind == JsonValueKind.Array,
        "object" => value.ValueKind == JsonValueKind.Object,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => true,
    };
}

/// <summary>CNV-304: the node type's own check (<c>IWorkflowNodeFactory.Validate</c>, registered from T7.1).</summary>
internal sealed class NodeCheckRule() : CanvasRule("CNV-304", 3, FindingSeverity.Error, clientSide: false)
{
    public override void Check(RuleContext context)
    {
        foreach (var located in context.Tree.All)
        {
            if (context.Validation.NodeChecks.TryGetValue(located.Node.Type, out var check))
            {
                foreach (var message in check(located.Node))
                {
                    context.Add(located.Node.Id, located.Pointer + "/config", ("fault", message));
                }
            }
        }
    }
}

/// <summary>CNV-305: <c>onError</c> is well formed: retries 0 to 10, a delay up to five minutes, an action of fail, default or branch; branch
/// only where the error port is connected; default with its outputs.</summary>
internal sealed class ErrorPolicyRule() : CanvasRule("CNV-305", 3, FindingSeverity.Error, clientSide: true)
{
    public override void Check(RuleContext context)
    {
        foreach (var located in context.Tree.All)
        {
            if (Structure.OnError(located.Node.Config) is not { } onError)
            {
                continue;
            }

            var graph = located.GraphPointer.Length == 0 ? context.Document.Graph : context.Tree.Find(located.Container!.Id)!.Node.Body!;
            var errorConnected = graph.Edges.Any(e => e.From == located.Node.Id && e.Port == CanvasEdge.ErrorPort);
            bool Number(string name, int max) => !onError.TryGetProperty(name, out var v) || (v.ValueKind == JsonValueKind.Number && v.GetDouble() >= 0 && v.GetDouble() <= max);
            var action = onError.ValueKind == JsonValueKind.Object && onError.TryGetProperty("action", out var a) ? a : default;
            var actionText = action.ValueKind == JsonValueKind.String ? action.GetString() : null;
            var bad = onError.ValueKind != JsonValueKind.Object
                      || !Number("retries", 10)
                      || !Number("delayMs", 300_000)
                      || (action.ValueKind != JsonValueKind.Undefined && actionText is not ("fail" or "default" or "branch"))
                      || (actionText == "branch" && !errorConnected)
                      || (actionText == "default" && !(onError.TryGetProperty("defaultOutputs", out var outputs) && outputs.ValueKind == JsonValueKind.Object));
            if (bad)
            {
                context.Add(located.Node.Id, located.Pointer + "/config/onError");
            }
        }
    }
}

/// <summary>CNV-306: the type version the catalogue offers is one the runtime pack of this deployment supports.</summary>
internal sealed class TypeVersionRule() : CanvasRule("CNV-306", 3, FindingSeverity.Error, clientSide: false)
{
    public override void Check(RuleContext context)
    {
        if (context.Validation.SupportedTypeVersions is not { } supported)
        {
            return;
        }

        foreach (var located in context.Tree.All)
        {
            if (context.DescriptorOf(located.Node) is { } descriptor && supported.TryGetValue(descriptor.TypeId, out var versions) && !versions.Contains(descriptor.TypeVersion))
            {
                context.Add(located.Node.Id, located.Pointer + "/type", ("type", descriptor.TypeId), ("version", descriptor.TypeVersion));
            }
        }
    }
}

/// <summary>The reach codes of pass 4, each its own rule over the sites reach gives (L03, section 2.3).</summary>
internal abstract class ReachRule(string code, FindingSeverity severity, bool clientSide) : CanvasRule(code, 4, severity, clientSide)
{
    public override void Check(RuleContext context)
    {
        foreach (var site in context.Sites.Where(s => s.Code == Info.Code))
        {
            if (Info.Code == "CNV-404")
            {
                context.Add(site.NodeId, site.Pointer);
            }
            else
            {
                context.Add(site.NodeId, site.Pointer, ("reference", site.Reference.Text));
            }
        }
    }
}

/// <summary>CNV-401: the node referred to never runs before this one.</summary>
internal sealed class NeverRunsRule() : ReachRule("CNV-401", FindingSeverity.Error, true);

/// <summary>CNV-402: the node referred to runs on some paths only (a warning: the value may be empty).</summary>
internal sealed class SomePathsRule() : ReachRule("CNV-402", FindingSeverity.Warning, true);

/// <summary>CNV-403: a node of an enclosing graph that does not run before the container.</summary>
internal sealed class EnclosingRule() : ReachRule("CNV-403", FindingSeverity.Error, true);

/// <summary>CNV-404: a node refers to itself.</summary>
internal sealed class SelfRule() : ReachRule("CNV-404", FindingSeverity.Error, true);

/// <summary>CNV-405: a node inside a container that does not hold this one.</summary>
internal sealed class InsideOtherRule() : ReachRule("CNV-405", FindingSeverity.Error, true);

/// <summary>CNV-406: a branch of a parallel refers to a node of another branch.</summary>
internal sealed class OtherBranchRule() : ReachRule("CNV-406", FindingSeverity.Error, false);

/// <summary>CNV-407: a path the node's outputs or a known schema prove absent; or a whole reference whose type the field does not take
/// (L03, section 2.4).</summary>
internal sealed class AbsentPathRule() : ReachRule("CNV-407", FindingSeverity.Error, true)
{
    public override void Check(RuleContext context)
    {
        base.Check(context);
        foreach (var site in context.Sites.Where(s => s.Code is null && s.Whole && s.Type != NodeValueTypes.Any))
        {
            var node = context.Tree.Find(site.NodeId)!.Node;
            var field = Fields.FieldOf(site.Pointer);
            var inner = site.Pointer[(site.Pointer.IndexOf("/config/", StringComparison.Ordinal) + "/config".Length)..];
            if (inner != "/" + field || context.DescriptorOf(node) is not { } descriptor || !descriptor.ConfigSchema.TryGetProperty("properties", out var properties)
                || !properties.TryGetProperty(field, out var schema) || !schema.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            if (!ValueTypes.Accepts(type.GetString(), site.Type))
            {
                context.Add(site.NodeId, site.Pointer, ("reference", site.Reference.Text), ("type", site.Type), ("accepts", type.GetString()!));
            }
        }
    }
}

/// <summary>CNV-411: a <c>loop</c> or <c>item</c> reference outside a container that provides it.</summary>
internal sealed class ScopeProviderRule() : ReachRule("CNV-411", FindingSeverity.Error, true);

/// <summary>What the reference rules share: the field a string is in, and its annotations.</summary>
internal static class Fields
{
    /// <summary>The top-level field of a configuration pointer (<c>/nodes/0/config/prompt/…</c> gives <c>prompt</c>).</summary>
    public static string FieldOf(string pointer)
    {
        var at = pointer.IndexOf("/config/", StringComparison.Ordinal);
        if (at < 0)
        {
            return string.Empty;
        }

        var rest = pointer[(at + "/config/".Length)..];
        var end = rest.IndexOf('/', StringComparison.Ordinal);
        return end < 0 ? rest : rest[..end];
    }

    public static AcceptsSpec? AcceptsOf(NodeDescriptor? descriptor, string field) =>
        descriptor is not null && descriptor.ConfigSchema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object
        && properties.TryGetProperty(field, out var schema) && schema.TryGetProperty("x-accepts", out var accepts) && accepts.ValueKind == JsonValueKind.String
            ? AcceptsSpec.Parse(accepts.GetString())
            : null;
}

/// <summary>CNV-408: a secret is used only in a field that accepts a credential.</summary>
internal sealed class SecretUseRule() : CanvasRule("CNV-408", 4, FindingSeverity.Error, clientSide: true)
{
    public override void Check(RuleContext context)
    {
        var secrets = context.Document.Variables.Environment.Where(e => e.Secret).Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var site in context.Sites.Where(s => s.Reference.Root == VariableRoots.Environment && s.Reference.Name is { } key && secrets.Contains(key)))
        {
            var node = context.Tree.Find(site.NodeId)!.Node;
            if (Fields.AcceptsOf(context.DescriptorOf(node), Fields.FieldOf(site.Pointer))?.Kind != "credential")
            {
                context.Add(site.NodeId, site.Pointer, ("reference", site.Reference.Text));
            }
        }
    }
}

/// <summary>CNV-409: a reference parses and its filters exist; a template field's template parses; a rule field's rule is well formed and its
/// operators fit their operands' types.</summary>
internal sealed class ParseRule() : CanvasRule("CNV-409", 4, FindingSeverity.Error, clientSide: true)
{
    public override void Check(RuleContext context)
    {
        foreach (var located in context.Tree.All)
        {
            var descriptor = context.DescriptorOf(located.Node);
            foreach (var (inner, text) in Reach.Strings(located.Node.Config, string.Empty))
            {
                if (!text.Contains("{{", StringComparison.Ordinal))
                {
                    continue;
                }

                var pointer = $"{located.Pointer}/config{inner}";
                if (ReferenceParser.Parse(text).Errors.Count > 0)
                {
                    context.Add(located.Node.Id, pointer);
                }
                else if (Fields.AcceptsOf(descriptor, Fields.FieldOf(pointer))?.Kind == "template" && TemplateRenderer.Check(text) is { Count: > 0 } faults)
                {
                    context.Add(located.Node.Id, pointer, ("fault", faults[0]));
                }
            }

            foreach (var field in descriptor is null ? [] : SchemaAnnotations.Read(descriptor.ConfigSchema).Where(f => f.Accepts?.Kind == "rule"))
            {
                foreach (var (pointer, rule) in Values(located.Node.Config, field.Pointer, located.Pointer + "/config"))
                {
                    foreach (var problem in RuleChecker.Check(rule, r => TypeOf(context, located, r)))
                    {
                        context.Add(located.Node.Id, pointer + problem.Pointer, ("fault", problem.Message));
                    }
                }
            }
        }
    }

    private static string TypeOf(RuleContext context, LocatedNode at, VariableReference reference) =>
        reference.Root is VariableRoots.Loop or VariableRoots.Item || context.Tree.Find(reference.Root) is not null || VariableRoots.All.Contains(reference.Root)
            ? ValueTypes.Of(context.Tree, at, reference).Type
            : NodeValueTypes.Any;

    // The values at a field pointer with * for array items, each with its pointer in the document.
    private static IEnumerable<(string Pointer, JsonElement Value)> Values(JsonElement value, string fieldPointer, string prefix)
    {
        var segments = fieldPointer.Split('/', StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<(string, JsonElement)> at = [(prefix, value)];
        foreach (var segment in segments)
        {
            at = at.SelectMany(pair =>
            {
                var (p, v) = pair;
                if (segment == "*")
                {
                    return v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select((item, i) => (string.Create(CultureInfo.InvariantCulture, $"{p}/{i}"), item)) : [];
                }

                return v.ValueKind == JsonValueKind.Object && v.TryGetProperty(segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal), out var child)
                    ? [($"{p}/{segment}", child)]
                    : (IEnumerable<(string, JsonElement)>)[];
            }).ToList();
        }

        return at.Where(pair => pair.Item2.ValueKind == JsonValueKind.Object);
    }
}

/// <summary>CNV-410: a <c>conv</c> or <c>env</c> key is declared; a <c>sys</c> key exists.</summary>
internal sealed class DeclaredRule() : CanvasRule("CNV-410", 4, FindingSeverity.Error, clientSide: true)
{
    public override void Check(RuleContext context)
    {
        var conv = context.Document.Variables.Conversation.Select(v => v.Key).ToHashSet(StringComparer.Ordinal);
        var env = context.Document.Variables.Environment.Select(v => v.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var site in context.Sites)
        {
            var key = site.Reference.Name ?? string.Empty;
            var undeclared = site.Reference.Root switch
            {
                VariableRoots.System => !VariableRoots.SystemKeys.ContainsKey(key),
                VariableRoots.Conversation => !conv.Contains(key),
                VariableRoots.Environment => !env.Contains(key),
                _ => false,
            };

            if (undeclared)
            {
                context.Add(site.NodeId, site.Pointer, ("reference", site.Reference.Text));
            }
        }
    }
}
