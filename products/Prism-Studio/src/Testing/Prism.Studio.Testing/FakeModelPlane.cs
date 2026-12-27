using Microsoft.Extensions.AI;

using Prism.Studio.Planes;

namespace Prism.Studio.Testing;

/// <summary>A model plane in memory: settings and quotas by workspace, with versions; a catalogue the test declares; usage the test records; and
/// chat clients the test supplies. Its permissions are Prism Gateway's, and so is its narrowing rule: a workspace's own cap above the operator's
/// assignment is refused.</summary>
public sealed class FakeModelPlane : FakePlane, IModelPlane
{
    private readonly Dictionary<WorkspaceId, Versioned<ModelSettings>> _settings = [];
    private readonly Dictionary<WorkspaceId, ModelQuotas> _quotas = [];
    private readonly Dictionary<string, ModelInfo> _models = new(StringComparer.Ordinal);
    private readonly Dictionary<string, decimal> _prices = new(StringComparer.Ordinal);
    private readonly List<(WorkspaceId Workspace, UsageRecordView Record)> _usage = [];
    private readonly List<(Principal By, string Target, string Feature, ModelTags Tags)> _chats = [];

    /// <inheritdoc />
    public override string Component => "prism-gateway";

    /// <summary>The chat client a target is given; when null, asking for one is <c>studio.plane.unsupported</c>.</summary>
    public Func<string, IChatClient>? ChatClients { get; set; }

    /// <summary>What checking a connection answers, as the provider would; when null, a connection the settings or the catalogue know is reachable.</summary>
    public Func<string, ConnectionCheckResult>? ConnectionChecks { get; set; }

    /// <summary>The chat clients asked for: by whom, for which target and feature, with which tags.</summary>
    public IReadOnlyList<(Principal By, string Target, string Feature, ModelTags Tags)> ChatRequests
    {
        get
        {
            lock (Gate)
            {
                return [.. _chats];
            }
        }
    }

    /// <summary>Declares a model, with its price per thousand tokens when it has one.</summary>
    public FakeModelPlane AddModel(ModelInfo model, decimal? pricePerThousandTokens = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        lock (Gate)
        {
            _models[model.Reference] = model;
            if (pricePerThousandTokens is { } price)
            {
                _prices[model.Reference] = price;
                _models[model.Reference] = model with { Price = model.Price ?? new ModelPrice(price * 1000m, price * 1000m, "GBP") };
            }
        }

        return this;
    }

    /// <summary>Records a model call of a workspace.</summary>
    public FakeModelPlane RecordUsage(WorkspaceId workspace, UsageRecordView record)
    {
        lock (Gate)
        {
            _usage.Add((workspace, record));
        }

        return this;
    }

    /// <inheritdoc />
    public ValueTask<Versioned<ModelSettings>?> GetSettingsAsync(Principal by, CancellationToken ct)
    {
        Enter(by, "gateway.settings.read");
        lock (Gate)
        {
            return ValueTask.FromResult(_settings.GetValueOrDefault(by.Workspace));
        }
    }

    /// <inheritdoc />
    public ValueTask<Versioned<ModelSettings>> UpdateSettingsAsync(Principal by, ModelSettings settings, int expectedVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Enter(by, "gateway.settings.write");
        lock (Gate)
        {
            var current = _settings.GetValueOrDefault(by.Workspace)?.Version ?? 0;
            if (current != expectedVersion)
            {
                throw Conflict(Component);
            }

            if (settings.Quotas is { } cap && _quotas.GetValueOrDefault(by.Workspace) is { } assigned && Widens(cap, assigned) is { } field)
            {
                throw new PlaneException(StudioErrors.Create(StudioErrors.PolicyExceedsDeployment, $"Quotas:{field} is above the operator's assignment.") with
                {
                    Details = new Dictionary<string, string> { ["component"] = Component },
                });
            }

            var written = new Versioned<ModelSettings>(settings, current + 1);
            _settings[by.Workspace] = written;
            return ValueTask.FromResult(written);
        }
    }

    private static string? Widens(ModelQuotaLimits cap, ModelQuotas assigned) =>
        cap.TokensPerDay > assigned.TokensPerDay ? "TokensPerDay"
        : cap.TokensPerMonth > assigned.TokensPerMonth ? "TokensPerMonth"
        : cap.CostPerDay > assigned.CostPerDay ? "CostPerDay"
        : cap.CostPerMonth > assigned.CostPerMonth ? "CostPerMonth"
        : null;

