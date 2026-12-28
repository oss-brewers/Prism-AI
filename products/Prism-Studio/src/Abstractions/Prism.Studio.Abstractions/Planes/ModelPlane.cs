namespace Prism.Studio.Planes;

/// <summary>Prism Gateway, as Studio reaches it (L01, section 7; L06, section 3.1). Every member takes the principal it acts for.</summary>
public interface IModelPlane : IPlane
{
    /// <summary>The workspace's model settings and their version; null when it has none.</summary>
    ValueTask<Versioned<ModelSettings>?> GetSettingsAsync(Principal by, CancellationToken ct);

    /// <summary>Writes the whole document; <see cref="PlaneConflictException"/> when the version is stale.</summary>
    ValueTask<Versioned<ModelSettings>> UpdateSettingsAsync(Principal by, ModelSettings settings, int expectedVersion, CancellationToken ct);

    /// <summary>Checks a connection with the workspace's credential, sending no prompt.</summary>
    ValueTask<ConnectionCheckResult> CheckConnectionAsync(Principal by, string connection, CancellationToken ct);

    /// <summary>The workspace's quotas and what has been used of them.</summary>
    ValueTask<ModelQuotas> GetQuotasAsync(Principal by, CancellationToken ct);

    /// <summary>Sets the workspace's quotas.</summary>
    ValueTask UpdateQuotasAsync(Principal by, ModelQuotas quotas, CancellationToken ct);

    /// <summary>The models of a connection.</summary>
    ValueTask<IReadOnlyList<ModelInfo>> ListModelsAsync(Principal by, string connection, CancellationToken ct);

    /// <summary>A model, by <c>connection/model</c>; null when unknown.</summary>
    ValueTask<ModelInfo?> DescribeAsync(Principal by, string modelRef, CancellationToken ct);

    /// <summary>What a target resolves to, the target first; null when it names nothing.</summary>
    ValueTask<RouteInfo?> ResolveAsync(Principal by, string target, CancellationToken ct);

    /// <summary>The estimated cost of a call; null when the price is not known.</summary>
    ValueTask<decimal?> EstimateCostAsync(Principal by, string modelRef, long inputTokens, long outputTokens, CancellationToken ct);

    /// <summary>Usage summed by the request's dimensions.</summary>
    ValueTask<IReadOnlyList<UsageSumRow>> SumUsageAsync(Principal by, UsageSumRequest request, CancellationToken ct);

    /// <summary>Usage records, a page at a time.</summary>
    ValueTask<UsagePageResult> QueryUsageAsync(Principal by, UsageQueryRequest request, CancellationToken ct);

    /// <summary>A chat client for a target, tagged so that its usage is the caller's.</summary>
    ValueTask<Microsoft.Extensions.AI.IChatClient> GetChatClientAsync(Principal by, string target, string feature, ModelTags tags, CancellationToken ct);

    /// <summary>Removes everything the gateway holds for the workspace.</summary>
    ValueTask<ErasureReport> DeleteTenantAsync(Principal by, CancellationToken ct);

    /// <summary>Writes everything the gateway holds for the workspace, as a ZIP archive.</summary>
    ValueTask ExportTenantAsync(Principal by, Stream destination, CancellationToken ct);
}

/// <summary>A workspace's model settings: mirrors Prism Gateway's tenant settings, field for field, as far as Studio edits them.</summary>
public sealed record ModelSettings
{
    /// <summary>The connections, by name.</summary>
    public IReadOnlyDictionary<string, ModelConnection> Connections { get; init; } = new Dictionary<string, ModelConnection>();

    /// <summary>The connections the workspace may use; null for every one the deployment permits.</summary>
    public IReadOnlyList<string>? PermittedConnections { get; init; }

    /// <summary>The models the workspace may use, <c>connection/model</c> or <c>connection/*</c>; null for every one.</summary>
    public IReadOnlyList<string>? PermittedModels { get; init; }

    /// <summary>The routes: a name and its models in order, each <c>connection/model</c>.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Routes { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>The default model of each kind (<c>chat</c>, <c>embedding</c>, <c>rerank</c>), as <c>connection/model</c>.</summary>
    public IReadOnlyDictionary<string, string> Defaults { get; init; } = new Dictionary<string, string>();

    /// <summary>Rate limits, by connection.</summary>
    public IReadOnlyDictionary<string, ModelRateLimit> RateLimits { get; init; } = new Dictionary<string, ModelRateLimit>();

    /// <summary>The workspace's own cap on tokens and cost, which can only lower the operator's assignment; null for none.</summary>
    public ModelQuotaLimits? Quotas { get; init; }

    /// <summary>Whether the content of calls is kept.</summary>
    public bool CaptureContent { get; init; }

