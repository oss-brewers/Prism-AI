using System.Text.Json;
using System.Text.Json.Serialization;

namespace Prism.Studio.Canvas;

/// <summary>A conversation variable a document declares (L01, section 2). The rest of the canvas document arrives with T5.1, from the moved
/// canvas model; the types here are the ones a flow plan already carries.</summary>
public sealed record CanvasVariable(string Key, string Type = "string", JsonElement? Default = null);

/// <summary>An environment entry: a plain value, or the name of the secret or credential its value is read from.</summary>
public sealed record CanvasEnvironmentVariable(string Key, bool Secret = false)
{
    /// <summary>The name of a secret or tool credential; required when <see cref="Secret"/>.</summary>
    public string? Credential { get; init; }

    /// <summary>A plain value; forbidden when <see cref="Secret"/>.</summary>
    public string? Value { get; init; }
}

/// <summary>The variables of a document.</summary>
public sealed record CanvasVariables
{
    /// <summary>The conversation variables.</summary>
    public IReadOnlyList<CanvasVariable> Conversation { get; init; } = [];

    /// <summary>The environment entries.</summary>
    public IReadOnlyList<CanvasEnvironmentVariable> Environment { get; init; } = [];
}

/// <summary>An edge, from a node's port to another node.</summary>
public sealed record CanvasEdge(string From, string To)
{
    /// <summary>The port of an edge that names none.</summary>
    public const string DefaultPort = "default";

    /// <summary>The source port; null means <see cref="DefaultPort"/>.</summary>
    public string? Port { get; init; }

    /// <summary>The source port, with the default applied.</summary>
    [JsonIgnore]
    public string SourcePort => Port ?? DefaultPort;
}

/// <summary>The limits of an agent, a team or a flow (L01, section 2.1). Null is "no limit of its own"; the workspace's ceiling still applies.</summary>
public sealed record LimitSettings
{
    /// <summary>Steps of an agent, or node activations of a flow.</summary>
    public int? MaxSteps { get; init; }

    /// <summary>Input and output tokens together.</summary>
    public long? MaxTokens { get; init; }

    /// <summary>Cost, in the deployment's currency.</summary>
    public decimal? MaxCost { get; init; }

    /// <summary>Time spent running, not waiting.</summary>
    public TimeSpan? MaxActiveTime { get; init; }

    /// <summary>Depth of the tree of child runs.</summary>
    public int? MaxDepth { get; init; }

    /// <summary>Agents in the tree of runs.</summary>
    public int? MaxAgents { get; init; }
}
