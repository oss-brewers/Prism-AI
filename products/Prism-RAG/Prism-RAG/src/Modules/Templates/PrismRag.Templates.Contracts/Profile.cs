using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PrismRag.Templates.Contracts;

/// <summary>A place a profile's parameter is written: a template kind of the profile and a JSON Pointer into it.</summary>
/// <param name="Kind">The kind of the template the profile names.</param>
/// <param name="Pointer">Where in that template.</param>
public sealed record ProfileBindingTarget(TemplateKind Kind, string Pointer);

/// <summary>One template the profile names, with the values its parameters write into it.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Reference">The reference, with <c>{{parameter}}</c> substituted.</param>
/// <param name="Overrides">The values to write, by pointer. Empty when the template is used as it is.</param>
public sealed record ProfileTemplatePlan(TemplateKind Kind, string Reference, IReadOnlyDictionary<string, JsonNode?> Overrides)
{
    /// <summary>Whether applying the profile must create a tenant template that extends this one.</summary>
    public bool NeedsOverride => Overrides.Count > 0;
}

/// <summary>What applying a profile with given parameters does (design 04, section 12): its templates, the values written into them, and the problems found.</summary>
/// <param name="Parameters">The effective parameter values: those given, then the defaults.</param>
/// <param name="Templates">The templates the profile names, in the order ingestion, ontology, extraction, compilation, retrieval.</param>
/// <param name="Findings">Problems with the parameters (<c>profile.parameters_invalid</c>); empty when it can be applied.</param>
public sealed record ProfilePlan(IReadOnlyDictionary<string, JsonNode?> Parameters, IReadOnlyList<ProfileTemplatePlan> Templates, IReadOnlyList<TemplateFinding> Findings)
{
    /// <summary>The ingestion templates to pin on the dataset, in order.</summary>
    public IEnumerable<ProfileTemplatePlan> Ingestion => Templates.Where(t => t.Kind == TemplateKind.Ingestion);

    /// <summary>Whether it can be applied.</summary>
    public bool IsValid => Findings.Count == 0;
}

