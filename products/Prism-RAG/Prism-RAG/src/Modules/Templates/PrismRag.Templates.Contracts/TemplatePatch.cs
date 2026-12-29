using System.Text.Json.Nodes;

namespace PrismRag.Templates.Contracts;

/// <summary>
/// The merge of a template and a patch (L04, section 3): objects merge member by member, a list or a value replaces the
/// parent's, and a null member removes it. Inheritance, a dataset pin's overrides and a document's overrides all use it.
/// </summary>
public static class TemplatePatch
{
    /// <summary>The parent with the patch merged in; neither is changed.</summary>
    /// <param name="parent">The document patched.</param>
    /// <param name="patch">The patch.</param>
    public static JsonObject Apply(JsonObject parent, JsonObject patch)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(patch);
        var result = (JsonObject)parent.DeepClone();
        MergeInto(result, patch);
        return result;
    }

    private static void MergeInto(JsonObject target, JsonObject patch)
    {
        foreach (var (name, value) in patch)
        {
            if (value is null)
            {
                target.Remove(name);
            }
            else if (value is JsonObject child && target[name] is JsonObject existing)
            {
                MergeInto(existing, child);
            }
            else
            {
                target[name] = value.DeepClone();
            }
        }
    }
}
