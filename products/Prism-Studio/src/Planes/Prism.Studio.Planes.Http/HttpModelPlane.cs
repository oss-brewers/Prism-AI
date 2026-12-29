using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace Prism.Studio.Planes.Http;

/// <summary>The model plane bound to Prism Gateway at an address (L06, sections 1, 2.2, 4 and 9): its management routes under
/// <c>/manage/tenants/{workspace}</c>, its model list and its chat route under <c>/v1</c>. The gateway has no management route for its catalogue:
/// a model is described from <c>GET /v1/models</c>, which names it and nothing more, and a route or a default is resolved from the workspace's
/// settings; no price is exposed, so an estimate is null.</summary>
public sealed class HttpModelPlane(PlaneTransport transport) : IModelPlane
{
    // The gateway's permissions (its GatewayPermissions), named in a refusal.
    private const string SettingsRead = "gateway.settings.read", SettingsWrite = "gateway.settings.write", ConnectionsCheck = "gateway.connections.check",
        UsageRead = "gateway.usage.read", UsageAll = "gateway.usage.read_all_tenants", TenantsExport = "gateway.tenants.export", TenantsDelete = "gateway.tenants.delete";

    // The gateway's enumerations, written as numbers on its management routes.
    private static readonly string[] QuotaKinds = ["TokensPerDay", "TokensPerMonth", "CostPerDay", "CostPerMonth"];
    private static readonly string[] ModelKinds = ["Chat", "Embedding", "Rerank"];
    private static readonly string[] Outcomes = ["Succeeded", "Failed", "Cancelled", "FailedOver"];

    /// <summary>The transport.</summary>
    public PlaneTransport Transport { get; } = transport ?? throw new ArgumentNullException(nameof(transport));

    /// <inheritdoc />
    public string Component => Components.Gateway;

    /// <inheritdoc />
    public bool IsAvailable => true;

    /// <inheritdoc />
    public ValueTask<PlaneHealth> CheckAsync(CancellationToken ct) => Transport.CheckAsync(ct);

    private static string Tenant(Principal by) => $"manage/tenants/{Wire.Seg(by.Workspace.Value)}";

    /// <inheritdoc />
    public ValueTask<Versioned<ModelSettings>?> GetSettingsAsync(Principal by, CancellationToken ct) => Transport.CallAsync(async () =>
        await ReadSettingsAsync(by, ct) is { } current ? new Versioned<ModelSettings>(ToStudio(current.Settings), current.Version) : null);

    private async Task<(JsonObject Settings, int Version)?> ReadSettingsAsync(Principal by, CancellationToken ct)
    {
        var answer = await Transport.JsonOrNullAsync(by, () => PlaneTransport.Request(HttpMethod.Get, $"{Tenant(by)}/settings"), PlaneCallKind.Read, SettingsRead, ct);
        if (answer is not { ValueKind: JsonValueKind.Object } document)
        {
            return null;
        }

        var settings = document.Prop("settings") is { ValueKind: JsonValueKind.Object } s ? JsonNode.Parse(s.GetRawText())!.AsObject() : [];
        return (settings, (int)(document.Long("version") ?? 0));
    }