    /// <summary>How long usage records are kept.</summary>
    public int? RetentionDays { get; init; }
}

/// <summary>A connection to a provider, with the name of the secret its credential is in.</summary>
public sealed record ModelConnection
{
    /// <summary>The provider, such as <c>openai-compatible</c>; null for a connection named after its provider.</summary>
    public string? Provider { get; init; }

    /// <summary>The endpoint.</summary>
    public Uri? Endpoint { get; init; }

    /// <summary>The provider's settings.</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

    /// <summary>The name of the secret that holds the credential.</summary>
    public string? Secret { get; init; }

    /// <summary>Permits an endpoint without verified TLS.</summary>
    public bool AllowInsecureTransport { get; init; }
}

/// <summary>A connection's rate limit.</summary>
public sealed record ModelRateLimit(int? RequestsPerMinute, long? TokensPerMinute);

/// <summary>The outcome of checking a connection.</summary>
public sealed record ConnectionCheckResult(string Connection, bool Reachable, bool Authenticated)
{
    /// <summary>The component's code when it failed.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>What a person reads.</summary>
    public string? Detail { get; init; }

    /// <summary>How many models the connection lists.</summary>
    public int? ModelsFound { get; init; }

    /// <summary>How long the check took.</summary>
    public TimeSpan Duration { get; init; }
}

/// <summary>A workspace's quotas, and what has been used in the current periods.</summary>
public sealed record ModelQuotas
{
    /// <summary>Tokens a day.</summary>
    public long? TokensPerDay { get; init; }

    /// <summary>Tokens a month.</summary>
    public long? TokensPerMonth { get; init; }

    /// <summary>Cost a day.</summary>
    public decimal? CostPerDay { get; init; }

    /// <summary>Cost a month.</summary>
    public decimal? CostPerMonth { get; init; }

    /// <summary>What has been used; read only.</summary>
    public IReadOnlyList<QuotaUsage> Used { get; init; } = [];

    /// <summary>The currency of the cost quotas and of every price; read only.</summary>
    public string? Currency { get; init; }
}

/// <summary>Limits on tokens and cost; a null limit is no limit.</summary>
public sealed record ModelQuotaLimits
{
    /// <summary>Tokens a day.</summary>
    public long? TokensPerDay { get; init; }

    /// <summary>Tokens a month.</summary>
    public long? TokensPerMonth { get; init; }

    /// <summary>Cost a day.</summary>
    public decimal? CostPerDay { get; init; }

    /// <summary>Cost a month.</summary>
    public decimal? CostPerMonth { get; init; }
}

/// <summary>What has been used of one quota in its period.</summary>
/// <param name="Kind"><c>TokensPerDay</c>, <c>TokensPerMonth</c>, <c>CostPerDay</c> or <c>CostPerMonth</c>.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="Used">The amount used.</param>
public sealed record QuotaUsage(string Kind, DateOnly PeriodStart, decimal Used);

/// <summary>A model.</summary>
/// <param name="Reference"><c>connection/model</c>.</param>
/// <param name="Kind"><c>Chat</c>, <c>Embedding</c> or <c>Rerank</c>.</param>
public sealed record ModelInfo(string Reference, string Kind)
{
    /// <summary>Its capabilities, such as <c>Tools</c>, <c>StructuredOutput</c>, <c>Reasoning</c>.</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>The context window, in tokens.</summary>
    public int? ContextWindow { get; init; }

    /// <summary>The most output tokens.</summary>
    public int? MaxOutputTokens { get; init; }

    /// <summary>The dimensions of an embedding model.</summary>
    public int? EmbeddingDimensions { get; init; }

    /// <summary>Its price, from the deployment's price table; null when it has none, which is never shown as zero.</summary>
    public ModelPrice? Price { get; init; }

    /// <summary>Whether the deployment's configuration corrects or adds to what the provider says of it (read only in Studio).</summary>
    public bool Corrected { get; init; }
}

/// <summary>A model's price per million tokens, in the deployment's currency.</summary>
public sealed record ModelPrice(decimal InputPerMillion, decimal OutputPerMillion, string Currency);

/// <summary>What a target resolves to: the models in order, the target first.</summary>
public sealed record RouteInfo(IReadOnlyList<ModelInfo> Models);

/// <summary>Tags of a model call, so that the gateway's ledger knows whose it is.</summary>
public sealed record ModelTags
{
    /// <summary>The run.</summary>
    public string? RunId { get; init; }

    /// <summary>The session.</summary>
    public string? SessionId { get; init; }

    /// <summary>The user.</summary>
    public string? UserId { get; init; }

    /// <summary>The agent.</summary>
    public string? Agent { get; init; }

