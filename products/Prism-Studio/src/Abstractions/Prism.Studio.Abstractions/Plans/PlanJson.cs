using System.Text.Json;
using System.Text.Json.Serialization;

namespace Prism.Studio.Plans;

/// <summary>How plans are written and read (design 04, section 2): camel-case names, enums as camel-case strings, nulls left out. The
/// canonical form (L03, section 1) is computed over this JSON, so the property names here are part of every artefact's identity.</summary>
public static class PlanJson
{
    /// <summary>The options of every plan.</summary>
    public static JsonSerializerOptions Options { get; } = Create();

    /// <summary>An empty JSON object: the value of an optional JSON property that was not given, since an unset JSON element cannot be written.</summary>
    public static JsonElement EmptyObject { get; } = JsonElement.Parse("{}");

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
