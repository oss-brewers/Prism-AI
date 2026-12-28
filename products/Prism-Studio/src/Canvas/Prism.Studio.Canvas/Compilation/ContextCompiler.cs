using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Plans;

namespace Prism.Studio.Canvas.Compilation;

/// <summary>What the context compiler gives: the plan the publication sends to Prism-RAG, and where each part of its templates came from, for
/// pass 7 to land Prism-RAG's findings on the nodes (T10.3).</summary>
/// <param name="Plan">The plan.</param>
/// <param name="Origins">Where the templates' parts came from, by their index in <see cref="ContextPlan.Templates"/>.</param>
public sealed record ContextCompilation(ContextPlan Plan, IReadOnlyList<TemplateOrigin> Origins);

/// <summary>The context compiler (T10.3; L04, section 6): a context layer to the templates, requests and pins of a <see cref="ContextPlan"/>, by the
/// table of L04, section 6. It writes template documents in the form <c>prism.rag/1.0</c> and never interprets them: a plugin's settings, a
/// function's reference and a model target are copied as the canvas holds them, and nothing of Prism-RAG is referenced.</summary>
/// <remarks>
/// <para>What each node gives:</para>
/// <list type="bullet">
/// <item><c>dataset</c>: a <see cref="DatasetRequest"/> by its name, with its embedding model.</item>
/// <item><c>source</c>: a <see cref="SourceRequest"/> for each dataset it feeds; uploads need none.</item>
/// <item><c>route</c> and the stages after it (or a dataset with stages and no route): one ingestion template, <c>&lt;design&gt;-&lt;node id&gt;</c>,
/// with <c>match</c> from the route's rule, a stage for each stage node, a plugin with the settings the canvas holds under the plugin's id
/// (<c>config[config.parser]</c>), and <c>apply</c> from the functions attached to the stage.</item>
/// <item><c>extract</c>: one extraction template, with the schema of its field list (or the schema it holds), the skill at its pinned version,
/// <c>map</c>, <c>tools</c> and <c>validate</c> from its functions, and the model.</item>
/// <item><c>compile</c>: one compilation template; <c>strategy</c> with its <c>answer-settings</c>: one retrieval template.</item>
/// <item><c>memory</c>: a <see cref="MemoryRequest"/>; each catalogue skill named, a <see cref="SkillPackage"/>; each dataset's routes in the order
/// they are tried, a <see cref="DatasetPin"/>.</item>
/// </list>
/// <para>A node that makes a template may name it (<c>config.name</c>), and may hold, under <c>config.extra</c>, members the canvas has no field
/// for, merged over its template last: the importer puts there what of a template it could not draw, so that any template is drawn back.
/// Routes are tried in the order of their node ids, as <c>CNV-232</c> judges which is last. The functions of a stage or an extraction are
/// in the order of their node ids. Templates are sent extraction first, then compilation, ingestion and retrieval, each in node id order.</para>
/// </remarks>
public sealed class ContextCompiler : IDesignCompiler, IContextTemplateCompiler
{
    /// <summary>The design slug pass 7 names templates with when it is not given.</summary>
    public const string DefaultDesign = "layer";

    /// <inheritdoc />
    public CanvasKind Kind => CanvasKind.Context;

    /// <summary>Compiles a context layer: no artefact, since a context layer has nothing for the runtime pack to build; the plan is
    /// <see cref="CompilationResult.Context"/>. A skill the resolver did not give is its defect: <see cref="InvalidOperationException"/>.</summary>
    public CompilationResult Compile(CompilationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new CompilationResult([], []) { Context = Plan(input) };
    }

    /// <summary>The plan of a context layer, with the origins of its templates.</summary>
    public static ContextCompilation Plan(CompilationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new Builder(input.Document, input.DesignSlug, input.References).Build();
    }

