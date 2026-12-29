using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prism.Studio.Canvas.References;

/// <summary>The values a template is rendered with, by root (L03, section 2.5). The environment is taken from the document's entries, and a
/// secret entry is never put in: a template cannot read a credential (<c>CNV-408</c> refuses such a template before it runs).</summary>
public sealed class TemplateModel
{
    private readonly Dictionary<string, JsonElement> _roots = new(StringComparer.Ordinal);

    /// <summary>The values, by root.</summary>
    public IReadOnlyDictionary<string, JsonElement> Roots => _roots;

    /// <summary>Sets a root other than <c>env</c>.</summary>
    /// <exception cref="ArgumentException">The root is <c>env</c>, which only <see cref="WithEnvironment"/> sets.</exception>
    public TemplateModel With(string root, JsonElement value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        if (root == VariableRoots.Environment)
        {
            throw new ArgumentException("The environment is set from the document's entries, so that no secret reaches a template.", nameof(root));
        }

        _roots[root] = value.Clone();
        return this;
    }

    /// <summary>Sets <c>env</c> to the plain entries of the document with their values; a secret entry is left out, whatever value is given.</summary>
    /// <param name="entries">The document's environment entries.</param>
    /// <param name="values">The values of the plain entries, by key; an entry without one takes its own <c>value</c>.</param>
    public TemplateModel WithEnvironment(IEnumerable<CanvasEnvironmentVariable> entries, IReadOnlyDictionary<string, string>? values = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var env = new JsonObject();
        foreach (var entry in entries.Where(e => !e.Secret))
        {
            var value = values is not null && values.TryGetValue(entry.Key, out var given) ? given : entry.Value;
            if (value is not null)
            {
                env[entry.Key] = value;
            }
        }

        _roots[VariableRoots.Environment] = JsonSerializer.SerializeToElement(env);
        return this;
    }
}

/// <summary>The roots of a reference that are scopes, not node ids (L03, section 2.2). No node may take one as its id.</summary>
public static class VariableRoots
{
    /// <summary>What the <c>begin</c> node writes once: the query, the user, the run.</summary>
    public const string System = "sys";

    /// <summary>The conversation variables the document declares.</summary>
    public const string Conversation = "conv";

    /// <summary>The environment entries.</summary>
    public const string Environment = "env";

    /// <summary>A loop's variables and index, inside its body.</summary>
    public const string Loop = "loop";

    /// <summary>The current item and its index, inside an iteration's body.</summary>
    public const string Item = "item";

    /// <summary>Every scope.</summary>
    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal) { System, Conversation, Environment, Loop, Item };

    /// <summary>The keys of <c>sys</c>, with their types: the moved ones and those Studio adds.</summary>
    public static IReadOnlyDictionary<string, string> SystemKeys { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["query"] = Prism.Studio.Nodes.NodeValueTypes.String,
        ["user_id"] = Prism.Studio.Nodes.NodeValueTypes.String,
        ["conversation_turns"] = Prism.Studio.Nodes.NodeValueTypes.Number,
        ["files"] = Prism.Studio.Nodes.NodeValueTypes.Array,
        ["history"] = Prism.Studio.Nodes.NodeValueTypes.Array,
        ["run_id"] = Prism.Studio.Nodes.NodeValueTypes.String,
        ["session_id"] = Prism.Studio.Nodes.NodeValueTypes.String,
        ["app"] = Prism.Studio.Nodes.NodeValueTypes.String,
        ["started_at"] = Prism.Studio.Nodes.NodeValueTypes.String,
    };
}