    /// <inheritdoc />
    public ValueTask<Versioned<ModelSettings>> UpdateSettingsAsync(Principal by, ModelSettings settings, int expectedVersion, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(settings);

        // The document is written whole, from the current one, so that a field Studio does not mirror is kept.
        var current = await ReadSettingsAsync(by, ct);
        var merged = ToGateway(settings, current?.Settings ?? []);
        var answer = await Transport.JsonAsync(by, () =>
        {
            var request = PlaneTransport.Request(HttpMethod.Put, $"{Tenant(by)}/settings", JsonElement.Parse(merged.ToJsonString()));
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{expectedVersion.ToString(CultureInfo.InvariantCulture)}\"");
            return request;
        }, PlaneCallKind.Write, SettingsWrite, ct);
        return new Versioned<ModelSettings>(ToStudio(merged), (int)(answer.Long("version") ?? (expectedVersion + 1)));
    });

    /// <inheritdoc />
    public ValueTask<ConnectionCheckResult> CheckConnectionAsync(Principal by, string connection, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        ArgumentException.ThrowIfNullOrEmpty(connection);
        var check = await Transport.JsonAsync(by, () => PlaneTransport.Request(HttpMethod.Post, $"{Tenant(by)}/connections/{Wire.Seg(connection)}/check"),
            PlaneCallKind.Write, ConnectionsCheck, ct);
        return new ConnectionCheckResult(check.Str("connection") ?? connection, check.Bool("reachable"), check.Bool("authenticated"))
        {
            ErrorCode = check.Str("errorCode"),
            Detail = check.Str("detail"),
            ModelsFound = (int?)check.Long("modelsFound"),
            Duration = check.Span("duration") ?? TimeSpan.Zero,
        };
    });

    /// <inheritdoc />
    public ValueTask<ModelQuotas> GetQuotasAsync(Principal by, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        var snapshot = await Transport.JsonAsync(by, () => PlaneTransport.Request(HttpMethod.Get, $"{Tenant(by)}/quotas"), PlaneCallKind.Read, SettingsRead, ct);
        var limits = snapshot.Prop("limits");
        return new ModelQuotas
        {
            TokensPerDay = limits.Long("tokensPerDay"),
            TokensPerMonth = limits.Long("tokensPerMonth"),
            CostPerDay = limits.Dec("costPerDay"),
            CostPerMonth = limits.Dec("costPerMonth"),
            Used = snapshot.Items("counters").Select(c => new QuotaUsage(Named(c.Prop("kind"), QuotaKinds),
                DateOnly.TryParse(c.Str("periodStart"), CultureInfo.InvariantCulture, out var day) ? day : default, c.Dec("used") ?? 0)).ToList(),
        };
    });

    /// <inheritdoc />
    public ValueTask UpdateQuotasAsync(Principal by, ModelQuotas quotas, CancellationToken ct) => Transport.CallAsync(() =>
    {
        ArgumentNullException.ThrowIfNull(quotas);
        var body = new { quotas.TokensPerDay, quotas.TokensPerMonth, quotas.CostPerDay, quotas.CostPerMonth };
        return Transport.ExecuteAsync(by, () => PlaneTransport.Request(HttpMethod.Put, $"{Tenant(by)}/quotas", body, Wire.Web), PlaneCallKind.Write, SettingsWrite, ct);
    });

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ModelInfo>> ListModelsAsync(Principal by, string connection, CancellationToken ct) => Transport.CallAsync(async () =>
        (IReadOnlyList<ModelInfo>)(await ModelsAsync(by, ct)).Where(m => m.Reference.StartsWith(connection + "/", StringComparison.Ordinal)).ToList());

    /// <inheritdoc />
    public ValueTask<ModelInfo?> DescribeAsync(Principal by, string modelRef, CancellationToken ct) => Transport.CallAsync(async () =>
        (await ModelsAsync(by, ct)).FirstOrDefault(m => m.Reference == modelRef));

    /// <inheritdoc />
    public ValueTask<RouteInfo?> ResolveAsync(Principal by, string target, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        var references = await ResolveReferencesAsync(by, target, ct);
        if (references is null)
        {
            return null;
        }

        var models = await ModelsAsync(by, ct);
        var resolved = references.Select(r => models.FirstOrDefault(m => m.Reference == r)).OfType<ModelInfo>().ToList();
        return resolved.Count == 0 ? null : new RouteInfo(resolved);
    });

    /// <summary>The model references a target names, in order: a route's from the settings, a default from the settings, a model itself.</summary>
    private async Task<IReadOnlyList<string>?> ResolveReferencesAsync(Principal by, string target, CancellationToken ct)
    {
        var parsed = ModelTarget.Parse(target);
        if (parsed.Kind == ModelTargetKind.Model)
        {
            return [parsed.Value];
        }

        var settings = await ReadSettingsAsync(by, ct) is { } current ? ToStudio(current.Settings) : new ModelSettings();
        return parsed.Kind == ModelTargetKind.Route
            ? settings.Routes.TryGetValue(parsed.Value, out var route) ? route : null
            : settings.Defaults.TryGetValue(parsed.Value.ToLowerInvariant(), out var model) ? [model] : null;
    }

    /// <inheritdoc />
    public ValueTask<decimal?> EstimateCostAsync(Principal by, string modelRef, long inputTokens, long outputTokens, CancellationToken ct) =>
        ValueTask.FromResult<decimal?>(null);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<UsageSumRow>> SumUsageAsync(Principal by, UsageSumRequest request, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(request);
        var query = Query(request) + (request.GroupBy.Count > 0 ? "&groupBy=" + Uri.EscapeDataString(string.Join(',', request.GroupBy)) : string.Empty);
        var path = request.AllWorkspaces ? "manage/usage/sums?" + query : $"{Tenant(by)}/usage/sums?{query}";
        var sums = await Transport.JsonAsync(by, () => PlaneTransport.Request(HttpMethod.Get, path), PlaneCallKind.Read, request.AllWorkspaces ? UsageAll : UsageRead, ct);
        return (IReadOnlyList<UsageSumRow>)(sums.ValueKind == JsonValueKind.Array ? sums.EnumerateArray() : []).Select(s =>
        {
            var unpriced = s.Long("unpricedCalls") ?? 0;
            var cost = s.Dec("cost");
            return new UsageSumRow
            {
                Group = s.Prop("group") is { ValueKind: JsonValueKind.Object } group
                    ? group.EnumerateObject().ToDictionary(g => g.Name, g => g.Value.ToString(), StringComparer.Ordinal)
                    : new Dictionary<string, string>(),
                Calls = s.Long("calls") ?? 0,
                InputTokens = s.Long("inputTokens") ?? 0,
                OutputTokens = s.Long("outputTokens") ?? 0,
                Cost = unpriced > 0 ? null : cost,
                PricedCost = cost,
                Currency = s.Str("currency"),
                UnpricedCalls = unpriced,
                Duration = s.Span("duration") ?? TimeSpan.Zero,
            };
        }).ToList();
    });

    /// <inheritdoc />
    public ValueTask<UsagePageResult> QueryUsageAsync(Principal by, UsageQueryRequest request, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(request);
        var query = Query(request) + $"&pageSize={request.PageSize.ToString(CultureInfo.InvariantCulture)}"
            + (request.Cursor is { } cursor ? "&cursor=" + Uri.EscapeDataString(cursor) : string.Empty);
        var page = await Transport.JsonAsync(by, () => PlaneTransport.Request(HttpMethod.Get, $"{Tenant(by)}/usage?{query}"), PlaneCallKind.Read, UsageRead, ct);
        return new UsagePageResult(page.Items("records").Select(r => new UsageRecordView(r.Str("id") ?? string.Empty, Named(r.Prop("kind"), ModelKinds),
            r.Str("connection") ?? string.Empty, r.Str("model") ?? string.Empty)
        {
            InputTokens = r.Long("inputTokens") ?? 0,
            OutputTokens = r.Long("outputTokens") ?? 0,
            Cost = r.Dec("cost"),
            Currency = r.Str("currency"),
            Outcome = Named(r.Prop("outcome"), Outcomes),
            Feature = r.Str("feature") ?? string.Empty,
            OccurredAt = r.Time("occurredAt") ?? default,
            Duration = r.Span("duration") ?? TimeSpan.Zero,
            RunId = r.Prop("tags").Str("runId"),
        }).ToList(), page.Str("nextCursor"));
    });

    /// <inheritdoc />
    public ValueTask<IChatClient> GetChatClientAsync(Principal by, string target, string feature, ModelTags tags, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(tags);
        var parsed = ModelTarget.Parse(target);

        // The gateway's chat route takes a route or a model, not a default: a default is resolved from the settings here.
        var model = parsed.Kind switch
        {
            ModelTargetKind.Default => (await ResolveReferencesAsync(by, target, ct)) is { Count: > 0 } found ? found[0]
                                       : throw new PlaneException(new Error("model.unknown", $"The workspace has no default model of the kind '{parsed.Value}'.", ErrorKind.NotFound)),
            ModelTargetKind.Route => "route:" + parsed.Value,
            _ => parsed.Value,
        };
        return (IChatClient)new GatewayChatClient(Transport, by, model, feature, tags);
    });

    /// <inheritdoc />
    public ValueTask<ErasureReport> DeleteTenantAsync(Principal by, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        var deletion = await Transport.JsonAsync(by, () => PlaneTransport.Request(HttpMethod.Delete, Tenant(by)), PlaneCallKind.Write, TenantsDelete, ct);
        var usage = deletion.Prop("usage");
        return new ErasureReport(Component)
        {
            Removed = new Dictionary<string, long>
            {
                ["settingsVersions"] = deletion.Long("settingsVersions") ?? 0,
                ["usageRecords"] = usage.Long("records") ?? 0,
                ["usageDailyRows"] = usage.Long("dailyRows") ?? 0,
                ["quotaCounters"] = usage.Long("counters") ?? 0,
            },
        };
    });

    /// <inheritdoc />
    public ValueTask ExportTenantAsync(Principal by, Stream destination, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(destination);
        using var response = await Transport.SendAsync(by, () => PlaneTransport.Request(HttpMethod.Post, $"{Tenant(by)}/export"), PlaneCallKind.Stream, null, ct);
        await Transport.EnsureAsync(response, TenantsExport, ct);
        await response.Content.CopyToAsync(destination, ct);
    });

    private async Task<IReadOnlyList<ModelInfo>> ModelsAsync(Principal by, CancellationToken ct)
    {
        var list = await Transport.JsonAsync(by, () => PlaneTransport.Request(HttpMethod.Get, "v1/models"), PlaneCallKind.Read, null, ct);

        // The list names each model and its connection only; an alias is not a model. Its kind is not on the wire, and a model the gateway lists
        // here is taken as a chat model.
        return list.Items("data").Where(m => m.Str("owned_by") != "alias" && m.Str("id") is { } id && id.Contains('/', StringComparison.Ordinal))
            .Select(m => new ModelInfo(m.Str("id")!, "Chat")).ToList();
    }

    private static string Query(UsageFilter filter)
    {
        var parts = new List<string>
        {
            "from=" + Uri.EscapeDataString(filter.From.ToString("O", CultureInfo.InvariantCulture)),
            "to=" + Uri.EscapeDataString(filter.To.ToString("O", CultureInfo.InvariantCulture)),
        };
        void Add(string name, string? value)
        {
            if (value is not null)
            {
                parts.Add(name + "=" + Uri.EscapeDataString(value));
            }
        }

        Add("connection", filter.Connection);
        Add("model", filter.Model);
        Add("feature", filter.Feature);
        Add("run", filter.RunId);
        Add("session", filter.SessionId);
        Add("user", filter.UserId);
        return string.Join('&', parts);
    }

    private static string Named(JsonElement value, string[] names) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetInt32(out var index) && index >= 0 && index < names.Length => names[index],
        JsonValueKind.String => Wire.Pascal(value.GetString()),
        _ => value.ToString(),
    };

    /// <summary>Prism Gateway's settings document (snake case) as Studio mirrors it.</summary>
    internal static ModelSettings ToStudio(JsonObject settings)
    {
        var root = JsonElement.Parse(settings.ToJsonString());
        return new ModelSettings
        {
            Connections = root.Prop("connections") is { ValueKind: JsonValueKind.Object } connections
                ? connections.EnumerateObject().ToDictionary(c => c.Name, c => new ModelConnection
                {
                    Provider = c.Value.Str("provider"),
                    Endpoint = c.Value.Str("endpoint") is { } endpoint && Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ? uri : null,
                    Settings = c.Value.Prop("settings") is { ValueKind: JsonValueKind.Object } s
                        ? s.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString(), StringComparer.Ordinal)
                        : new Dictionary<string, string>(),
                    Secret = c.Value.Prop("credential").Str("name"),
                    AllowInsecureTransport = c.Value.Bool("allow_insecure_transport"),
                }, StringComparer.Ordinal)
                : new Dictionary<string, ModelConnection>(),
            PermittedConnections = root.Strings("permitted_connections"),
            PermittedModels = root.Strings("permitted_models"),
            Routes = root.Prop("routes") is { ValueKind: JsonValueKind.Object } routes
                ? routes.EnumerateObject().ToDictionary(r => r.Name, r => (IReadOnlyList<string>)(r.Value.ValueKind == JsonValueKind.Array
                    ? r.Value.EnumerateArray().Select(m => m.GetString()!).ToList()
                    : []), StringComparer.Ordinal)
                : new Dictionary<string, IReadOnlyList<string>>(),
            Defaults = root.Prop("defaults") is { ValueKind: JsonValueKind.Object } defaults
                ? defaults.EnumerateObject().ToDictionary(d => d.Name.ToLowerInvariant(), d => d.Value.GetString()!, StringComparer.Ordinal)
                : new Dictionary<string, string>(),
            RateLimits = root.Prop("rate_limits") is { ValueKind: JsonValueKind.Object } limits
                ? limits.EnumerateObject().ToDictionary(l => l.Name, l => new ModelRateLimit((int?)l.Value.Long("requests_per_minute"), l.Value.Long("tokens_per_minute")),
                    StringComparer.Ordinal)
                : new Dictionary<string, ModelRateLimit>(),
            Quotas = root.Prop("quotas") is { ValueKind: JsonValueKind.Object } cap
                ? new ModelQuotaLimits
                {
                    TokensPerDay = cap.Long("tokens_per_day"),
                    TokensPerMonth = cap.Long("tokens_per_month"),
                    CostPerDay = cap.Dec("cost_per_day"),
                    CostPerMonth = cap.Dec("cost_per_month"),
                }
                : null,
            CaptureContent = root.Bool("capture_content"),
            RetentionDays = (int?)root.Long("retention_days"),
        };
    }

    /// <summary>Studio's fields over the gateway's current document, every other field kept.</summary>
    internal static JsonObject ToGateway(ModelSettings settings, JsonObject current)
    {
        var document = current.DeepClone().AsObject();
        var connections = new JsonObject();
        foreach (var (name, connection) in settings.Connections)
        {
            var existing = current["connections"]?[name] as JsonObject;
            var value = existing?.DeepClone().AsObject() ?? [];
            value["provider"] = connection.Provider;
            value["endpoint"] = connection.Endpoint?.ToString();
            value["settings"] = new JsonObject(connection.Settings.Select(s => KeyValuePair.Create(s.Key, (JsonNode?)JsonValue.Create(s.Value))));
            value["credential"] = connection.Secret is { } secret ? new JsonObject { ["name"] = secret } : null;
            value["allow_insecure_transport"] = connection.AllowInsecureTransport;
            connections[name] = value;
        }

        document["connections"] = connections;
        document["permitted_connections"] = settings.PermittedConnections is { } permitted ? new JsonArray([.. permitted.Select(p => (JsonNode)p)]) : null;
        document["permitted_models"] = settings.PermittedModels is { } models ? new JsonArray([.. models.Select(p => (JsonNode)p)]) : null;
        document["routes"] = new JsonObject(settings.Routes.Select(r => KeyValuePair.Create(r.Key, (JsonNode?)new JsonArray([.. r.Value.Select(m => (JsonNode)m)]))));
        document["defaults"] = new JsonObject(settings.Defaults.Select(d => KeyValuePair.Create(Wire.Pascal(d.Key.ToLowerInvariant()), (JsonNode?)JsonValue.Create(d.Value))));
        document["rate_limits"] = new JsonObject(settings.RateLimits.Select(r => KeyValuePair.Create(r.Key,
            (JsonNode?)new JsonObject { ["requests_per_minute"] = r.Value.RequestsPerMinute, ["tokens_per_minute"] = r.Value.TokensPerMinute })));
        document["quotas"] = settings.Quotas is { } cap
            ? new JsonObject { ["tokens_per_day"] = cap.TokensPerDay, ["tokens_per_month"] = cap.TokensPerMonth, ["cost_per_day"] = cap.CostPerDay, ["cost_per_month"] = cap.CostPerMonth }
            : null;
        document["capture_content"] = settings.CaptureContent;
        document["retention_days"] = settings.RetentionDays;
        return document;
    }
}

