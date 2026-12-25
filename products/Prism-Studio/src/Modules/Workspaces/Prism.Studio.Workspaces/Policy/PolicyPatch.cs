using System.Text.Json.Nodes;

namespace Prism.Studio.Workspaces.Policy;

/// <summary>The difference of two versions of a policy as a JSON Patch (RFC 6902), for the audit record <c>studio.policy.changed</c> (L08, section 7):
/// an object is compared member by member; anything else is replaced whole.</summary>
public static class PolicyPatch
{
    /// <summary>The operations that turn <paramref name="before"/> into <paramref name="after"/>, as a JSON array.</summary>
    public static JsonArray Diff(JsonNode? before, JsonNode? after)
    {
        var operations = new JsonArray();
        Walk(before, after, string.Empty, operations);
        return operations;
    }

    private static void Walk(JsonNode? before, JsonNode? after, string path, JsonArray operations)
    {
        if (before is JsonObject a && after is JsonObject b)
        {
            foreach (var (name, value) in a.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var at = $"{path}/{Escape(name)}";
                if (!b.TryGetPropertyValue(name, out var other))
                {
                    operations.Add(new JsonObject { ["op"] = "remove", ["path"] = at });
                }
                else
                {
                    Walk(value, other, at, operations);
                }
            }

            foreach (var (name, value) in b.Where(p => !a.ContainsKey(p.Key)).OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                operations.Add(new JsonObject { ["op"] = "add", ["path"] = $"{path}/{Escape(name)}", ["value"] = value?.DeepClone() });
            }

            return;
        }

        if (!JsonNode.DeepEquals(before, after))
        {
            operations.Add(before is null && path.Length > 0
                ? new JsonObject { ["op"] = "add", ["path"] = path, ["value"] = after?.DeepClone() }
                : new JsonObject { ["op"] = "replace", ["path"] = path, ["value"] = after?.DeepClone() });
        }
    }

    private static string Escape(string name) => name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
}
