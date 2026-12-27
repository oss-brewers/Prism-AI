using Prism.Studio.Planes;

namespace Prism.Studio.Catalogue.Models;

/// <summary>A workspace's model settings as the API shows them (design 12, section 6.9): Prism Gateway's tenant settings, of which Studio keeps
/// nothing. A connection's credential is named, never read back; the version is the entity tag that guards a concurrent edit.</summary>
public sealed record ModelSettingsView
{
    /// <summary>The settings' version in Prism Gateway; 0 for a workspace that has none yet.</summary>
    public int Version { get; init; }

    /// <summary>The workspace's own connections.</summary>
    public IReadOnlyList<ModelConnectionView> Connections { get; init; } = [];

    /// <summary>The default model of each kind, as <c>connection/model</c>.</summary>
    public IReadOnlyDictionary<string, string> Defaults { get; init; } = new Dictionary<string, string>();

    /// <summary>The routes: each a name and its models in order, the first tried first.</summary>
    public IReadOnlyList<ModelRouteView> Routes { get; init; } = [];

    /// <summary>The connections the workspace may use; null for every one the deployment permits.</summary>
    public IReadOnlyList<string>? PermittedConnections { get; init; }

    /// <summary>The models the workspace may use; null for every one.</summary>
    public IReadOnlyList<string>? PermittedModels { get; init; }

    /// <summary>The quotas in force with their use: each limited by the operator's assignment or the workspace's own cap, the lower of the two.</summary>
    public IReadOnlyList<QuotaLineView> Quotas { get; init; } = [];

    /// <summary>Whether the content of calls is kept.</summary>
    public bool CaptureContent { get; init; }

    /// <summary>How long usage records are kept, in days.</summary>
    public int? RetentionDays { get; init; }
}

/// <summary>A connection as the API shows it: whether its credential is set and the secret's name, never the credential.</summary>
/// <param name="Name">The connection's name, the first part of <c>connection/model</c>.</param>
/// <param name="Provider">The provider, such as <c>openai-compatible</c>.</param>
/// <param name="Endpoint">The endpoint; empty for the provider's own.</param>
/// <param name="CredentialSet">Whether a credential is set.</param>
public sealed record ModelConnectionView(string Name, string Provider, string Endpoint, bool CredentialSet)
{
    /// <summary>The name of the workspace's secret that holds the credential.</summary>
    public string? Secret { get; init; }

    /// <summary>The provider's settings.</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

    /// <summary>Whether the endpoint may be reached without verified TLS.</summary>
    public bool AllowInsecureTransport { get; init; }
}

/// <summary>A route: a name and its models in order, the first tried first and each later one its fallback.</summary>
public sealed record ModelRouteView(string Name, IReadOnlyList<string> Models);

/// <summary>A quota in force with its use in the current period.</summary>
/// <param name="Name"><c>TokensPerDay</c>, <c>TokensPerMonth</c>, <c>CostPerDay</c> or <c>CostPerMonth</c>.</param>
/// <param name="Limit">The limit in force: the lower of the operator's and the workspace's.</param>
/// <param name="Used">What has been used of it.</param>
/// <param name="Unit"><c>tokens</c>, or the currency of a cost.</param>
public sealed record QuotaLineView(string Name, decimal Limit, decimal Used, string Unit)
{
    /// <summary>The operator's assignment, when there is one.</summary>
    public decimal? Operator { get; init; }

    /// <summary>The workspace's own cap, when it set one.</summary>
    public decimal? Workspace { get; init; }
}

/// <summary>The body of <c>PUT /models/settings</c>: the settings as the screen holds them, with the version they were read at (or the
/// <c>If-Match</c> header). A field left out keeps its value; a connection's credential is sent only to set or replace it.</summary>
public sealed record ModelSettingsChange
{
    /// <summary>The version the change was made against.</summary>
    public int? Version { get; init; }

    /// <summary>The connections, all of them: one left out is removed.</summary>
    public IReadOnlyList<ModelConnectionChange>? Connections { get; init; }

    /// <summary>The defaults by kind.</summary>
    public IReadOnlyDictionary<string, string>? Defaults { get; init; }

    /// <summary>The routes, all of them.</summary>
    public IReadOnlyList<ModelRouteView>? Routes { get; init; }

    /// <summary>The models the workspace may use; an empty list for every one the deployment permits.</summary>
    public IReadOnlyList<string>? PermittedModels { get; init; }
}