    /// <summary>The node or the resource.</summary>
    public string? ResourceId { get; init; }

    /// <summary>A call that no person waits for.</summary>
    public bool Background { get; init; }

    /// <summary>Other tags, at most 16.</summary>
    public IReadOnlyDictionary<string, string> Extra { get; init; } = new Dictionary<string, string>();
}

/// <summary>A filter of usage.</summary>
public record UsageFilter
{
    /// <summary>From, inclusive.</summary>
    public required DateTimeOffset From { get; init; }

    /// <summary>To, exclusive.</summary>
    public required DateTimeOffset To { get; init; }

    /// <summary>Of one connection.</summary>
    public string? Connection { get; init; }

    /// <summary>Of one model.</summary>
    public string? Model { get; init; }

    /// <summary>Of one feature, such as <c>studio.playground</c>.</summary>
    public string? Feature { get; init; }

    /// <summary>Of one run.</summary>
    public string? RunId { get; init; }

    /// <summary>Of one session.</summary>
    public string? SessionId { get; init; }

    /// <summary>Of one user.</summary>
    public string? UserId { get; init; }
}

/// <summary>Usage summed by dimensions.</summary>
public sealed record UsageSumRequest : UsageFilter
{
    /// <summary>The dimensions: <c>Day</c>, <c>Connection</c>, <c>Model</c>, <c>Feature</c>, <c>User</c>, <c>Session</c>, <c>Run</c>, <c>Agent</c>, …</summary>
    public IReadOnlyList<string> GroupBy { get; init; } = [];

    /// <summary>Across every workspace: an operator's request.</summary>
    public bool AllWorkspaces { get; init; }
}

/// <summary>One group of summed usage. An unknown cost is null and is never shown as zero.</summary>
public sealed record UsageSumRow
{
    /// <summary>The group's value of each dimension.</summary>
    public IReadOnlyDictionary<string, string> Group { get; init; } = new Dictionary<string, string>();

    /// <summary>Calls.</summary>
    public long Calls { get; init; }

    /// <summary>Input tokens.</summary>
    public long InputTokens { get; init; }

    /// <summary>Output tokens.</summary>
    public long OutputTokens { get; init; }

    /// <summary>Cost, or null when any call of the group had no price.</summary>
    public decimal? Cost { get; init; }

    /// <summary>The sum of the costs that are known, which leaves out the calls without a price; null when no call had one (T11.3).</summary>
    public decimal? PricedCost { get; init; }

    /// <summary>The currency of the cost.</summary>
    public string? Currency { get; init; }

    /// <summary>Calls without a price.</summary>
    public long UnpricedCalls { get; init; }

    /// <summary>Time spent.</summary>
    public TimeSpan Duration { get; init; }
}

/// <summary>Usage records, a page at a time.</summary>
public sealed record UsageQueryRequest : UsageFilter
{
    /// <summary>The page's size, at most 1,000.</summary>
    public int PageSize { get; init; } = 100;

    /// <summary>The next page's cursor.</summary>
    public string? Cursor { get; init; }
}

/// <summary>A page of usage records.</summary>
public sealed record UsagePageResult(IReadOnlyList<UsageRecordView> Records, string? NextCursor);

/// <summary>One model call.</summary>
public sealed record UsageRecordView(string Id, string Kind, string Connection, string Model)
{
    /// <summary>Input tokens.</summary>
    public long InputTokens { get; init; }

    /// <summary>Output tokens.</summary>
    public long OutputTokens { get; init; }

    /// <summary>Cost, or null when the price was not known.</summary>
    public decimal? Cost { get; init; }

    /// <summary>The currency.</summary>
    public string? Currency { get; init; }

    /// <summary><c>Succeeded</c>, <c>Failed</c>, <c>Cancelled</c> or <c>FailedOver</c>.</summary>
    public string Outcome { get; init; } = "Succeeded";

    /// <summary>The feature.</summary>
    public string Feature { get; init; } = string.Empty;

    /// <summary>When it happened.</summary>
    public DateTimeOffset OccurredAt { get; init; }

    /// <summary>How long it took.</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>The run.</summary>
    public string? RunId { get; init; }
}

/// <summary>What a component removed for a workspace or a person.</summary>
public sealed record ErasureReport(string Component)
{
    /// <summary>What was removed, by kind of record.</summary>
    public IReadOnlyDictionary<string, long> Removed { get; init; } = new Dictionary<string, long>();

    /// <summary>Whether the removal finished; false when it continues as the component's operation.</summary>
    public bool Completed { get; init; } = true;

    /// <summary>The component's operation, when it continues.</summary>
    public string? Operation { get; init; }

    /// <summary>What a person reads.</summary>
    public string? Detail { get; init; }
}