/// <summary>What a target names (L06, section 3.1).</summary>
internal enum ModelTargetKind
{
    Route,
    Default,
    Model,
}

/// <summary>The one parser of a model target over HTTP, the in-process binding's rules without the component's types.</summary>
internal readonly record struct ModelTarget(ModelTargetKind Kind, string Value)
{
    private static readonly string[] Kinds = ["chat", "embedding", "rerank"];

    /// <summary><c>route:&lt;name&gt;</c>, <c>default:&lt;kind&gt;</c>, or <c>&lt;connection&gt;/&lt;model&gt;</c>.</summary>
    /// <exception cref="PlaneException"><c>studio.model.bad_target</c>.</exception>
    public static ModelTarget Parse(string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.StartsWith("route:", StringComparison.Ordinal) && target.Length > 6)
        {
            return new ModelTarget(ModelTargetKind.Route, target[6..]);
        }

        if (target.StartsWith("default:", StringComparison.Ordinal) && Kinds.Contains(target[8..].ToLowerInvariant()))
        {
            return new ModelTarget(ModelTargetKind.Default, target[8..].ToLowerInvariant());
        }

        var slash = target.IndexOf('/', StringComparison.Ordinal);
        if (slash > 0 && slash < target.Length - 1 && !target.Any(char.IsWhiteSpace))
        {
            return new ModelTarget(ModelTargetKind.Model, target);
        }

        throw new PlaneException(StudioErrors.Create(StudioErrors.ModelBadTarget, $"'{target}' is not a model target: route:<name>, default:<kind> or <connection>/<model>."));
    }
}
