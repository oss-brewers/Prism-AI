using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PrismRag.Migration.Agents;

/// <summary>An element of a source agent that has no Prism-RAG equivalent and was left out.</summary>
/// <param name="Kind">What it is: <c>node</c>, <c>tool</c>, <c>edge</c>, <c>reference</c> or <c>setting</c>.</param>
/// <param name="Element">Which element, by the source's id and type.</param>
/// <param name="Detail">Why it was left out, and what to do instead.</param>
internal sealed record UnmappedElement(string Kind, string Element, string Detail);

/// <summary>What the conversion of one agent gave.</summary>
/// <param name="Canvas">The Prism-RAG canvas, schema 1.0; its dataset references are dataset step keys.</param>
/// <param name="Unmapped">Every element left out.</param>
/// <param name="Warnings">What was carried over differently.</param>
/// <param name="DatasetKeys">The dataset step keys the canvas names.</param>
/// <param name="NodeMap">Each converted source node's id, to its id in the canvas.</param>
internal sealed record ConvertedAgent(JsonObject Canvas, IReadOnlyList<UnmappedElement> Unmapped, IReadOnlyList<string> Warnings, IReadOnlyList<string> DatasetKeys, IReadOnlyDictionary<string, string> NodeMap);

/// <summary>What the conversion needs from the rest of the plan.</summary>
/// <param name="DatasetKey">A source dataset id, to the key of the step that imports it; null when it is not imported.</param>
/// <param name="ModelReference">A source model reference (<c>model@factory</c>), to Prism-RAG's (<c>model@instance@provider</c>); null when it has none.</param>
internal sealed record AgentConversionContext(Func<string, string?> DatasetKey, Func<string, string?> ModelReference);

/// <summary>
/// Converts the graph of a source agent to a Prism-RAG canvas on a best-effort basis (FR-MIG-002; MAPPING.md, section
/// 7). Nodes whose type has an equivalent become that node with their settings mapped; their references
/// (<c>{node@output}</c>, <c>{sys.query}</c>) become Prism-RAG's (<c>{{node.output}}</c>); their connections become
/// edges, with the categories of Categorize and the cases of Switch as ports. Every node, tool, setting, reference and
/// connection that cannot be converted is left out and listed, so that a person can rebuild it. The agent is imported
/// as a draft, which the canvas validator checks before it can be published.
/// </summary>
internal static partial class AgentDefinitionConverter
{
    /// <summary>The source's node types that convert, to Prism-RAG's node types.</summary>
    public static IReadOnlyDictionary<string, string> NodeTypes { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Begin"] = "begin",
        ["Message"] = "message",
        ["Agent"] = "agent",
        ["LLM"] = "agent",
        ["Generate"] = "agent",
        ["Retrieval"] = "retrieval",
        ["Categorize"] = "categorize",
        ["Switch"] = "switch",
        ["UserFillUp"] = "await-response",
        ["VariableAggregator"] = "variable-aggregator",
        ["StringTransform"] = "text",
        ["Invoke"] = "http-request",
    };

    /// <summary>The source's tools that convert, to the names of Prism-RAG's tools.</summary>
    public static IReadOnlyDictionary<string, string> Tools { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["TavilySearch"] = "web_search",
        ["DuckDuckGo"] = "web_search",
        ["Google"] = "web_search",
        ["SearXNG"] = "web_search",
        ["Bing"] = "web_search",
        ["Wikipedia"] = "wikipedia_search",
        ["ArXiv"] = "arxiv_search",
        ["PubMed"] = "pubmed_search",
        ["GitHub"] = "github_search",
        ["Crawler"] = "web_fetch",
        ["TavilyExtract"] = "web_fetch",
        ["Email"] = "send_email",
        ["ExeSQL"] = "execute_sql",
        ["CodeExec"] = "execute_code",
    };

    /// <summary>The operators of Switch, to Prism-RAG's.</summary>
    public static IReadOnlyDictionary<string, string> Operators { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["contains"] = "contains",
        ["not contains"] = "not_contains",
        ["start with"] = "starts_with",
        ["end with"] = "ends_with",
        ["empty"] = "is_empty",
        ["not empty"] = "not_empty",
        ["="] = "equals",
        ["≠"] = "not_equals",
        ["!="] = "not_equals",
        [">"] = "greater_than",
        ["<"] = "less_than",
        ["≥"] = "greater_than_or_equal",
        [">="] = "greater_than_or_equal",
        ["≤"] = "less_than_or_equal",
        ["<="] = "less_than_or_equal",
    };

