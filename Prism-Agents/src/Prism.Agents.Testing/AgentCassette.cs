using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Gateway.Testing;

namespace Prism.Agents.Testing;

/// <summary>What a run did against real models and real tools, recorded once and replayed offline (design 13, section 4; EVL-2; WP-8.6). The
/// model exchanges are Prism Gateway's <see cref="Cassette"/>, one for each agent version, keyed by the agent's name and the hash of its
/// configuration, so that a changed prompt, tool or model is a miss and never a silent replay. Tool calls are recorded beside them, matched by the
/// tool's name and its arguments. A recording that met what looks like a secret is marked failed and cannot be saved.</summary>
public sealed class AgentCassette
{
    /// <summary>The version of the file's format.</summary>
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Section> _sections = new(StringComparer.Ordinal);
    private readonly List<RecordedToolCall> _toolCalls = [];
    private readonly Dictionary<string, RecordedTool> _tools = new(StringComparer.Ordinal);
    private string? _failure;

    /// <summary>The agent versions the cassette holds exchanges for, each as <c>name@hash</c>, in order.</summary>
    public IReadOnlyList<string> Versions
    {
        get
        {
            lock (_gate)
            {
                return [.. _sections.Keys.Order(StringComparer.Ordinal)];
            }
        }
    }

    /// <summary>The models that answered the recorded exchanges, as <c>connection/model</c>, in order.</summary>
    public IReadOnlyList<string> Models
    {
        get
        {
            lock (_gate)
            {
                return [.. _sections.Values.SelectMany(s => s.Models).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            }
        }
    }

    /// <summary>The recorded tool calls, in the order they ran.</summary>
    public IReadOnlyList<RecordedToolCall> ToolCalls
    {
        get
        {
            lock (_gate)
            {
                return [.. _toolCalls];
            }
        }
    }

    /// <summary>The tools whose calls were recorded, as the model was told of them.</summary>
    public IReadOnlyList<RecordedTool> Tools
    {
        get
        {
            lock (_gate)
            {
                return [.. _tools.Values.OrderBy(t => t.Name, StringComparer.Ordinal)];
            }
        }
    }

    /// <summary>Why the recording failed, such as an exchange that holds what looks like a secret; null while it has not.</summary>
    public string? RecordingFailure
    {
        get
        {
            lock (_gate)
            {
                return _failure;
            }
        }
    }

    /// <summary>The model exchanges recorded for one version of an agent.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <param name="configHash">The configuration hash of the version.</param>
    /// <returns>Prism Gateway's cassette of that version, or null when none was recorded.</returns>
    public Cassette? Exchanges(string agent, string configHash)
    {
        lock (_gate)
        {
            return _sections.TryGetValue(Key(agent, configHash), out var section) ? section.Exchanges : null;
        }
    }

    /// <summary>The key of a version: <c>name@hash</c>.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <param name="configHash">The configuration hash.</param>
    /// <returns>The key.</returns>
    public static string Key(string agent, string configHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agent);
        ArgumentException.ThrowIfNullOrWhiteSpace(configHash);
        return $"{agent}@{configHash}";
    }