    /// <summary>The plan of a draft, before any resolution: as <see cref="Plan(CompilationInput)"/>, with a catalogue skill named unpinned and sent
    /// with no package. What pass 7 validates and a draft's trials run.</summary>
    public static ContextCompilation Draft(CanvasDocument document, string design)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(design);
        return new Builder(document, design, references: null).Build();
    }

    /// <inheritdoc />
    public ContextTemplates Compile(CanvasDocument document) => Compile(document, DefaultDesign);

    /// <inheritdoc />
    public ContextTemplates Compile(CanvasDocument document, string design)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(design);
        if (document.Kind != CanvasKind.Context)
        {
            return ContextTemplates.None;
        }

        var compiled = Draft(document, design);
        return new ContextTemplates(compiled.Plan.Templates, compiled.Origins);
    }

    /// <summary>The operators of a route's rule and the metadata filter's operator each one is.</summary>
    internal static IReadOnlyDictionary<string, string> Operators { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["equals"] = "=",
        ["not_equals"] = "≠",
        ["contains"] = "contains",
        ["not_contains"] = "not contains",
        ["starts_with"] = "starts with",
        ["ends_with"] = "ends with",
        ["in"] = "in",
        ["not_in"] = "not in",
        ["gt"] = ">",
        ["gte"] = "≥",
        ["lt"] = "<",
        ["lte"] = "≤",
        ["is_empty"] = "is empty",
        ["is_not_empty"] = "is not empty",
    };

    /// <summary>The citation rules of an answer that each of <c>answer-settings</c>' choices stands for.</summary>
    internal static IReadOnlyDictionary<string, string> Citations { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["inline"] = """{"markers":true}""",
        ["footnotes"] = """{"inline":false,"markers":true}""",
        ["none"] = """{"markers":false}""",
    };

    internal const string MediaType = "{{item.mediaType}}";
    internal const string Path = "{{item.path}}";
    internal const string MetadataPrefix = "{{item.metadata.";

    /// <summary>A stage's place in the order of stages: 1 for <c>parse</c> to 7 for <c>index</c>; 0 for a stage Studio does not know.</summary>
    public static int StageOrder(string stage)
    {
        var index = Stages.ToList().IndexOf(stage);
        return index + 1;
    }

    /// <summary>True for a skill a context layer names that is Prism-RAG's own, not one of Studio's catalogue: a reference with <c>/</c> or <c>@</c>, such
    /// as <c>builtin/claims</c>. It is written into the template as it is, and neither resolved nor packaged.</summary>
    public static bool IsPrismRagSkill(string skill)
    {
        ArgumentNullException.ThrowIfNull(skill);
        return skill.Contains('/', StringComparison.Ordinal) || skill.Contains('@', StringComparison.Ordinal);
    }

    /// <summary>The fields of a <c>strategy</c> node that are not a strategy's settings.</summary>
    internal static IReadOnlySet<string> StrategyFields { get; } = new HashSet<string>(StringComparer.Ordinal) { "strategy", "datasets", "topK", "settings", "name", "extra" };

    /// <summary>The stage node types, in the order of the stages.</summary>
    internal static IReadOnlyList<string> Stages { get; } = ["parse", "chunk", "enrich", "extract", "compile", "embed", "index"];

    /// <summary>One compilation of one document: the nodes and edges looked up once.</summary>
    internal sealed class Builder
    {
        private readonly CanvasDocument _document;
        private readonly string _design;
        private readonly ResolvedReferences? _references;
        private readonly Dictionary<string, CanvasNode> _byId = new(StringComparer.Ordinal);
        private readonly List<(TemplateDocument Template, List<(string Pointer, string Node, string NodePointer)> Origins, string Order)> _templates = [];

        public Builder(CanvasDocument document, string design, ResolvedReferences? references)
        {
            _document = document;
            _design = design;
            _references = references;
            foreach (var node in document.Nodes)
            {
                _byId.TryAdd(node.Id, node);
            }
        }

        private IEnumerable<CanvasNode> Of(string type) => _document.Nodes.Where(n => n.Type == type).DistinctBy(n => n.Id).OrderBy(n => n.Id, StringComparer.Ordinal);

        private IEnumerable<CanvasNode> Neighbours(string id) =>
            _document.Edges.Where(e => e.From == id).Select(e => e.To).Concat(_document.Edges.Where(e => e.To == id).Select(e => e.From))
                .Distinct(StringComparer.Ordinal).Select(n => _byId.GetValueOrDefault(n)).OfType<CanvasNode>();

        private IEnumerable<CanvasNode> Successors(string id) =>
            _document.Edges.Where(e => e.From == id).Select(e => _byId.GetValueOrDefault(e.To)).OfType<CanvasNode>().DistinctBy(n => n.Id);

        public ContextCompilation Build()
        {
            var datasets = Of("dataset").ToList();
            var plan = new ContextPlan
            {
                Binding = Text(_document.Settings, "binding") ?? string.Empty,
                Datasets = [.. datasets.Select(d => new DatasetRequest(DatasetName(d)) { EmbeddingModel = Model(d.Config, "embedding", "embedding") })
                    .DistinctBy(d => d.Name).OrderBy(d => d.Name, StringComparer.Ordinal)],
                Sources = [.. Sources()],
                Memories = [.. Of("memory").Select(Memory)],
                Skills = [.. Skills()],
            };

            foreach (var node in Of("extract").Where(n => Text(n.Config, "template") is null))
            {
                Add(Extraction(node), "0" + node.Id);
            }

            foreach (var node in Of("compile").Where(n => Text(n.Config, "template") is null))
            {
                Add(Compilation(node), "1" + node.Id);
            }

            var pins = new List<DatasetPin>();
            var ingested = new HashSet<string>(StringComparer.Ordinal);
            foreach (var dataset in datasets.OrderBy(d => DatasetName(d), StringComparer.Ordinal).ThenBy(d => d.Id, StringComparer.Ordinal))
            {
                var names = new List<string>();
                var routes = Successors(dataset.Id).Where(n => n.Type == "route").ToList();
                if (routes.Count == 0 && Chain(dataset.Id).Count > 0)
                {
                    routes = [dataset];
                }

                foreach (var route in routes.OrderBy(r => r.Id, StringComparer.Ordinal))
                {
                    if (route.Type == "route" && Text(route.Config, "template") is { } existing)
                    {
                        names.Add(existing);
                        continue;
                    }

                    names.Add(TemplateName(route));
                    if (ingested.Add(route.Id))
                    {
                        Add(Ingestion(route), "2" + route.Id);
                    }
                }

                if (names.Count > 0 && pins.All(p => p.Dataset != DatasetName(dataset)))
                {
                    pins.Add(new DatasetPin(DatasetName(dataset)) { Templates = names });
                }
            }

            // A route no dataset feeds is still a template: what Prism-RAG would say of it lands on it.
            foreach (var route in Of("route").Where(r => !ingested.Contains(r.Id) && Text(r.Config, "template") is null))
            {
                Add(Ingestion(route), "2" + route.Id);
            }

            foreach (var strategy in Of("strategy"))
            {
                Add(Retrieval(strategy), "3" + strategy.Id);
            }

            var ordered = _templates.OrderBy(t => t.Order, StringComparer.Ordinal).ToList();
            var origins = new List<TemplateOrigin>();
            for (var i = 0; i < ordered.Count; i++)
            {
                origins.AddRange(ordered[i].Origins.Select(o => new TemplateOrigin(i, o.Pointer, o.Node, o.NodePointer)));
            }

            return new ContextCompilation(plan with { Templates = [.. ordered.Select(t => t.Template)], Pins = pins }, origins);
        }

        private void Add((TemplateDocument Template, List<(string, string, string)> Origins) made, string order) => _templates.Add((made.Template, made.Origins, order));

        // ---- names ----

        private static string DatasetName(CanvasNode dataset) => Text(dataset.Config, "dataset") is { Length: > 0 } name ? name : dataset.Id;

        /// <summary>The name of the template a node makes: the builder's, or <c>&lt;design&gt;-&lt;node id&gt;</c>.</summary>
        internal string TemplateName(CanvasNode node) =>
            Text(node.Config, "name") is { Length: > 0 } name ? name
            : node.Config.ValueKind == JsonValueKind.Object && node.Config.TryGetProperty("extra", out var extra) && Text(extra, "name") is { Length: > 0 } named ? named
            : TemplateForm.Name(_design, node.Id);

        // ---- ingestion ----

        /// <summary>The stage nodes after a route, in the order they follow it: each next one the lowest id among the successors that are stages.</summary>
        internal List<CanvasNode> Chain(string start)
        {
            var chain = new List<CanvasNode>();
            var seen = new HashSet<string>(StringComparer.Ordinal) { start };
            for (var at = start; ;)
            {
                var next = Successors(at).Where(n => Stages.Contains(n.Type) && !seen.Contains(n.Id)).OrderBy(n => n.Id, StringComparer.Ordinal).FirstOrDefault();
                if (next is null)
                {
                    return chain;
                }

                seen.Add(next.Id);
                chain.Add(next);
                at = next.Id;
            }
        }

        internal (TemplateDocument, List<(string, string, string)>) Ingestion(CanvasNode route)
        {
            var origins = new List<(string, string, string)> { (string.Empty, route.Id, string.Empty) };
            var body = Head("ingestion", TemplateName(route));
            if (route.Type == "route" && route.Config.ValueKind == JsonValueKind.Object && route.Config.TryGetProperty("match", out var rule) && rule.ValueKind == JsonValueKind.Object)
            {
                body["match"] = Match(rule);
                origins.Add(("/match", route.Id, string.Empty));
            }

            var stages = new JsonObject();
            foreach (var node in Chain(route.Id))
            {
                var at = "/stages/" + node.Type;
                origins.Add((at, node.Id, node.Type is "embed" or "index" ? "/config" : string.Empty));
                switch (node.Type)
                {
                    case "parse":
                    case "chunk":
                        var stage = Plugin(node, node.Type == "parse" ? "parser" : "chunker", at, origins);
                        Apply(node, stage, at, origins);
                        stages[node.Type] = stage;
                        break;
                    case "enrich":
                        var enrichers = new JsonArray();
                        if (Text(node.Config, "enricher") is not null)
                        {
                            var first = Plugin(node, "enricher", at + "/0", origins);
                            Apply(node, first, at + "/0", origins);
                            enrichers.Add(first);
                        }

                        foreach (var (more, i) in Items(node.Config, "enrichers").Select((m, i) => (m, i)))
                        {
                            origins.Add((at + "/" + enrichers.Count.ToString(CultureInfo.InvariantCulture), node.Id, "/config/enrichers/" + i.ToString(CultureInfo.InvariantCulture)));
                            enrichers.Add(more);
                        }

                        stages["enrich"] = enrichers;
                        break;
                    case "extract":
                        var extractions = new JsonArray
                        {
                            Text(node.Config, "template") ?? TemplateName(node)
                        };
                        foreach (var (also, i) in Strings(node.Config, "also").Select((a, i) => (a, i)))
                        {
                            origins.Add((at + "/" + extractions.Count.ToString(CultureInfo.InvariantCulture), node.Id, "/config/also/" + i.ToString(CultureInfo.InvariantCulture)));
                            extractions.Add(also);
                        }

                        stages["extract"] = extractions;
                        break;
                    case "compile":
                        stages["compile"] = Text(node.Config, "template") ?? TemplateName(node);
                        break;
                    default:
                        // embed and index: the node's configuration is the stage's.
                        var copied = Copy(node.Config);
                        Apply(node, copied, at, origins);
                        stages[node.Type] = copied;
                        break;
                }
            }

            body["stages"] = stages;
            Extra(route, body, origins);
            return (new TemplateDocument("ingestion", TemplateName(route), Element(body)), origins);
        }

        /// <summary>A route's rule as the <c>match</c> of a template, leaving out what a <c>match</c> cannot say (<c>CNV-234</c>
        /// reports it).</summary>
        internal static JsonObject Match(JsonElement rule) => Match(rule, []);

        /// <summary>A route's rule as the <c>match</c> of a template: <c>{{item.mediaType}}</c> equal to a text or in a list of texts gives
        /// <c>mediaTypes</c>, <c>{{item.path}}</c> matching the pattern of a glob gives <c>path</c>, and <c>{{item.metadata.&lt;key&gt;}}</c> a
        /// metadata condition, in <c>all</c> when the rule's <c>all</c> holds it and in <c>any</c> when one group of <c>any</c> there does (or the
        /// rule is that group). Each part of the rule a <c>match</c> cannot say (another value, operator or nesting, a second media type or path
        /// condition, one of them under <c>any</c>, a second group of <c>any</c>) is left out, and its pointer in the rule added to
        /// <paramref name="unexpressed"/>.</summary>
        internal static JsonObject Match(JsonElement rule, List<string> unexpressed)
        {
            var match = new JsonObject();
            var types = new JsonArray();
            var all = new JsonArray();
            var any = new JsonArray();
            var typed = false;
            void Leaf(JsonElement leaf, string at, bool inAny)
            {
                var left = Text(leaf, "left");
                var op = Text(leaf, "operator");
                leaf.TryGetProperty("right", out var right);
                if (!inAny && !typed && left == MediaType && op == "equals" && right.ValueKind == JsonValueKind.String)
                {
                    typed = true;
                    types.Add(right.GetString());
                }
                else if (!inAny && !typed && left == MediaType && op == "in" && right.ValueKind == JsonValueKind.Array && right.GetArrayLength() > 0
                         && right.EnumerateArray().All(t => t.ValueKind == JsonValueKind.String))
                {
                    typed = true;
                    foreach (var type in right.EnumerateArray())
                    {
                        types.Add(type.GetString());
                    }
                }
                else if (!inAny && !match.ContainsKey("path") && left == Path && op == "matches" && right.ValueKind == JsonValueKind.String
                         && TemplateForm.GlobOf(right.GetString()!) is { } glob)
                {
                    match["path"] = glob;
                }
                else if (left is not null && left.StartsWith(MetadataPrefix, StringComparison.Ordinal) && left.EndsWith("}}", StringComparison.Ordinal)
                         && left.Length > MetadataPrefix.Length + 2 && op is not null && Operators.TryGetValue(op, out var filter))
                {
                    var condition = new JsonObject { ["key"] = left[MetadataPrefix.Length..^2], ["operator"] = filter };
                    if (right.ValueKind != JsonValueKind.Undefined)
                    {
                        condition["value"] = JsonNode.Parse(right.GetRawText());
                    }

                    (inAny ? any : all).Add(condition);
                }
                else
                {
                    unexpressed.Add(at);
                }
            }

            static bool IsLeaf(JsonElement item) => item.ValueKind == JsonValueKind.Object && !item.TryGetProperty("all", out _) && !item.TryGetProperty("any", out _);
            void Group(JsonElement items, string at, bool inAny)
            {
                foreach (var (item, i) in items.EnumerateArray().Select((item, i) => (item, i)))
                {
                    var here = at + "/" + i.ToString(CultureInfo.InvariantCulture);
                    if (IsLeaf(item))
                    {
                        Leaf(item, here, inAny);
                    }
                    else
                    {
                        unexpressed.Add(here);
                    }
                }
            }

            if (rule.ValueKind != JsonValueKind.Object)
            {
                unexpressed.Add(string.Empty);
            }
            else if (rule.TryGetProperty("all", out var top) && top.ValueKind == JsonValueKind.Array)
            {
                var grouped = false;
                foreach (var (item, i) in top.EnumerateArray().Select((item, i) => (item, i)))
                {
                    var here = "/all/" + i.ToString(CultureInfo.InvariantCulture);
                    if (IsLeaf(item))
                    {
                        Leaf(item, here, inAny: false);
                    }
                    else if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("all", out var nested) && nested.ValueKind == JsonValueKind.Array)
                    {
                        Group(nested, here + "/all", inAny: false);
                    }
                    else if (!grouped && item.ValueKind == JsonValueKind.Object && item.TryGetProperty("any", out var group) && group.ValueKind == JsonValueKind.Array)
                    {
                        grouped = true;
                        Group(group, here + "/any", inAny: true);
                    }
                    else
                    {
                        unexpressed.Add(here);
                    }
                }
            }
            else if (rule.TryGetProperty("any", out var either) && either.ValueKind == JsonValueKind.Array)
            {
                // One condition under any is that condition; more are a metadata group of any.
                Group(either, "/any", inAny: either.GetArrayLength() > 1);
            }
            else if (IsLeaf(rule) && rule.TryGetProperty("left", out _))
            {
                Leaf(rule, string.Empty, inAny: false);
            }
            else
            {
                unexpressed.Add(string.Empty);
            }

            if (types.Count > 0)
            {
                match["mediaTypes"] = types;
            }

            if (all.Count > 0 || any.Count > 0)
            {
                var metadata = new JsonObject();
                if (all.Count > 0)
                {
                    metadata["all"] = all;
                }

                if (any.Count > 0)
                {
                    metadata["any"] = any;
                }

                match["metadata"] = metadata;
            }

            return match;
        }

        /// <summary>A stage that names a plugin: the plugin's id, then the settings the canvas holds under it.</summary>
        private static JsonObject Plugin(CanvasNode node, string chooser, string at, List<(string, string, string)> origins)
        {
            var stage = new JsonObject();
            if (Text(node.Config, chooser) is not { } id)
            {
                return stage;
            }

            stage[chooser] = id;
            origins.Add((at + "/" + chooser, node.Id, "/config/" + chooser));
            if (node.Config.TryGetProperty(id, out var settings) && settings.ValueKind == JsonValueKind.Object && id != chooser)
            {
                foreach (var setting in settings.EnumerateObject().Where(s => s.Name != chooser))
                {
                    stage[setting.Name] = JsonNode.Parse(setting.Value.GetRawText());
                    origins.Add((at + "/" + Escape(setting.Name), node.Id, "/config/" + Escape(id) + "/" + Escape(setting.Name)));
                }
            }

            return stage;
        }

        /// <summary>The functions attached to a stage, as its <c>apply</c>.</summary>
        private void Apply(CanvasNode stage, JsonObject target, string at, List<(string, string, string)> origins)
        {
            var functions = Functions(stage).Where(f => (Text(f.Config, "use") ?? "apply") == "apply").ToList();
            if (functions.Count == 0)
            {
                return;
            }

            var apply = new JsonArray();
            foreach (var function in functions)
            {
                origins.Add((at + "/apply/" + apply.Count.ToString(CultureInfo.InvariantCulture), function.Id, "/config/function"));
                apply.Add(Text(function.Config, "function") ?? string.Empty);
            }

            target["apply"] = apply;
        }

        private IEnumerable<CanvasNode> Functions(CanvasNode attachedTo) =>
            Neighbours(attachedTo.Id).Where(n => n.Type == "function").OrderBy(n => n.Id, StringComparer.Ordinal);

        // ---- extraction ----

        internal (TemplateDocument, List<(string, string, string)>) Extraction(CanvasNode node)
        {
            var c = node.Config;
            var origins = new List<(string, string, string)> { (string.Empty, node.Id, string.Empty) };
            var body = Head("extraction", TemplateName(node));
            Copy(c, body, origins, node.Id, "scope", "instructions");
            if (Text(c, "skill") is { } skill)
            {
                body["skill"] = Skill(skill);
                origins.Add(("/skill", node.Id, "/config/skill"));
            }

            var output = new JsonObject();
            if (Text(c, "target") is { } target)
            {
                output["target"] = target == "artifact" ? "artifact:" + (Text(c, "artifactKind") ?? string.Empty) : target;
                origins.Add(("/output/target", node.Id, "/config/target"));
            }

            if (c.ValueKind == JsonValueKind.Object && c.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.Object)
            {
                output["schema"] = JsonNode.Parse(schema.GetRawText());
                origins.Add(("/output/schema", node.Id, "/config/schema"));
            }
            else if (c.ValueKind == JsonValueKind.Object && c.TryGetProperty("fields", out var fields))
            {
                output["schema"] = FieldSchema.ObjectOf(fields);
                origins.Add(("/output/schema", node.Id, "/config/fields"));
            }

            if (output.Count > 0)
            {
                body["output"] = output;
            }

            // The functions: map by field, tools and validate, each in node id order.
            var map = new JsonObject();
            var tools = new JsonArray();
            var validate = new JsonArray();
            foreach (var function in Functions(node))
            {
                var reference = Text(function.Config, "function") ?? string.Empty;
                switch (Text(function.Config, "use") ?? "validate")
                {
                    case "map" when Text(function.Config, "field") is { } field:
                        map[field] = map[field] switch
                        {
                            null => reference,
                            JsonArray list => Append(list, reference),
                            var single => new JsonArray(single.DeepClone(), reference),
                        };
                        origins.Add(("/map/" + Escape(field), function.Id, string.Empty));
                        break;
                    case "tools":
                        origins.Add(("/tools/" + tools.Count.ToString(CultureInfo.InvariantCulture), function.Id, "/config/function"));
                        tools.Add(reference);
                        break;
                    case "validate":
                        origins.Add(("/validate/" + validate.Count.ToString(CultureInfo.InvariantCulture), function.Id, "/config/function"));
                        validate.Add(reference);
                        break;
                }
            }

            if (map.Count > 0)
            {
                body["map"] = map;
            }

            if (tools.Count > 0)
            {
                body["tools"] = tools;
            }

            if (validate.Count > 0)
            {
                body["validate"] = validate;
            }

            Copy(c, body, origins, node.Id, "onInvalid");
            if (Model(c, "model", "chat") is { } model)
            {
                body["model"] = model;
                origins.Add(("/model", node.Id, "/config/model"));
            }

            Extra(node, body, origins);
            return (new TemplateDocument("extraction", TemplateName(node), Element(body)), origins);
        }

        private static JsonArray Append(JsonArray list, string value)
        {
            list.Add(value);
            return list;
        }

        /// <summary>A skill as a template names it: a catalogue skill at the version the resolver pinned, <c>name@sha256:…</c>; a reference of
        /// Prism-RAG's own (one with <c>/</c> or <c>@</c>) as written; a catalogue skill unpinned when there is no resolution (pass 7).</summary>
        private string Skill(string skill)
        {
            if (IsPrismRagSkill(skill) || _references is null)
            {
                return skill;
            }

            var pinned = AgentCompiler.Require(_references.Skills, skill, "skill");
            return pinned.Version.Length == 64 && pinned.Version.All(char.IsAsciiHexDigitLower) ? $"{skill}@sha256:{pinned.Version}" : $"{skill}@{pinned.Version}";
        }

        private List<SkillPackage> Skills()
        {
            if (_references is null)
            {
                return [];
            }

            return Of("extract").Select(n => Text(n.Config, "skill")).OfType<string>().Where(s => !IsPrismRagSkill(s)).Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(s =>
                {
                    var plan = AgentCompiler.Require(_references.Skills, s, "skill");
                    return new SkillPackage(s, plan.Version) { Files = _references.SkillFiles.GetValueOrDefault(s) ?? [] };
                }).ToList();
        }

        // ---- compilation ----

        internal (TemplateDocument, List<(string, string, string)>) Compilation(CanvasNode node)
        {
            var c = node.Config;
            var origins = new List<(string, string, string)> { (string.Empty, node.Id, string.Empty) };
            var body = Head("compilation", TemplateName(node));
            var compilers = new JsonArray();
            if (Text(c, "compiler") is not null)
            {
                var first = Plugin(node, "compiler", "/compilers/0", origins);
                if (Text(c, "scope") is { } scope)
                {
                    first["scope"] = scope;
                    origins.Add(("/compilers/0/scope", node.Id, "/config/scope"));
                }

                compilers.Add(first);
            }

            foreach (var (more, i) in Items(c, "compilers").Select((m, i) => (m, i)))
            {
                origins.Add(("/compilers/" + compilers.Count.ToString(CultureInfo.InvariantCulture), node.Id, "/config/compilers/" + i.ToString(CultureInfo.InvariantCulture)));
                compilers.Add(more);
            }

            body["compilers"] = compilers;
            if (Model(c, "model", "chat") is { } model)
            {
                body["model"] = model;
                origins.Add(("/model", node.Id, "/config/model"));
            }

            Copy(c, body, origins, node.Id, "quietPeriodSeconds");
            Extra(node, body, origins);
            return (new TemplateDocument("compilation", TemplateName(node), Element(body)), origins);
        }

        // ---- retrieval ----

        internal (TemplateDocument, List<(string, string, string)>) Retrieval(CanvasNode node)
        {
            var c = node.Config;
            var origins = new List<(string, string, string)> { (string.Empty, node.Id, string.Empty) };
            var body = Head("retrieval", TemplateName(node));
            var strategy = Text(c, "strategy");
            if (strategy is not null)
            {
                body["strategy"] = strategy;
                origins.Add(("/strategy", node.Id, "/config/strategy"));
            }

            Copy(c, body, origins, node.Id, "datasets");
            var settings = c.ValueKind == JsonValueKind.Object && c.TryGetProperty("settings", out var s) && s.ValueKind == JsonValueKind.Object ? Copy(s) : new JsonObject();
            if (settings.Count > 0)
            {
                origins.Add(("/settings", node.Id, "/config/settings"));
            }

            if (c.ValueKind == JsonValueKind.Object && c.TryGetProperty("topK", out var topK) && topK.ValueKind == JsonValueKind.Number)
            {
                settings["topN"] = JsonNode.Parse(topK.GetRawText());
                origins.Add(("/settings/topN", node.Id, "/config/topK"));
            }

            if (settings.Count > 0)
            {
                body["settings"] = settings;
            }

            if (strategy is not null && !StrategyFields.Contains(strategy) && c.TryGetProperty(strategy, out var section) && section.ValueKind == JsonValueKind.Object)
            {
                body[strategy] = JsonNode.Parse(section.GetRawText());
                origins.Add(("/" + Escape(strategy), node.Id, "/config/" + Escape(strategy)));
            }

            if (Neighbours(node.Id).Where(n => n.Type == "answer-settings").OrderBy(n => n.Id, StringComparer.Ordinal).FirstOrDefault() is { } answering)
            {
                var a = answering.Config;
                var answer = new JsonObject();
                origins.Add(("/answer", answering.Id, string.Empty));
                if (Model(a, "model", "chat") is { } model)
                {
                    answer["model"] = model;
                    origins.Add(("/answer/model", answering.Id, "/config/model"));
                }

                if (Text(a, "instructions") is { } instructions)
                {
                    answer["instructions"] = instructions;
                    origins.Add(("/answer/instructions", answering.Id, "/config/instructions"));
                }

                if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty("citationRules", out var rules) && rules.ValueKind == JsonValueKind.Object)
                {
                    answer["citations"] = JsonNode.Parse(rules.GetRawText());
                    origins.Add(("/answer/citations", answering.Id, "/config/citationRules"));
                }
                else if (Text(a, "citations") is { } citations && Citations.TryGetValue(citations, out var form))
                {
                    answer["citations"] = JsonNode.Parse(form);
                    origins.Add(("/answer/citations", answering.Id, string.Empty));
                }

                body["answer"] = answer;
            }

            Extra(node, body, origins);
            return (new TemplateDocument("retrieval", TemplateName(node), Element(body)), origins);
        }

        // ---- requests ----

        private IEnumerable<SourceRequest> Sources()
        {
            foreach (var source in Of("source"))
            {
                var c = source.Config;
                var type = Text(c, "type") ?? "upload";
                if (type == "upload")
                {
                    continue;
                }

                var connector = type == "connector" ? Text(c, "connector") ?? string.Empty : type;
                var settings = type == "urls"
                    ? new JsonObject { ["urls"] = c.TryGetProperty("urls", out var urls) ? JsonNode.Parse(urls.GetRawText()) : new JsonArray() }
                    : connector.Length > 0 && c.TryGetProperty(connector, out var own) && own.ValueKind == JsonValueKind.Object ? Copy(own) : new JsonObject();
                foreach (var dataset in Successors(source.Id).Where(n => n.Type == "dataset").Select(DatasetName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                {
                    yield return new SourceRequest(dataset, connector) { Settings = Element(settings), Schedule = Text(c, "schedule") };
                }
            }
        }

        private MemoryRequest Memory(CanvasNode node)
        {
            var settings = Copy(node.Config);
            settings.Remove("name");
            settings.Remove("extraction");
            return new MemoryRequest(TemplateName(node)) { Extraction = Text(node.Config, "extraction"), Settings = Element(settings) };
        }

        // ---- the parts ----

        private static JsonObject Head(string kind, string name) => new() { ["template"] = TemplateForm.Format, ["kind"] = kind, ["name"] = name };

        /// <summary>The members a node holds under <c>extra</c>, merged over its template last.</summary>
        private static void Extra(CanvasNode node, JsonObject body, List<(string, string, string)> origins)
        {
            if (node.Config.ValueKind != JsonValueKind.Object || !node.Config.TryGetProperty("extra", out var extra) || extra.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            TemplateForm.Merge(body, (JsonObject)JsonNode.Parse(extra.GetRawText())!);
            foreach (var member in extra.EnumerateObject())
            {
                origins.Add(("/" + Escape(member.Name), node.Id, "/config/extra/" + Escape(member.Name)));
            }
        }

        private static void Copy(JsonElement config, JsonObject body, List<(string, string, string)> origins, string node, params string[] names)
        {
            foreach (var name in names)
            {
                if (config.ValueKind == JsonValueKind.Object && config.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null)
                {
                    body[name] = JsonNode.Parse(value.GetRawText());
                    origins.Add(("/" + name, node, "/config/" + name));
                }
            }
        }

        private static JsonObject Copy(JsonElement value) => value.ValueKind == JsonValueKind.Object ? (JsonObject)JsonNode.Parse(value.GetRawText())! : new JsonObject();

        private static IEnumerable<JsonNode> Items(JsonElement config, string name) =>
            config.ValueKind == JsonValueKind.Object && config.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).Select(i => JsonNode.Parse(i.GetRawText())!)
                : [];

        private static IEnumerable<string> Strings(JsonElement config, string name) =>
            config.ValueKind == JsonValueKind.Object && config.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!)
                : [];

        private static string? Model(JsonElement config, string name, string kind) =>
            config.ValueKind == JsonValueKind.Object && config.TryGetProperty(name, out var value) ? ModelTargets.Of(value, kind) : null;

        private static JsonElement Element(JsonNode node) => JsonElement.Parse(node.ToJsonString());

        private static string Escape(string segment) => segment.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

        internal static string? Text(JsonElement value, string name) =>
            value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }
}