/// <summary>
/// A RAG profile (RAG-PRF-1 to RAG-PRF-7; design 04, section 12; L04, section 1.6): a whole architecture by reference,
/// with the parameters a user may set. A user interface renders <see cref="ParametersSchema"/> as a form; applying the
/// profile writes the values into the templates it names through <see cref="Bindings"/>.
/// </summary>
public sealed partial class ProfileModel
{
    private ProfileModel(JsonObject document)
    {
        Document = document;
        Architecture = Text(document, "architecture") ?? "custom";
        Summary = Text(document, "summary");
        Requires = Texts(document, "requires");
        ParametersSchema = document["parameters"] as JsonObject ?? new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
        Ingestion = Texts(document, "ingestion");
        Ontology = Text(document, "ontology");
        Extraction = Texts(document, "extraction");
        Compilation = Text(document, "compilation");
        Retrieval = Text(document, "retrieval");
        var bindings = new Dictionary<string, IReadOnlyList<ProfileBindingTarget>>(StringComparer.Ordinal);
        if (document["bindings"] is JsonObject b)
        {
            foreach (var (parameter, places) in b)
            {
                bindings[parameter] = places is JsonArray array
                    ? [.. array.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var t) ? ParseTarget(t) : null).OfType<ProfileBindingTarget>()]
                    : [];
            }
        }

        Bindings = bindings;
    }

    /// <summary>The resolved document.</summary>
    public JsonObject Document { get; }

    /// <summary>The architecture it builds: <c>naive</c>, <c>hybrid</c>, <c>graph</c>, <c>corrective</c>, <c>agentic</c>, <c>structured</c>, <c>wiki</c> or <c>custom</c>.</summary>
    public string Architecture { get; }

    /// <summary>A sentence that says what it is, for a gallery.</summary>
    public string? Summary { get; }

    /// <summary>What the datasets and the host must offer: <c>Graph</c>, <c>Communities</c>, <c>GraderModel</c>, <c>HostRetriever</c>, <c>RowProjection</c>, <c>WebSearch</c>.</summary>
    public IReadOnlyList<string> Requires { get; }

    /// <summary>The parameters, as a JSON Schema of an object.</summary>
    public JsonObject ParametersSchema { get; }

    /// <summary>The ingestion templates, in pin order.</summary>
    public IReadOnlyList<string> Ingestion { get; }

    /// <summary>The ontology, if any.</summary>
    public string? Ontology { get; }

    /// <summary>The extraction templates.</summary>
    public IReadOnlyList<string> Extraction { get; }

    /// <summary>The compilation template, if any.</summary>
    public string? Compilation { get; }

    /// <summary>The retrieval template.</summary>
    public string? Retrieval { get; }

    /// <summary>Where each parameter is written.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<ProfileBindingTarget>> Bindings { get; }

    /// <summary>The declared parameter names.</summary>
    public IEnumerable<string> ParameterNames => (ParametersSchema["properties"] as JsonObject)?.Select(p => p.Key) ?? [];

    /// <summary>Reads a profile from a resolved template document.</summary>
    /// <param name="document">The resolved document.</param>
    public static ProfileModel From(JsonObject document) => new(document ?? throw new ArgumentNullException(nameof(document)));

    /// <summary>
    /// The findings of the rules of the kind that need no store (TPL-651, TPL-652): the parameters are an object schema
    /// whose defaults are valid, and every placeholder and binding names a declared parameter.
    /// </summary>
    public IReadOnlyList<TemplateFinding> Validate()
    {
        var findings = new List<TemplateFinding>();
        if (Text(ParametersSchema, "type") is not (null or "object"))
        {
            findings.Add(new("TPL-651", "/parameters/type", "A profile's parameters are an object schema."));
        }

        foreach (var (name, schema) in Properties())
        {
            if (schema["default"] is { } value && Check(name, schema, value) is { } problem)
            {
                findings.Add(new("TPL-651", $"/parameters/properties/{Escape(name)}/default", $"The default of '{name}' is not valid: {problem}"));
            }
        }

        var declared = ParameterNames.ToHashSet(StringComparer.Ordinal);
        foreach (var (pointer, reference) in References())
        {
            foreach (Match placeholder in PlaceholderRegex().Matches(reference))
            {
                if (!declared.Contains(placeholder.Groups[1].Value))
                {
                    findings.Add(new("TPL-652", pointer, $"'{{{{{placeholder.Groups[1].Value}}}}}' names no declared parameter."));
                }
            }
        }

        foreach (var parameter in Bindings.Keys.Where(p => !declared.Contains(p)))
        {
            findings.Add(new("TPL-652", $"/bindings/{Escape(parameter)}", $"The binding names '{parameter}', which is not a declared parameter."));
        }

        if (Document["bindings"] is JsonObject raw)
        {
            foreach (var (parameter, places) in raw)
            {
                if (places is not JsonArray array)
                {
                    continue;
                }

                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is not JsonValue v || !v.TryGetValue<string>(out var text) || ParseTarget(text) is null)
                    {
                        findings.Add(new("TPL-652", $"/bindings/{Escape(parameter)}/{i}", "A binding is '<kind>:<JSON Pointer>', such as 'retrieval:/answer/model'."));
                    }
                }
            }
        }

        if (Ingestion.Count == 0)
        {
            findings.Add(new("TPL-653", "/ingestion", "A profile names at least one ingestion template."));
        }

        if (Retrieval is null)
        {
            findings.Add(new("TPL-653", "/retrieval", "A profile names its retrieval template."));
        }

        return findings;
    }

    /// <summary>
    /// The plan of applying the profile with the given parameter values: the values checked against the schema (with the
    /// defaults for those not given), the references with their placeholders substituted, and for each template the values
    /// its bindings write. A parameter whose value equals its default writes nothing, so that applying a built-in profile
    /// with its defaults creates no template.
    /// </summary>
    /// <param name="given">The values the user set; null or an empty object for all the defaults.</param>
    public ProfilePlan Plan(JsonObject? given)
    {
        var findings = new List<TemplateFinding>();
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        var properties = Properties().ToDictionary(p => p.Name, p => p.Schema, StringComparer.Ordinal);
        foreach (var (name, value) in given ?? [])
        {
            if (!properties.TryGetValue(name, out var schema))
            {
                findings.Add(new("profile.parameters_invalid", $"/{Escape(name)}", $"The profile has no parameter '{name}'."));
                continue;
            }

            if (Check(name, schema, value) is { } problem)
            {
                findings.Add(new("profile.parameters_invalid", $"/{Escape(name)}", problem));
                continue;
            }

            values[name] = value?.DeepClone();
        }

        foreach (var required in (ParametersSchema["required"] as JsonArray)?.OfType<JsonValue>().Select(v => v.ToString()) ?? [])
        {
            if (!values.ContainsKey(required) && properties.GetValueOrDefault(required)?["default"] is null)
            {
                findings.Add(new("profile.parameters_invalid", $"/{Escape(required)}", $"The parameter '{required}' is required."));
            }
        }

        var effective = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var (name, schema) in properties)
        {
            effective[name] = values.TryGetValue(name, out var value) ? value : schema["default"]?.DeepClone();
        }

        var changed = values.Where(pair => !JsonNode.DeepEquals(pair.Value, properties[pair.Key]["default"])).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        var plans = new List<ProfileTemplatePlan>();
        void Add(TemplateKind kind, string? reference)
        {
            if (reference is null)
            {
                return;
            }

            var overrides = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
            foreach (var (parameter, targets) in Bindings)
            {
                if (!changed.Contains(parameter))
                {
                    continue;
                }

                foreach (var target in targets.Where(t => t.Kind == kind))
                {
                    overrides[target.Pointer] = effective[parameter]?.DeepClone();
                }
            }

            plans.Add(new(kind, Substitute(reference, effective), overrides));
        }

        foreach (var reference in Ingestion)
        {
            Add(TemplateKind.Ingestion, reference);
        }

        Add(TemplateKind.Ontology, Ontology);
        foreach (var reference in Extraction)
        {
            Add(TemplateKind.Extraction, reference);
        }

        Add(TemplateKind.Compilation, Compilation);
        Add(TemplateKind.Retrieval, Retrieval);
        return new ProfilePlan(effective, plans, findings);
    }

    /// <summary>A copy of a template document with the plan's values written at their pointers (objects are created on the way).</summary>
    /// <param name="template">The template the profile names.</param>
    /// <param name="overrides">The values, by pointer.</param>
    public static JsonObject ApplyOverrides(JsonObject template, IReadOnlyDictionary<string, JsonNode?> overrides)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(overrides);
        var copy = (JsonObject)template.DeepClone();
        foreach (var (pointer, value) in overrides)
        {
            var tokens = pointer.TrimStart('/').Split('/').Select(t => t.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)).ToArray();
            var node = copy;
            for (var i = 0; i < tokens.Length - 1; i++)
            {
                if (node[tokens[i]] is not JsonObject next)
                {
                    next = new JsonObject();
                    node[tokens[i]] = next;
                }

                node = next;
            }

            node[tokens[^1]] = value?.DeepClone();
        }

        return copy;
    }

    private IEnumerable<(string Name, JsonObject Schema)> Properties() =>
        (ParametersSchema["properties"] as JsonObject)?.Where(p => p.Value is JsonObject).Select(p => (p.Key, (JsonObject)p.Value!)) ?? [];

    private IEnumerable<(string Pointer, string Reference)> References()
    {
        for (var i = 0; i < Ingestion.Count; i++)
        {
            yield return ($"/ingestion/{i}", Ingestion[i]);
        }

        for (var i = 0; i < Extraction.Count; i++)
        {
            yield return ($"/extraction/{i}", Extraction[i]);
        }

        foreach (var (member, value) in new[] { ("ontology", Ontology), ("compilation", Compilation), ("retrieval", Retrieval) })
        {
            if (value is not null)
            {
                yield return ($"/{member}", value);
            }
        }
    }

    /// <summary>A value checked against a parameter's schema: its type, enumeration, bounds and length. Null when valid.</summary>
    private static string? Check(string name, JsonObject schema, JsonNode? value)
    {
        var kind = value?.GetValueKind() ?? JsonValueKind.Null;
        var type = Text(schema, "type");
        var typeOk = type switch
        {
            null => true,
            "string" => kind == JsonValueKind.String,
            "number" => kind == JsonValueKind.Number,
            "integer" => kind == JsonValueKind.Number && Number(value!) is var d && Math.Abs(d % 1) < double.Epsilon,
            "boolean" => kind is JsonValueKind.True or JsonValueKind.False,
            "object" => kind == JsonValueKind.Object,
            "array" => kind == JsonValueKind.Array,
            _ => true,
        };
        if (!typeOk)
        {
            return $"'{name}' must be of type {type}.";
        }

        if (schema["enum"] is JsonArray options && !options.Any(option => JsonNode.DeepEquals(option, value)))
        {
            return $"'{name}' must be one of {string.Join(", ", options.Select(o => o?.ToJsonString()))}.";
        }

        if (kind == JsonValueKind.Number)
        {
            var number = Number(value!);
            if (schema["minimum"] is JsonValue min && number < Number(min))
            {
                return $"'{name}' must be at least {Number(min).ToString(CultureInfo.InvariantCulture)}.";
            }

            if (schema["maximum"] is JsonValue max && number > Number(max))
            {
                return $"'{name}' must be at most {Number(max).ToString(CultureInfo.InvariantCulture)}.";
            }
        }

        if (kind == JsonValueKind.String && schema["maxLength"] is JsonValue maxLength && value!.GetValue<string>().Length > Number(maxLength))
        {
            return $"'{name}' must be at most {Number(maxLength).ToString(CultureInfo.InvariantCulture)} characters.";
        }

        return null;
    }

    private static double Number(JsonNode node) => double.Parse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);

    private static string Substitute(string reference, Dictionary<string, JsonNode?> values) =>
        PlaceholderRegex().Replace(reference, match => values.TryGetValue(match.Groups[1].Value, out var value) && value is JsonValue v && v.TryGetValue<string>(out var text) ? text : match.Value);

    private static ProfileBindingTarget? ParseTarget(string text)
    {
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || colon == text.Length - 1 || text[colon + 1] != '/' || !TemplateKinds.TryParse(text[..colon], out var kind) || kind == TemplateKind.Profile)
        {
            return null;
        }

        return new ProfileBindingTarget(kind, text[(colon + 1)..]);
    }

    private static string Escape(string token) => token.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    private static string? Text(JsonObject? obj, string member) => obj?[member] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string[] Texts(JsonObject obj, string member) =>
        obj[member] is JsonArray array ? [.. array.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var t) ? t : null).OfType<string>()] : [];

    [GeneratedRegex(@"\{\{\s*([A-Za-z][A-Za-z0-9_]*)\s*\}\}")]
    private static partial Regex PlaceholderRegex();
}
