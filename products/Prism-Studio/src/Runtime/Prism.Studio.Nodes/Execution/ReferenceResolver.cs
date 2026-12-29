using System.Text.Json;

using Prism.Studio.Canvas;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;

namespace Prism.Studio.Nodes.Execution;

/// <summary>
/// Resolves the references of a node's configuration at run time (design document 04, sections 4 and 5.1). A text that
/// is one reference alone takes the referenced value with its type; a text with references or tags is rendered as a
/// template to text; any other value is kept. A reference to something that has no value resolves to null, and renders as
/// nothing, except an environment variable, which must have one: a missing credential fails the node rather than sending
/// a request without it.
/// </summary>
/// <param name="variables">The run's variables.</param>
/// <param name="environment">The values of the environment, in memory only.</param>
/// <param name="placement">Where the node stands, for <c>loop</c>, <c>item</c> and the defaults of conversation variables; null outside a canvas.</param>
/// <param name="renderer">The template renderer.</param>
public sealed class ReferenceResolver(VariableStore variables, EnvironmentVariables environment, CanvasNodePlacement? placement, TemplateRenderer renderer)
{
    private static readonly JsonElement _null = JsonSerializer.SerializeToElement<object?>(null);

    /// <summary>A configuration value with its references resolved and its templates rendered.</summary>
    public async ValueTask<JsonElement> ResolveValueAsync(JsonElement value, CancellationToken cancellationToken)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                return await ResolveTextAsync(value.GetString()!, cancellationToken).ConfigureAwait(false);
            case JsonValueKind.Object:
                var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var property in value.EnumerateObject())
                {
                    properties[property.Name] = await ResolveValueAsync(property.Value, cancellationToken).ConfigureAwait(false);
                }

                return JsonSerializer.SerializeToElement(properties);
            case JsonValueKind.Array:
                var items = new List<JsonElement>();
                foreach (var item in value.EnumerateArray())
                {
                    items.Add(await ResolveValueAsync(item, cancellationToken).ConfigureAwait(false));
                }

                return JsonSerializer.SerializeToElement(items);
            default:
                return value;
        }
    }

    /// <summary>A text resolved: the value of the reference it consists of, the template rendered, or the text itself.</summary>
    /// <exception cref="TemplateException">The text is a malformed template, or rendering it goes past a limit.</exception>
    public async ValueTask<JsonElement> ResolveTextAsync(string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parsed = ReferenceParser.Parse(text);
        if (!parsed.IsTemplate)
        {
            return JsonSerializer.SerializeToElement(text);
        }

        if (parsed.Errors.Count > 0)
        {
            throw new TemplateException(TemplateException.SyntaxCode, $"The reference at {parsed.Errors[0].Position} is malformed: {parsed.Errors[0].Message}");
        }

        if (parsed.Whole is { } whole)
        {
            return await ResolveAsync(whole, cancellationToken).ConfigureAwait(false);
        }

        return JsonSerializer.SerializeToElement(await RenderAsync(text, parsed, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Renders a template to text.</summary>
    /// <exception cref="TemplateException">The template is malformed, or rendering it goes past a limit.</exception>
    public ValueTask<string> RenderAsync(string template, CancellationToken cancellationToken) => RenderAsync(template, ReferenceParser.Parse(template), cancellationToken);

    /// <summary>The value of a reference; JSON null when it has none.</summary>
    /// <exception cref="VariableNotFoundException">The reference names an environment variable that has no value.</exception>
    public async ValueTask<JsonElement> ResolveAsync(VariableReference reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var (root, consumed) = await RootAsync(reference, cancellationToken).ConfigureAwait(false);
        return Navigate(root, reference.Path.Skip(consumed));
    }

    private async ValueTask<string> RenderAsync(string template, ParsedText parsed, CancellationToken cancellationToken)
    {
        var model = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var group in parsed.References.GroupBy(reference => reference.Root, StringComparer.Ordinal))
        {
            model[group.Key] = await ModelAsync(group.Key, group, cancellationToken).ConfigureAwait(false);
        }

        return await renderer.RenderAsync(template, model, cancellationToken).ConfigureAwait(false);
    }

    // The value a template sees under a root: a scope as an object of the variables it references, a node's outputs, an item.
    private async ValueTask<JsonElement> ModelAsync(string root, IEnumerable<VariableReference> references, CancellationToken cancellationToken)
    {
        if (root is VariableScopes.System or VariableScopes.Conversation or VariableScopes.Environment or VariableScopes.Loop)
        {
            var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var reference in references.Where(reference => reference.Name is not null).DistinctBy(reference => reference.Name, StringComparer.Ordinal))
            {
                values[reference.Name!] = (await RootAsync(reference, cancellationToken).ConfigureAwait(false)).Value;
            }

            return JsonSerializer.SerializeToElement(values);
        }

        return (await RootAsync(references.First(), cancellationToken).ConfigureAwait(false)).Value;
    }

    // The value a reference starts from, and how many segments of its path that took.
    private async ValueTask<(JsonElement Value, int Consumed)> RootAsync(VariableReference reference, CancellationToken cancellationToken)
    {
        switch (reference.Root)
        {
            case VariableScopes.Environment:
                if (reference.Name is not { } key)
                {
                    return (_null, 0);
                }

                return environment.TryGet(key, out var text)
                    ? (JsonSerializer.SerializeToElement(text), 1)
                    : throw new VariableNotFoundException(VariableScopes.Environment, key);
            case VariableScopes.System:
                return (await ScopeAsync(VariableScopes.System, reference.Name, null, cancellationToken).ConfigureAwait(false), 1);
            case VariableScopes.Conversation:
                var declared = placement?.Document.Variables.Conversation.FirstOrDefault(variable => variable.Key == reference.Name);
                return (await ScopeAsync(VariableScopes.Conversation, reference.Name, declared, cancellationToken).ConfigureAwait(false), 1);
            case VariableScopes.Loop:
                return placement?.LoopNodeId is { } loop
                    ? (await ScopeAsync(VariableScopes.LoopOf(loop), reference.Name, null, cancellationToken).ConfigureAwait(false), 1)
                    : (_null, 1);
            case VariableScopes.Item:
                return placement?.ItemNodeId is { } iteration
                    ? (await ScopeAsync(VariableScopes.ItemOf(iteration), VariableScopes.ItemKey, null, cancellationToken).ConfigureAwait(false), 0)
                    : (_null, 0);
            default:
                return (await variables.GetOutputsAsync(reference.Root, cancellationToken).ConfigureAwait(false) ?? _null, 0);
        }
    }

    private async ValueTask<JsonElement> ScopeAsync(string scope, string? key, CanvasVariable? declared, CancellationToken cancellationToken)
    {
        if (key is null)
        {
            return _null;
        }

        if (await variables.GetAsync(scope, key, cancellationToken).ConfigureAwait(false) is { } value)
        {
            return value;
        }

        return declared is null ? _null : declared.Default ?? VariableStore.DefaultOf(declared.Type);
    }

    private static JsonElement Navigate(JsonElement value, IEnumerable<PathSegment> path)
    {
        foreach (var segment in path)
        {
            switch (segment)
            {
                case PropertySegment property when value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property.Name, out var next):
                    value = next;
                    break;
                case IndexSegment index when value.ValueKind == JsonValueKind.Array && index.Index < value.GetArrayLength():
                    value = value[index.Index];
                    break;
                case PropertySegment { Name: "size" } when value.ValueKind == JsonValueKind.Array:
                    value = JsonSerializer.SerializeToElement(value.GetArrayLength());
                    break;
                default:
                    return _null;
            }
        }

        return value;
    }
}