    /// <summary>The file form: indented JSON.</summary>
    /// <returns>The JSON.</returns>
    public string ToJson()
    {
        lock (_gate)
        {
            var root = new JsonObject
            {
                ["format"] = FormatVersion,
                ["agents"] = new JsonArray([.. _sections.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => (JsonNode)new JsonObject
                {
                    ["agent"] = s.Value.Agent,
                    ["configHash"] = s.Value.ConfigHash,
                    ["models"] = new JsonArray([.. s.Value.Models.Order(StringComparer.Ordinal).Select(m => (JsonNode)JsonValue.Create(m))]),
                    ["exchanges"] = JsonNode.Parse(s.Value.Exchanges.ToJson()),
                })]),
                ["tools"] = new JsonArray([.. _tools.Values.OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => (JsonNode)new JsonObject
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["schema"] = JsonNode.Parse(t.Schema.GetRawText()),
                })]),
                ["toolCalls"] = new JsonArray([.. _toolCalls.Select(c => (JsonNode)new JsonObject
                {
                    ["tool"] = c.Tool,
                    ["arguments"] = JsonNode.Parse(c.Arguments),
                    ["result"] = c.Result is { } result ? JsonNode.Parse(result.GetRawText()) : null,
                    ["failure"] = c.Failure,
                })]),
            };
            return root.ToJsonString(Indented);
        }
    }

    /// <summary>Reads the file form.</summary>
    /// <param name="json">The JSON.</param>
    /// <returns>The cassette.</returns>
    /// <exception cref="FormatException">The JSON is not a cassette of a format this package reads.</exception>
    public static AgentCassette FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonObject root;
        try
        {
            root = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("A cassette is a JSON object.");
        }
        catch (JsonException e)
        {
            throw new FormatException($"The cassette is not valid JSON: {e.Message}", e);
        }

        var format = root["format"]?.GetValue<int>() ?? 0;
        if (format != FormatVersion)
        {
            throw new FormatException($"The cassette is of format {format}; this package reads format {FormatVersion}. Record it again.");
        }

        var cassette = new AgentCassette();
        foreach (var node in root["agents"]?.AsArray() ?? [])
        {
            var agent = node!["agent"]!.GetValue<string>();
            var hash = node["configHash"]!.GetValue<string>();
            var section = new Section(agent, hash, Cassette.FromJson(node["exchanges"]?.ToJsonString() ?? "{}"));
            foreach (var model in node["models"]?.AsArray() ?? [])
            {
                section.Models.Add(model!.GetValue<string>());
            }

            cassette._sections[Key(agent, hash)] = section;
        }

        foreach (var node in root["tools"]?.AsArray() ?? [])
        {
            var tool = new RecordedTool(node!["name"]!.GetValue<string>(), node["description"]?.GetValue<string>() ?? string.Empty,
                JsonElement.Parse(node["schema"]?.ToJsonString() ?? """{"type":"object"}"""));
            cassette._tools[tool.Name] = tool;
        }

        foreach (var node in root["toolCalls"]?.AsArray() ?? [])
        {
            cassette._toolCalls.Add(new RecordedToolCall(node!["tool"]!.GetValue<string>(), ToolArguments.Canonical(node["arguments"]),
                node["result"] is { } result ? JsonElement.Parse(result.ToJsonString()) : null, node["failure"]?.GetValue<string>()));
        }

        return cassette;
    }

    /// <summary>Writes the cassette to a file.</summary>
    /// <param name="path">The file.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>A task that completes when the file is written.</returns>
    /// <exception cref="InvalidOperationException">The recording failed (<see cref="RecordingFailure"/>): nothing is written.</exception>
    public async Task SaveAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (RecordingFailure is { } failure)
        {
            throw new InvalidOperationException($"The cassette was not written: {failure}");
        }

        await File.WriteAllTextAsync(path, ToJson(), ct);
    }

    /// <summary>Reads a cassette from a file.</summary>
    /// <param name="path">The file.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The cassette.</returns>
    public static async Task<AgentCassette> LoadAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return FromJson(await File.ReadAllTextAsync(path, ct));
    }

    /// <summary>The exchanges of a version, created when the recording first meets it, with the model that answered.</summary>
    internal Cassette Record(string agent, string configHash, string? model)
    {
        lock (_gate)
        {
            var key = Key(agent, configHash);
            if (!_sections.TryGetValue(key, out var section))
            {
                section = new Section(agent, configHash, new Cassette());
                _sections[key] = section;
            }

            if (model is not null)
            {
                section.Models.Add(model);
            }

            return section.Exchanges;
        }
    }

    internal void Record(RecordedTool tool, RecordedToolCall call)
    {
        lock (_gate)
        {
            _tools.TryAdd(tool.Name, tool);
            _toolCalls.Add(call);
        }
    }

    internal void Fail(string reason)
    {
        lock (_gate)
        {
            _failure ??= reason;
        }
    }

    private sealed record Section(string Agent, string ConfigHash, Cassette Exchanges)
    {
        public HashSet<string> Models { get; } = new(StringComparer.Ordinal);
    }
}

/// <summary>A tool as the recording saw it: what the model was told of it.</summary>
/// <param name="Name">The tool's name.</param>
/// <param name="Description">Its description.</param>
/// <param name="Schema">The JSON schema of its arguments.</param>
public sealed record RecordedTool(string Name, string Description, JsonElement Schema);

/// <summary>One recorded tool call.</summary>
/// <param name="Tool">The tool's name.</param>
/// <param name="Arguments">The arguments, as canonical JSON: keys in ordinal order at every depth, no white space.</param>
/// <param name="Result">What the tool returned, as JSON, after the redactor; null when it failed.</param>
/// <param name="Failure">The message of the exception it threw; null when it returned.</param>
public sealed record RecordedToolCall(string Tool, string Arguments, JsonElement? Result, string? Failure);