    /// <summary>The system variables Prism-RAG has.</summary>
    public static IReadOnlySet<string> SystemVariables { get; } = new HashSet<string>(StringComparer.Ordinal) { "query", "user_id", "conversation_turns", "files", "history" };

    /// <summary>Converts a source agent's graph.</summary>
    /// <param name="definition">The graph as the source stores it: its components, and the editor's layout.</param>
    /// <param name="context">The datasets and models the rest of the plan imports.</param>
    /// <returns>The canvas, with every element left out.</returns>
    public static ConvertedAgent Convert(JsonObject definition, AgentConversionContext context)
    {
        var conversion = new Conversion(definition["dsl"] as JsonObject ?? definition, context);
        return conversion.Run();
    }

    [GeneratedRegex(@"\{\s*(?<node>[A-Za-z0-9_:\-]+)@(?<output>[A-Za-z0-9_.\-]+)\s*\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NodeReference();

    [GeneratedRegex(@"\{\s*(?<scope>sys|env)\.(?<name>[A-Za-z0-9_]+)\s*\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ScopeReference();

    [GeneratedRegex(@"^\s*(?<node>[A-Za-z0-9_:\-]+)@(?<output>[A-Za-z0-9_.\-]+)\s*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BareNodeReference();

    [GeneratedRegex(@"^\s*(?<scope>sys|env)\.(?<name>[A-Za-z0-9_]+)\s*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BareScopeReference();

    private sealed class Conversion(JsonObject graph, AgentConversionContext context)
    {
        private readonly JsonObject _components = graph["components"] as JsonObject ?? [];
        private readonly Dictionary<string, string> _ids = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _types = new(StringComparer.Ordinal);
        private readonly List<UnmappedElement> _unmapped = [];
        private readonly List<string> _warnings = [];
        private readonly List<string> _datasets = [];
        private readonly JsonArray _nodes = [];
        private readonly JsonArray _edges = [];
        private readonly HashSet<string> _edgeKeys = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _names = Names(graph);

        public ConvertedAgent Run()
        {
            // Every node first gets its id, so that a reference to a node later in the graph converts too.
            foreach (var (sourceId, value) in _components)
            {
                var type = ComponentName(value);
                if (type is not null && NodeTypes.ContainsKey(type) && (value as JsonObject)?["parent_id"] is null)
                {
                    _ids[sourceId] = UniqueId(sourceId);
                    _types[sourceId] = type;
                    continue;
                }

                var where = Text((value as JsonObject)?["parent_id"]) is { } parent ? $" inside {parent}" : string.Empty;
                _unmapped.Add(new UnmappedElement("node", Describe(sourceId, type), type is null
                    ? "it has no type."
                    : (value as JsonObject)?["parent_id"] is not null
                        ? $"it sits{where}, in a container (Iteration or Loop), which is not converted; rebuild the container and its nodes with Prism-RAG's Iteration or Loop node."
                        : $"the node type {type} has no equivalent; rebuild it with the nodes of Prism-RAG's catalogue."));
            }

            foreach (var (sourceId, value) in _components)
            {
                if (_ids.TryGetValue(sourceId, out var id) && value is JsonObject component)
                {
                    var parameters = (component["obj"] as JsonObject)?["params"] as JsonObject ?? [];
                    var config = Config(sourceId, _types[sourceId], parameters);
                    var node = new JsonObject
                    {
                        ["id"] = id,
                        ["type"] = NodeTypes[_types[sourceId]],
                        ["name"] = _names.GetValueOrDefault(sourceId, _types[sourceId]),
                        ["config"] = config,
                    };
                    _nodes.Add(node);
                    Connect(sourceId, _types[sourceId], component, parameters);
                }
            }

            if (!_ids.ContainsKey("begin") && !_types.ContainsValue("Begin"))
            {
                _nodes.Insert(0, new JsonObject { ["id"] = "begin", ["type"] = "begin", ["name"] = "Begin", ["config"] = new JsonObject { ["mode"] = "conversational" } });
                _warnings.Add("The source agent had no Begin node; a conversational Begin node was added.");
            }

            var canvas = new JsonObject
            {
                ["schemaVersion"] = "1.0",
                ["kind"] = "agent",
                ["nodes"] = _nodes,
                ["edges"] = _edges,
            };
            return new ConvertedAgent(canvas, _unmapped, _warnings, [.. _datasets.Distinct(StringComparer.Ordinal)], _ids);
        }

        private JsonObject Config(string sourceId, string type, JsonObject parameters) => type switch
        {
            "Begin" => Begin(sourceId, parameters),
            "Message" => Message(sourceId, parameters),
            "Agent" or "LLM" or "Generate" => Agent(sourceId, parameters),
            "Retrieval" => Retrieval(sourceId, parameters),
            "Categorize" => Categorize(sourceId, parameters),
            "Switch" => Switch(sourceId, parameters),
            "UserFillUp" => AwaitResponse(sourceId, parameters),
            "VariableAggregator" => Aggregator(sourceId, parameters),
            "StringTransform" => TextNode(sourceId, parameters),
            _ => HttpRequest(sourceId, parameters),
        };

        private JsonObject Begin(string sourceId, JsonObject parameters)
        {
            var mode = Text(parameters["mode"]) is { } named && named.Equals("task", StringComparison.OrdinalIgnoreCase) ? "task"
                : Text(parameters["mode"]) is { } webhook && webhook.Equals("webhook", StringComparison.OrdinalIgnoreCase) ? "webhook"
                : "conversational";
            var config = new JsonObject { ["mode"] = mode };
            if (Flag(parameters["enablePrologue"]) != false && Text(parameters["prologue"]) is { Length: > 0 } greeting)
            {
                config["greeting"] = ConvertText(sourceId, greeting);
            }

            if (parameters["inputs"] is JsonObject inputs && inputs.Count > 0)
            {
                var form = new JsonArray();
                foreach (var (key, value) in inputs)
                {
                    var input = value as JsonObject ?? [];
                    var sourceType = Text(input["type"]) ?? "line";
                    var targetType = sourceType switch
                    {
                        "line" or "text" => "text",
                        "paragraph" => "paragraph",
                        "options" => "dropdown",
                        "integer" or "float" or "number" => "number",
                        "boolean" => "boolean",
                        "file" => "file",
                        _ => null,
                    };
                    if (targetType is null)
                    {
                        _unmapped.Add(new UnmappedElement("setting", Describe(sourceId, "Begin"), $"the input {key} has the type {sourceType}, which has no equivalent; it is a text input."));
                        targetType = "text";
                    }

                    var field = new JsonObject
                    {
                        ["name"] = key,
                        ["label"] = Text(input["name"]) ?? key,
                        ["type"] = targetType,
                        ["required"] = Flag(input["optional"]) != true,
                    };
                    if (targetType == "dropdown" && input["options"] is JsonArray options)
                    {
                        field["options"] = new JsonArray([.. options.Select(Text).OfType<string>().Select(option => (JsonNode)option)]);
                    }

                    form.Add(field);
                }

                config["inputs"] = form;
            }

            return config;
        }

        private JsonObject Message(string sourceId, JsonObject parameters)
        {
            var contents = parameters["content"] switch
            {
                JsonArray array => [.. array.Select(Text).OfType<string>()],
                JsonValue value when Text(value) is { } single => [single],
                _ => new List<string>(),
            };
            if (contents.Count > 1)
            {
                _warnings.Add($"{Describe(sourceId, "Message")} had {contents.Count} alternative texts, of which the source picked one at random; the first is kept.");
            }

            return new JsonObject { ["text"] = ConvertText(sourceId, contents.FirstOrDefault() ?? string.Empty) };
        }

        private JsonObject Agent(string sourceId, JsonObject parameters)
        {
            var config = new JsonObject();
            Model(sourceId, parameters, config, "model");
            if (Text(parameters["sys_prompt"]) is { Length: > 0 } system)
            {
                config["systemPrompt"] = ConvertText(sourceId, system);
            }

            var user = parameters["prompts"] is JsonArray prompts
                ? prompts.OfType<JsonObject>().Where(prompt => Text(prompt["role"]) is null or "user").Select(prompt => Text(prompt["content"])).OfType<string>().FirstOrDefault()
                : null;
            user ??= Text(parameters["user_prompt"]);
            config["userPrompt"] = user is { Length: > 0 } ? ConvertText(sourceId, user) : "{{sys.query}}";

            var generation = new JsonObject();
            Generation(parameters, generation, "temperature", "temperatureEnabled", "temperature");
            Generation(parameters, generation, "top_p", "topPEnabled", "topP");
            Generation(parameters, generation, "presence_penalty", "presencePenaltyEnabled", "presencePenalty");
            Generation(parameters, generation, "frequency_penalty", "frequencyPenaltyEnabled", "frequencyPenalty");
            if (Flag(parameters["maxTokensEnabled"]) == true && Number(parameters["max_tokens"]) is { } maxTokens && maxTokens >= 1)
            {
                generation["maxOutputTokens"] = (int)maxTokens;
            }

            if (generation.Count > 0)
            {
                config["generation"] = generation;
            }

            if (Number(parameters["message_history_window_size"]) is { } window)
            {
                config["history"] = window > 0;
                if (window > 0)
                {
                    config["windowSize"] = (int)window;
                }
            }

            if (Number(parameters["max_retries"]) is { } retries)
            {
                config["retries"] = Math.Clamp((int)retries, 0, 10);
            }

            if (Number(parameters["delay_after_error"]) is { } delay)
            {
                config["retryDelayMs"] = Math.Clamp((int)(delay * 1000), 0, 60_000);
            }

            if (Number(parameters["max_rounds"]) is { } rounds && rounds >= 1)
            {
                config["maxReflectionRounds"] = Math.Clamp((int)rounds, 1, 50);
            }

            var tools = new JsonArray();
            var datasets = new JsonArray();
            foreach (var tool in (parameters["tools"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var name = Text(tool["component_name"]) ?? "(unnamed)";
                if (name == "Retrieval")
                {
                    foreach (var id in DatasetIds(tool["params"] as JsonObject ?? []))
                    {
                        if (Dataset(sourceId, id) is { } key && !datasets.Any(item => Text(item) == key))
                        {
                            datasets.Add(key);
                        }
                    }

                    continue;
                }

                if (Tools.TryGetValue(name, out var mapped))
                {
                    if (!tools.Any(item => Text(item) == mapped))
                    {
                        tools.Add(mapped);
                    }

                    if (tool["params"] is JsonObject settings && settings.Any(setting => setting.Key is "api_key" or "password" or "smtp_password"))
                    {
                        _unmapped.Add(new UnmappedElement("setting", $"{Describe(sourceId, "Agent")} tool {name}", $"its credential is not carried over; give the tool {mapped} a credential in Prism-RAG."));
                    }

                    continue;
                }

                _unmapped.Add(new UnmappedElement("tool", $"{Describe(sourceId, "Agent")} tool {name}", name == "Agent"
                    ? $"a sub-agent ({Text(tool["name"]) ?? Text(tool["id"]) ?? "unnamed"}) is not converted; make it an agent of its own and add it to the node's agents, or use a Multi-agent node."
                    : $"the tool {name} has no equivalent in Prism-RAG's tool catalogue."));
            }

            foreach (var server in (parameters["mcp"] as JsonArray ?? []).Where(item => item is not null))
            {
                _unmapped.Add(new UnmappedElement("tool", $"{Describe(sourceId, "Agent")} MCP server {Text((server as JsonObject)?["name"]) ?? Text((server as JsonObject)?["mcp_id"]) ?? server!.ToJsonString()}", "MCP servers are registered again in Prism-RAG, then given to the node."));
            }

            if (tools.Count > 0)
            {
                config["tools"] = tools;
            }

            if (datasets.Count > 0)
            {
                config["datasets"] = datasets;
            }

            if (Text(parameters["visual_files_var"]) is { Length: > 0 } visual)
            {
                _unmapped.Add(new UnmappedElement("setting", Describe(sourceId, "Agent"), $"its image input ({visual}) is not carried over; attach files with the run instead."));
            }

            return config;
        }

        private JsonObject Retrieval(string sourceId, JsonObject parameters)
        {
            var config = new JsonObject { ["query"] = Text(parameters["query"]) is { Length: > 0 } query ? ConvertBare(sourceId, query) : "{{sys.query}}" };
            var datasets = new JsonArray();
            foreach (var id in DatasetIds(parameters))
            {
                if (Dataset(sourceId, id) is { } key && !datasets.Any(item => Text(item) == key))
                {
                    datasets.Add(key);
                }
            }

            config["datasets"] = datasets;
            if (Text(parameters["retrieval_from"]) is { } from && from != "dataset")
            {
                _unmapped.Add(new UnmappedElement("setting", Describe(sourceId, "Retrieval"), $"it searched {from}, which is not converted; it searches its datasets."));
            }

            var settings = new JsonObject();
            if (Number(parameters["similarity_threshold"]) is { } threshold)
            {
                settings["similarityThreshold"] = Math.Clamp(threshold, 0, 1);
            }

            if (Number(parameters["keywords_similarity_weight"]) is { } keywords)
            {
                settings["keywordWeight"] = Math.Clamp(keywords, 0, 1);
            }

            var candidates = Number(parameters["rerank_candidates_count"]) ?? Number(parameters["top_k"]);
            if (candidates is { } count)
            {
                settings["rerankCandidates"] = Math.Clamp((int)count, 1, 1024);
            }

            if (Number(parameters["top_n"]) is { } top)
            {
                settings["topN"] = Math.Clamp((int)top, 1, (int?)settings["rerankCandidates"]?.GetValue<int>() ?? 1024);
            }

            if (Text(parameters["rerank_id"]) is { Length: > 0 } rerank)
            {
                if (context.ModelReference(rerank) is { } model)
                {
                    settings["rerankModel"] = model;
                }
                else
                {
                    _unmapped.Add(new UnmappedElement("setting", Describe(sourceId, "Retrieval"), $"its rerank model {rerank} is not imported; it ranks without one."));
                }
            }

            if (Flag(parameters["use_kg"]) == true)
            {
                settings["expandGraph"] = true;
                _warnings.Add($"{Describe(sourceId, "Retrieval")} searched a knowledge graph; it widens results with the graph's neighbours, which needs a compilation template group with a graph on its datasets.");
            }

            if (parameters["cross_languages"] is JsonArray languages && languages.Count > 0)
            {
                var tags = languages.Select(Text).OfType<string>().Select(language => Planning.SourceMappings.Language(language)).OfType<string>().ToList();
                if (tags.Count > 0)
                {
                    settings["crossLanguages"] = new JsonArray([.. tags.Select(tag => (JsonNode)tag)]);
                }
            }

            if (settings.Count > 0)
            {
                config["settings"] = settings;
            }

            if (Text(parameters["empty_response"]) is { Length: > 0 })
            {
                _unmapped.Add(new UnmappedElement("setting", Describe(sourceId, "Retrieval"), "its answer when nothing is found is not carried over; follow the node with a Switch on an empty result."));
            }

            return config;
        }

        private JsonObject Categorize(string sourceId, JsonObject parameters)
        {
            var config = new JsonObject();
            Model(sourceId, parameters, config, "model");
            config["query"] = Text(parameters["query"]) is { Length: > 0 } query ? ConvertBare(sourceId, query) : "{{sys.query}}";
            var categories = new JsonArray();
            foreach (var (name, value) in parameters["category_description"] as JsonObject ?? [])
            {
                var category = new JsonObject { ["name"] = name.Trim() };
                if (Text((value as JsonObject)?["description"]) is { Length: > 0 } description)
                {
                    category["description"] = description;
                }

                var examples = ((value as JsonObject)?["examples"] as JsonArray ?? [])
                    .Select(Text).OfType<string>()
                    .SelectMany(example => example.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    .Select(example => ExampleNumber().Replace(example, string.Empty))
                    .Where(example => example.Length > 0)
                    .ToList();
                if (examples.Count > 0)
                {
                    category["examples"] = new JsonArray([.. examples.Select(example => (JsonNode)example)]);
                }

                categories.Add(category);
            }

            config["categories"] = categories;
            return config;
        }

        private JsonObject Switch(string sourceId, JsonObject parameters)
        {
            var cases = new JsonArray();
            var number = 0;
            foreach (var item in (parameters["conditions"] as JsonArray ?? []).OfType<JsonObject>())
            {
                number++;
                var conditions = new JsonArray();
                foreach (var condition in (item["items"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    var op = Text(condition["operator"]) ?? string.Empty;
                    if (!Operators.TryGetValue(op, out var mapped))
                    {
                        _unmapped.Add(new UnmappedElement("setting", Describe(sourceId, "Switch"), string.Create(CultureInfo.InvariantCulture, $"case {number}: the operator '{op}' has no equivalent; the condition was left out.")));
                        continue;
                    }

                    var left = Text(condition["cpn_id"]) is { Length: > 0 } reference ? ConvertBare(sourceId, reference) : string.Empty;
                    var converted = new JsonObject { ["kind"] = "condition", ["left"] = left, ["operator"] = mapped };
                    if (mapped is not ("is_empty" or "not_empty"))
                    {
                        converted["right"] = condition["value"] is JsonValue value && Text(value) is { } text ? ConvertText(sourceId, text) : condition["value"]?.DeepClone();
                    }

                    conditions.Add(converted);
                }

                var logic = Text(item["logical_operator"]) is "or" ? "or" : "and";
                cases.Add(new JsonObject
                {
                    ["name"] = string.Create(CultureInfo.InvariantCulture, $"case_{number}"),
                    ["condition"] = new JsonObject { ["kind"] = "group", ["logic"] = logic, ["conditions"] = conditions },
                });
            }

            return new JsonObject { ["cases"] = cases };
        }

        private JsonObject AwaitResponse(string sourceId, JsonObject parameters)
        {
            var config = new JsonObject { ["prompt"] = ConvertText(sourceId, Text(parameters["tips"]) ?? string.Empty) };
            if (parameters["inputs"] is JsonObject inputs && inputs.Count > 0)
            {
                var properties = new JsonObject();
                var required = new JsonArray();
                foreach (var (key, value) in inputs)
                {
                    var input = value as JsonObject ?? [];
                    var type = Text(input["type"]) switch
                    {
                        "integer" => "integer",
                        "float" or "number" => "number",
                        "boolean" => "boolean",
                        _ => "string",
                    };
                    var property = new JsonObject { ["type"] = type, ["title"] = Text(input["name"]) ?? key };
                    if (input["options"] is JsonArray options && options.Count > 0)
                    {
                        property["enum"] = options.DeepClone();
                    }

                    properties[key] = property;
                    if (Flag(input["optional"]) != true)
                    {
                        required.Add(key);
                    }
                }

                config["schema"] = new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = required };
            }

            return config;
        }

        private JsonObject Aggregator(string sourceId, JsonObject parameters)
        {
            var groups = (parameters["groups"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            if (groups.Count > 1)
            {
                _unmapped.Add(new UnmappedElement("setting", Describe(sourceId, "VariableAggregator"), string.Create(CultureInfo.InvariantCulture, $"it had {groups.Count} groups; Prism-RAG's aggregator takes one, so only the first ({Text(groups[0]["group_name"])}) is kept. Add an aggregator for each other group.")));
            }

            var sources = new JsonArray();
            foreach (var variable in (groups.FirstOrDefault()?["variables"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (Text(variable["value"]) is { Length: > 0 } value)
                {
                    sources.Add(ConvertBare(sourceId, value));
                }
            }

            return new JsonObject { ["sources"] = sources };
        }

        private JsonObject TextNode(string sourceId, JsonObject parameters)
        {
            var split = Text(parameters["method"]) == "split";
            var config = new JsonObject { ["operation"] = split ? "split" : "merge" };
            config["text"] = split
                ? ConvertBare(sourceId, Text(parameters["split_ref"]) ?? string.Empty)
                : ConvertText(sourceId, Text(parameters["script"]) ?? string.Empty);
            if (parameters["delimiters"] is JsonArray delimiters && delimiters.Count > 0)
            {
                config["delimiters"] = new JsonArray([.. delimiters.Select(Text).OfType<string>().Select(delimiter => (JsonNode)delimiter)]);
            }

            return config;
        }

        private JsonObject HttpRequest(string sourceId, JsonObject parameters)
        {
            var method = (Text(parameters["method"]) ?? "GET").ToUpperInvariant();
            var config = new JsonObject
            {
                ["method"] = method is "GET" or "POST" or "PUT" or "PATCH" or "DELETE" or "HEAD" ? method : "GET",
                ["url"] = ConvertText(sourceId, Text(parameters["url"]) ?? string.Empty),
                ["responseType"] = "auto",
            };
            if (Number(parameters["timeout"]) is { } timeout && timeout > 0)
            {
                config["timeoutMs"] = Math.Clamp((int)(timeout * 1000), 100, 300_000);
            }

            var headers = parameters["headers"] switch
            {
                JsonObject json => json,
                JsonValue value when Text(value) is { Length: > 0 } text => TryObject(text),
                _ => null,
            };
            if (headers is { Count: > 0 })
            {
                var converted = new JsonObject();
                foreach (var (name, value) in headers)
                {
                    converted[name] = ConvertText(sourceId, Text(value) ?? value?.ToJsonString() ?? string.Empty);
                }

                config["headers"] = converted;
            }

            if (parameters["variables"] is JsonArray variables && variables.Count > 0)
            {
                var body = new JsonObject();
                foreach (var variable in variables.OfType<JsonObject>())
                {
                    if (Text(variable["key"]) is { Length: > 0 } key)
                    {
                        body[key] = Text(variable["ref"]) is { Length: > 0 } reference ? ConvertBare(sourceId, reference) : variable["value"]?.DeepClone();
                    }
                }

                if (method == "GET")
                {
                    config["query"] = body;
                }
                else
                {
                    config["body"] = body;
                }
            }

            if (Text(parameters["proxy"]) is { Length: > 0 })
            {
                _unmapped.Add(new UnmappedElement("setting", Describe(sourceId, "Invoke"), "its proxy is not carried over; the deployment's egress settings apply."));
            }

            return config;
        }

        // Edges from the node's connections; Categorize leaves by its categories, Switch by its cases and its default.
        private void Connect(string sourceId, string type, JsonObject component, JsonObject parameters)
        {
            if (type == "Categorize")
            {
                foreach (var (name, value) in parameters["category_description"] as JsonObject ?? [])
                {
                    foreach (var target in ((value as JsonObject)?["to"] as JsonArray ?? []).Select(Text).OfType<string>())
                    {
                        Edge(sourceId, target, name.Trim());
                    }
                }

                return;
            }

            if (type == "Switch")
            {
                var number = 0;
                foreach (var item in (parameters["conditions"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    number++;
                    foreach (var target in (item["to"] as JsonArray ?? []).Select(Text).OfType<string>())
                    {
                        Edge(sourceId, target, string.Create(CultureInfo.InvariantCulture, $"case_{number}"));
                    }
                }

                foreach (var target in (parameters["end_cpn_ids"] as JsonArray ?? []).Select(Text).OfType<string>())
                {
                    Edge(sourceId, target, null);
                }

                return;
            }

            foreach (var target in (component["downstream"] as JsonArray ?? []).Select(Text).OfType<string>())
            {
                Edge(sourceId, target, null);
            }
        }

        private void Edge(string from, string to, string? port)
        {
            if (!_ids.TryGetValue(to, out var target))
            {
                _unmapped.Add(new UnmappedElement("edge", $"{Describe(from, _types.GetValueOrDefault(from))} → {Describe(to, ComponentName(_components[to]))}", "its target was not converted; connect the node again once the target is rebuilt."));
                return;
            }

            var key = $"{_ids[from]}|{target}|{port}";
            if (!_edgeKeys.Add(key))
            {
                return;
            }

            var edge = new JsonObject { ["from"] = _ids[from], ["to"] = target };
            if (port is not null)
            {
                edge["port"] = port;
            }

            _edges.Add(edge);
        }

        private void Model(string sourceId, JsonObject parameters, JsonObject config, string property)
        {
            if (Text(parameters["llm_id"]) is not { Length: > 0 } model)
            {
                return;
            }

            if (context.ModelReference(model) is { } reference)
            {
                config[property] = reference;
            }
            else
            {
                _unmapped.Add(new UnmappedElement("setting", Describe(sourceId, _types.GetValueOrDefault(sourceId)), $"its model {model} is not imported; it uses the workspace's default chat model."));
            }
        }

        private static void Generation(JsonObject parameters, JsonObject generation, string name, string enabled, string target)
        {
            if (Flag(parameters[enabled]) != false && parameters[name] is not null && Number(parameters[name]) is { } value)
            {
                generation[target] = value;
            }
        }

        private string? Dataset(string sourceId, string id)
        {
            if (context.DatasetKey(id) is { } key)
            {
                _datasets.Add(key);
                return key;
            }

            _unmapped.Add(new UnmappedElement("reference", Describe(sourceId, _types.GetValueOrDefault(sourceId)), $"the dataset {id} is not in the export; choose the node's datasets again."));
            return null;
        }

        private static IEnumerable<string> DatasetIds(JsonObject parameters) =>
            ((parameters["dataset_ids"] ?? parameters["kb_ids"]) as JsonArray ?? []).Select(Text).OfType<string>().Where(id => id.Length > 0);

        // A text with references in it: "{Agent:Name@content}" becomes "{{agent_name.content}}".
        private string ConvertText(string sourceId, string text)
        {
            var converted = NodeReference().Replace(text, match => "{{" + Reference(sourceId, match.Groups["node"].Value, match.Groups["output"].Value) + "}}");
            return ScopeReference().Replace(converted, match => "{{" + Scope(sourceId, match.Groups["scope"].Value, match.Groups["name"].Value) + "}}");
        }

        // A value that is a reference on its own, as Categorize's text or Switch's left side are written: "begin@topic".
        private string ConvertBare(string sourceId, string value)
        {
            if (BareNodeReference().Match(value) is { Success: true } node)
            {
                return "{{" + Reference(sourceId, node.Groups["node"].Value, node.Groups["output"].Value) + "}}";
            }

            return BareScopeReference().Match(value) is { Success: true } scope
                ? "{{" + Scope(sourceId, scope.Groups["scope"].Value, scope.Groups["name"].Value) + "}}"
                : ConvertText(sourceId, value);
        }

        private string Reference(string sourceId, string node, string output)
        {
            if (!_ids.TryGetValue(node, out var target))
            {
                _unmapped.Add(new UnmappedElement("reference", Describe(sourceId, _types.GetValueOrDefault(sourceId)), $"it reads {node}@{output}, from a node that was not converted."));
                return $"{UniqueFallback(node)}.{output}";
            }

            var renamed = _types.GetValueOrDefault(node) switch
            {
                "Message" when output == "content" => "text",
                "Invoke" when output == "result" => "body",
                "StringTransform" when output == "result" => "text",
                "VariableAggregator" => "value",
                "UserFillUp" => $"answer.{output}",
                "Retrieval" when output == "json" => "results",
                _ => output,
            };
            return $"{target}.{renamed}";
        }

        private string Scope(string sourceId, string scope, string name)
        {
            if (scope == "env")
            {
                return $"conv.{name}";
            }

            if (!SystemVariables.Contains(name))
            {
                _unmapped.Add(new UnmappedElement("reference", Describe(sourceId, _types.GetValueOrDefault(sourceId)), $"it reads sys.{name}, which Prism-RAG does not have."));
            }

            return $"sys.{name}";
        }

        private string UniqueId(string sourceId)
        {
            var id = Normalise(sourceId);
            var candidate = id;
            for (var number = 2; _ids.ContainsValue(candidate); number++)
            {
                candidate = string.Create(CultureInfo.InvariantCulture, $"{id}_{number}");
            }

            return candidate;
        }

        private static string UniqueFallback(string sourceId) => Normalise(sourceId);

        private string Describe(string sourceId, string? type) =>
            _names.TryGetValue(sourceId, out var name) && name != sourceId ? $"{name} ({sourceId})" : type is null || sourceId.StartsWith(type, StringComparison.Ordinal) ? sourceId : $"{sourceId} ({type})";

        private static Dictionary<string, string> Names(JsonObject graph)
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var node in ((graph["graph"] as JsonObject)?["nodes"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (Text(node["id"]) is { } id && Text((node["data"] as JsonObject)?["name"]) is { Length: > 0 } name)
                {
                    names[id] = name;
                }
            }

            return names;
        }

        private static string? ComponentName(JsonNode? component) => Text(((component as JsonObject)?["obj"] as JsonObject)?["component_name"]);
    }

    /// <summary>Lower-case letters, digits and underscores: the source's <c>Agent:QuietFoxesRun</c> becomes <c>agent_quietfoxesrun</c>.</summary>
    public static string Normalise(string id)
    {
        var text = new StringBuilder(id.Length);
        foreach (var character in id)
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                text.Append(char.ToLowerInvariant(character));
            }
            else if (text.Length > 0 && text[^1] != '_')
            {
                text.Append('_');
            }
        }

        var normalised = text.ToString().Trim('_');
        return normalised.Length == 0 ? "node" : char.IsAsciiDigit(normalised[0]) ? "n_" + normalised : normalised;
    }

    [GeneratedRegex(@"^\d+[.)]\s*", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ExampleNumber();

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool? Flag(JsonNode? node) => node is JsonValue value
        ? value.TryGetValue<bool>(out var flag) ? flag : Text(value) is { } text ? text is "true" or "1" : null
        : null;

    private static double? Number(JsonNode? node) => node is JsonValue value
        ? value.GetValueKind() == JsonValueKind.Number ? value.GetValue<double>()
        : Text(value) is { } text && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null
        : null;

    private static JsonObject? TryObject(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