    /// <inheritdoc />
    public ValueTask<ConnectionCheckResult> CheckConnectionAsync(Principal by, string connection, CancellationToken ct)
    {
        Enter(by, "gateway.connections.check");
        if (ConnectionChecks is { } checks)
        {
            return ValueTask.FromResult(checks(connection));
        }

        lock (Gate)
        {
            var known = _settings.GetValueOrDefault(by.Workspace)?.Value.Connections.ContainsKey(connection) == true
                        || _models.Keys.Any(m => m.StartsWith(connection + "/", StringComparison.Ordinal));
            return ValueTask.FromResult(new ConnectionCheckResult(connection, known, known)
            {
                ErrorCode = known ? null : "connection.unknown",
                ModelsFound = _models.Keys.Count(m => m.StartsWith(connection + "/", StringComparison.Ordinal)),
            });
        }
    }

    /// <inheritdoc />
    public ValueTask<ModelQuotas> GetQuotasAsync(Principal by, CancellationToken ct)
    {
        Enter(by, "gateway.settings.read");
        lock (Gate)
        {
            return ValueTask.FromResult(_quotas.GetValueOrDefault(by.Workspace) ?? new ModelQuotas());
        }
    }

    /// <inheritdoc />
    public ValueTask UpdateQuotasAsync(Principal by, ModelQuotas quotas, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(quotas);
        Enter(by, "gateway.settings.write");
        lock (Gate)
        {
            _quotas[by.Workspace] = quotas with { Used = _quotas.GetValueOrDefault(by.Workspace)?.Used ?? [] };
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ModelInfo>> ListModelsAsync(Principal by, string connection, CancellationToken ct)
    {
        Enter(by, null);
        lock (Gate)
        {
            return ValueTask.FromResult<IReadOnlyList<ModelInfo>>(
                [.. _models.Values.Where(m => m.Reference.StartsWith(connection + "/", StringComparison.Ordinal)).OrderBy(m => m.Reference, StringComparer.Ordinal)]);
        }
    }

    /// <inheritdoc />
    public ValueTask<ModelInfo?> DescribeAsync(Principal by, string modelRef, CancellationToken ct)
    {
        Enter(by, null);
        lock (Gate)
        {
            return ValueTask.FromResult(_models.GetValueOrDefault(modelRef));
        }
    }

    /// <inheritdoc />
    public ValueTask<RouteInfo?> ResolveAsync(Principal by, string target, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        Enter(by, null);
        lock (Gate)
        {
            var settings = _settings.GetValueOrDefault(by.Workspace)?.Value ?? new ModelSettings();
            var references = target switch
            {
                _ when target.StartsWith("route:", StringComparison.Ordinal) && target.Length > 6 => settings.Routes.GetValueOrDefault(target[6..]),
                _ when target.StartsWith("default:", StringComparison.Ordinal) && target.Length > 8 =>
                    settings.Defaults.TryGetValue(target[8..], out var model) ? [model] : null,
                _ when target.Contains('/', StringComparison.Ordinal) && !target.StartsWith('/') && !target.EndsWith('/') => [target],
                _ => throw new PlaneException(StudioErrors.Create(StudioErrors.ModelBadTarget, $"'{target}' is not a model target: route:<name>, default:<kind> or <connection>/<model>.")),
            };
            var models = references?.Select(r => _models.GetValueOrDefault(r)).OfType<ModelInfo>().ToList();
            return ValueTask.FromResult(models is { Count: > 0 } ? new RouteInfo(models) : null);
        }
    }

    /// <inheritdoc />
    public ValueTask<decimal?> EstimateCostAsync(Principal by, string modelRef, long inputTokens, long outputTokens, CancellationToken ct)
    {
        Enter(by, null);
        lock (Gate)
        {
            return ValueTask.FromResult<decimal?>(_prices.TryGetValue(modelRef, out var price) ? price * (inputTokens + outputTokens) / 1000m : null);
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<UsageSumRow>> SumUsageAsync(Principal by, UsageSumRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Enter(by, request.AllWorkspaces ? "gateway.usage.read_all_tenants" : "gateway.usage.read");
        lock (Gate)
        {
            var rows = Matching(by, request, request.AllWorkspaces)
                .GroupBy(r => string.Join('\u001f', request.GroupBy.Select(g => DimensionOf(r, g))), StringComparer.Ordinal)
                .Select(g => new UsageSumRow
                {
                    Group = request.GroupBy.ToDictionary(d => d, d => DimensionOf(g.First(), d), StringComparer.Ordinal),
                    Calls = g.Count(),
                    InputTokens = g.Sum(r => r.InputTokens),
                    OutputTokens = g.Sum(r => r.OutputTokens),
                    UnpricedCalls = g.Count(r => r.Cost is null),
                    Cost = g.Any(r => r.Cost is null) ? null : g.Sum(r => r.Cost),
                    Currency = g.Select(r => r.Currency).FirstOrDefault(c => c is not null),
                    Duration = TimeSpan.FromTicks(g.Sum(r => r.Duration.Ticks)),
                })
                .ToList();
            return ValueTask.FromResult<IReadOnlyList<UsageSumRow>>(rows);
        }
    }

    /// <inheritdoc />
    public ValueTask<UsagePageResult> QueryUsageAsync(Principal by, UsageQueryRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Enter(by, "gateway.usage.read");
        lock (Gate)
        {
            var skip = int.TryParse(request.Cursor, out var offset) ? offset : 0;
            var all = Matching(by, request, allWorkspaces: false).OrderBy(r => r.OccurredAt).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
            var page = all.Skip(skip).Take(request.PageSize).ToList();
            var next = skip + page.Count < all.Count ? (skip + page.Count).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            return ValueTask.FromResult(new UsagePageResult(page, next));
        }
    }

    private IEnumerable<UsageRecordView> Matching(Principal by, UsageFilter filter, bool allWorkspaces) =>
        _usage.Where(u => allWorkspaces || u.Workspace == by.Workspace).Select(u => u.Record)
            .Where(r => r.OccurredAt >= filter.From && r.OccurredAt < filter.To
                        && (filter.Connection is null || r.Connection == filter.Connection)
                        && (filter.Model is null || r.Model == filter.Model)
                        && (filter.Feature is null || r.Feature == filter.Feature)
                        && (filter.RunId is null || r.RunId == filter.RunId));

    private static string DimensionOf(UsageRecordView record, string dimension) => dimension.ToLowerInvariant() switch
    {
        "day" => record.OccurredAt.ToUniversalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        "connection" => record.Connection,
        "model" => record.Model,
        "feature" => record.Feature,
        "kind" => record.Kind,
        "outcome" => record.Outcome,
        "run" => record.RunId ?? string.Empty,
        _ => string.Empty,
    };

    /// <inheritdoc />
    public ValueTask<IChatClient> GetChatClientAsync(Principal by, string target, string feature, ModelTags tags, CancellationToken ct)
    {
        Enter(by, null);
        lock (Gate)
        {
            _chats.Add((by, target, feature, tags));
        }

        return ChatClients is { } clients
            ? ValueTask.FromResult(clients(target))
            : throw new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnsupported, "The fake model plane was given no chat clients."));
    }

    /// <inheritdoc />
    public ValueTask<ErasureReport> DeleteTenantAsync(Principal by, CancellationToken ct)
    {
        Enter(by, "gateway.tenants.delete");
        lock (Gate)
        {
            var settings = _settings.Remove(by.Workspace) ? 1 : 0;
            _quotas.Remove(by.Workspace);
            var usage = _usage.RemoveAll(u => u.Workspace == by.Workspace);
            return ValueTask.FromResult(new ErasureReport(Component)
            {
                Removed = new Dictionary<string, long> { ["settingsVersions"] = settings, ["usageRecords"] = usage },
            });
        }
    }

    /// <inheritdoc />
    public async ValueTask ExportTenantAsync(Principal by, Stream destination, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(destination);
        Enter(by, "gateway.tenants.export");
        object export;
        lock (Gate)
        {
            export = new
            {
                settings = _settings.GetValueOrDefault(by.Workspace),
                usage = _usage.Where(u => u.Workspace == by.Workspace).Select(u => u.Record).ToList(),
            };
        }

        await System.Text.Json.JsonSerializer.SerializeAsync(destination, export, Plans.PlanJson.Options, ct);
    }
}