/// <summary>A connection in a change of the settings.</summary>
public sealed record ModelConnectionChange
{
    /// <summary>The name: lower-case letters, digits and hyphens, starting with a letter.</summary>
    public string? Name { get; init; }

    /// <summary>The provider.</summary>
    public string? Provider { get; init; }

    /// <summary>The endpoint, an absolute address; empty for the provider's own.</summary>
    public string? Endpoint { get; init; }

    /// <summary>A new credential, written to the workspace's secret store and never stored in the settings.</summary>
    public string? Credential { get; init; }

    /// <summary>The provider's settings.</summary>
    public IReadOnlyDictionary<string, string>? Settings { get; init; }

    /// <summary>Whether the endpoint may be reached without verified TLS.</summary>
    public bool? AllowInsecureTransport { get; init; }
}

/// <summary>What checking a connection found: the provider's answer, never the credential.</summary>
/// <param name="Connection">The connection.</param>
/// <param name="Ok">Whether the provider answered and accepted the credential.</param>
public sealed record ConnectionCheckView(string Connection, bool Ok)
{
    /// <summary>Whether the endpoint answered.</summary>
    public bool Reachable { get; init; }

    /// <summary>Whether the credential was accepted.</summary>
    public bool Authenticated { get; init; }

    /// <summary>How long the check took, in milliseconds.</summary>
    public long LatencyMs { get; init; }

    /// <summary>The provider's answer as a person reads it.</summary>
    public string? Message { get; init; }

    /// <summary>The gateway's code when it failed.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>How many models the connection lists.</summary>
    public int? ModelsFound { get; init; }
}

/// <summary>The workspace's quotas (STU-OPS-2): the operator's assignment, the workspace's own cap within it, and what has been used.</summary>
public sealed record ModelQuotasView
{
    /// <summary>The operator's assignment in Prism Gateway, which the workspace cannot raise.</summary>
    public ModelQuotaLimits Operator { get; init; } = new();

    /// <summary>The workspace's own cap, which only lowers the operator's; null when it set none.</summary>
    public ModelQuotaLimits? Workspace { get; init; }

    /// <summary>The quotas in force with their use.</summary>
    public IReadOnlyList<QuotaLineView> Lines { get; init; } = [];

    /// <summary>The currency of the cost quotas.</summary>
    public string? Currency { get; init; }

    /// <summary>The settings' version the cap is part of.</summary>
    public int Version { get; init; }
}

/// <summary>A model as the picker and the price table show it (design 12, section 6.9): its kind, capabilities and price, read only.</summary>
/// <param name="Id">The model's reference, <c>connection/model</c>, which is also its target.</param>
/// <param name="Name">The model's name within its connection.</param>
/// <param name="Connection">The connection.</param>
/// <param name="Kind"><c>Chat</c>, <c>Embedding</c> or <c>Rerank</c>.</param>
public sealed record ModelEntryView(string Id, string Name, string Connection, string Kind)
{
    /// <summary>What it can do.</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>Its context window, in tokens.</summary>
    public int? ContextWindow { get; init; }

    /// <summary>Its output limit, in tokens.</summary>
    public int? MaxOutputTokens { get; init; }

    /// <summary>The dimensions of an embedding model.</summary>
    public int? EmbeddingDimensions { get; init; }

    /// <summary>Its price per million tokens; null when the deployment's price table has none.</summary>
    public ModelPrice? Price { get; init; }

    /// <summary>The cost of a typical call (1,000 tokens in, 500 out), for the picker and the estimates on nodes; null without a price.</summary>
    public TypicalCallView? TypicalCall { get; init; }

    /// <summary>Whether the deployment's configuration corrects what the provider says of it.</summary>
    public bool Corrected { get; init; }
}

/// <summary>The cost of a typical call.</summary>
public sealed record TypicalCallView(decimal Cost, string Currency);

/// <summary>A target a builder can choose: a route with its fallbacks, or the default of a kind.</summary>
/// <param name="Id">The target: <c>route:&lt;name&gt;</c> or <c>default:&lt;kind&gt;</c>.</param>
/// <param name="Name">The route's name or the kind.</param>
/// <param name="Kind"><c>route</c> or <c>default</c>.</param>
/// <param name="Models">The models it resolves to, in order.</param>
public sealed record ModelTargetView(string Id, string Name, string Kind, IReadOnlyList<string> Models);
