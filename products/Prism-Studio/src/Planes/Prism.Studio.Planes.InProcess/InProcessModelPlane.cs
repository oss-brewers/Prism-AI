using System.Reflection;
using Microsoft.Extensions.AI;
using Prism.Gateway;
using Prism.Gateway.Hosting;
using Prism.Gateway.Management;
using Prism.Gateway.Usage;
using Prism.Studio.Planes;
using GatewayUsageFilter = Prism.Gateway.Usage.UsageFilter;

namespace Prism.Studio.Planes.InProcess;

/// <summary>The model plane bound to Prism Gateway in this process (L06, section 3.1).</summary>
public sealed class InProcessModelPlane(IGatewayAdministration administration, IModelCatalogue catalogue, IUsageReader usage, IModelGateway gateway) : IModelPlane
{
    private const string Name = ComponentPermissions.Gateway;

    /// <inheritdoc />
    public string Component => Name;

    /// <inheritdoc />
    public bool IsAvailable => true;

    /// <inheritdoc />
    public ValueTask<PlaneHealth> CheckAsync(CancellationToken ct) => ValueTask.FromResult(PlaneVersions.Health(typeof(IModelGateway)));

    private static System.Security.Claims.ClaimsPrincipal Caller(Principal by) => ComponentCallers.For(by, Name);

    /// <inheritdoc />
    public ValueTask<Versioned<ModelSettings>?> GetSettingsAsync(Principal by, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
        await administration.GetSettingsAsync(Caller(by), by.Workspace.Value, ct) is { } version
            ? new Versioned<ModelSettings>(ToStudio(version.Settings), version.Version)
            : null);

    /// <inheritdoc />
    public ValueTask<Versioned<ModelSettings>> UpdateSettingsAsync(Principal by, ModelSettings settings, int expectedVersion, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        ArgumentNullException.ThrowIfNull(settings);
        // The document is written whole: fields Studio does not edit (the quotas) are kept from the current one.
        var current = await administration.GetSettingsAsync(Caller(by), by.Workspace.Value, ct);
        var merged = ToGateway(settings, current?.Settings ?? TenantModelSettings.Empty);
        var written = await administration.UpdateSettingsAsync(Caller(by), by.Workspace.Value, merged, expectedVersion, ct);
        return new Versioned<ModelSettings>(ToStudio(written.Settings), written.Version);
    });

    /// <inheritdoc />
    public ValueTask<ConnectionCheckResult> CheckConnectionAsync(Principal by, string connection, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        var check = await administration.CheckConnectionAsync(Caller(by), by.Workspace.Value, connection, ct);
        return new ConnectionCheckResult(check.Connection, check.Reachable, check.Authenticated)
        {
            ErrorCode = check.ErrorCode,
            Detail = check.Detail,
            ModelsFound = check.ModelsFound,
            Duration = check.Duration,
        };
    });

    /// <inheritdoc />
    public ValueTask<ModelQuotas> GetQuotasAsync(Principal by, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        var snapshot = await administration.GetQuotasAsync(Caller(by), by.Workspace.Value, ct);
        return new ModelQuotas
        {
            TokensPerDay = snapshot.Limits.TokensPerDay,
            TokensPerMonth = snapshot.Limits.TokensPerMonth,
            CostPerDay = snapshot.Limits.CostPerDay,
            CostPerMonth = snapshot.Limits.CostPerMonth,
            Used = snapshot.Counters.Select(c => new QuotaUsage(c.Kind.ToString(), c.PeriodStart, c.Used)).ToList(),
        };
    });

    /// <inheritdoc />
    public ValueTask UpdateQuotasAsync(Principal by, ModelQuotas quotas, CancellationToken ct) => PlaneErrors.Call(Name, () =>
    {
        ArgumentNullException.ThrowIfNull(quotas);
        return administration.UpdateQuotasAsync(Caller(by), by.Workspace.Value, new TenantQuotas
        {
            TokensPerDay = quotas.TokensPerDay,
            TokensPerMonth = quotas.TokensPerMonth,
            CostPerDay = quotas.CostPerDay,
            CostPerMonth = quotas.CostPerMonth,
        }, ct);
    });

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ModelInfo>> ListModelsAsync(Principal by, string connection, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
        (IReadOnlyList<ModelInfo>)(await catalogue.ListModelsAsync(by.Workspace.Value, connection, ct)).Select(ToStudio).ToList());

    /// <inheritdoc />
    public ValueTask<ModelInfo?> DescribeAsync(Principal by, string modelRef, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        if (!ModelRef.TryParse(modelRef, out var reference))
        {
            return null;
        }

        try
        {
            return ToStudio(await catalogue.DescribeAsync(by.Workspace.Value, reference, ct));
        }
        catch (ModelUnknownException)
        {
            return (ModelInfo?)null;
        }
    });

    /// <inheritdoc />
    public ValueTask<RouteInfo?> ResolveAsync(Principal by, string target, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        var parsed = ModelTargets.Parse(target);
        try
        {
            var route = await catalogue.ResolveAsync(by.Workspace.Value, parsed, [], ct);
            return new RouteInfo(route.Models.Select(ToStudio).ToList());
        }
        catch (ModelUnknownException)
        {
            return (RouteInfo?)null;
        }
    });

    /// <inheritdoc />
    public ValueTask<decimal?> EstimateCostAsync(Principal by, string modelRef, long inputTokens, long outputTokens, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        if (!ModelRef.TryParse(modelRef, out var reference))
        {
            return null;
        }

        try
        {
            return catalogue.EstimateCost(await catalogue.DescribeAsync(by.Workspace.Value, reference, ct), inputTokens, outputTokens);
        }
        catch (ModelUnknownException)
        {
            return (decimal?)null;
        }
    });

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<UsageSumRow>> SumUsageAsync(Principal by, UsageSumRequest request, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        ArgumentNullException.ThrowIfNull(request);
        var query = new UsageSumQuery(Filter(request), request.GroupBy.Select(g => Enum.Parse<UsageDimension>(g, ignoreCase: true)).ToList());
        var sums = request.AllWorkspaces
            ? await usage.SumAllTenantsAsync(Caller(by), query, ct)
            : await usage.SumAsync(Caller(by), by.Workspace.Value, query, ct);
        return (IReadOnlyList<UsageSumRow>)sums.Select(s => new UsageSumRow
        {
            Group = s.Group.ToDictionary(g => g.Key.ToString(), g => g.Value),
            Calls = s.Calls,
            InputTokens = s.InputTokens,
            OutputTokens = s.OutputTokens,
            Cost = s.UnpricedCalls > 0 ? null : s.Cost,
            Currency = s.Currency,
            UnpricedCalls = s.UnpricedCalls,
            Duration = s.Duration,
        }).ToList();
    });

    /// <inheritdoc />
    public ValueTask<UsagePageResult> QueryUsageAsync(Principal by, UsageQueryRequest request, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        ArgumentNullException.ThrowIfNull(request);
        var page = await usage.QueryAsync(Caller(by), by.Workspace.Value, new UsageQuery(Filter(request)) { PageSize = request.PageSize, Cursor = request.Cursor }, ct);
        return new UsagePageResult(page.Records.Select(r => new UsageRecordView(r.Id, r.Kind.ToString(), r.Connection, r.Model)
        {
            InputTokens = r.InputTokens,
            OutputTokens = r.OutputTokens,
            Cost = r.Cost,
            Currency = r.Currency,
            Outcome = r.Outcome.ToString(),
            Feature = r.Feature,
            OccurredAt = r.OccurredAt,
            Duration = r.Duration,
            RunId = r.Tags.RunId,
        }).ToList(), page.NextCursor);
    });

    /// <inheritdoc />
    public ValueTask<IChatClient> GetChatClientAsync(Principal by, string target, string feature, ModelTags tags, CancellationToken ct) => PlaneErrors.Call(Name, () =>
    {
        ArgumentNullException.ThrowIfNull(tags);
        return gateway.GetChatClientAsync(new ModelRequest
        {
            Tenant = by.Workspace.Value,
            Target = ModelTargets.Parse(target),
            Use = new ModelUse(feature)
            {
                Lane = tags.Background ? ModelLane.Background : ModelLane.Interactive,
                Tags = new ModelCallTags { RunId = tags.RunId, SessionId = tags.SessionId, UserId = tags.UserId, Agent = tags.Agent, ResourceId = tags.ResourceId, Extra = tags.Extra },
            },
        }, ct);
    });

    /// <inheritdoc />
    public ValueTask<ErasureReport> DeleteTenantAsync(Principal by, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        var deletion = await administration.DeleteTenantAsync(Caller(by), by.Workspace.Value, ct);
        return new ErasureReport(Name)
        {
            Removed = new Dictionary<string, long>
            {
                ["settingsVersions"] = deletion.SettingsVersions,
                ["usageRecords"] = deletion.Usage.Records,
                ["usageDailyRows"] = deletion.Usage.DailyRows,
                ["quotaCounters"] = deletion.Usage.Counters,
            },
        };
    });

    /// <inheritdoc />
    public ValueTask ExportTenantAsync(Principal by, Stream destination, CancellationToken ct) =>
        PlaneErrors.Call(Name, () => administration.ExportTenantAsync(Caller(by), by.Workspace.Value, destination, ct));

    private static GatewayUsageFilter Filter(Planes.UsageFilter request) => new()
    {
        From = request.From,
        To = request.To,
        Connection = request.Connection,
        Model = request.Model,
        Feature = request.Feature,
        Tags = request.RunId is null && request.SessionId is null && request.UserId is null
            ? ModelCallTags.None
            : new ModelCallTags { RunId = request.RunId, SessionId = request.SessionId, UserId = request.UserId },
    };

    internal static ModelSettings ToStudio(TenantModelSettings settings) => new()
    {
        Connections = settings.Connections.ToDictionary(c => c.Key, c => new ModelConnection
        {
            Provider = c.Value.Provider,
            Endpoint = c.Value.Endpoint,
            Settings = c.Value.Settings,
            Secret = c.Value.Credential?.Name,
            AllowInsecureTransport = c.Value.AllowInsecureTransport,
        }),
        PermittedConnections = settings.PermittedConnections,
        PermittedModels = settings.PermittedModels,
        Routes = settings.Routes.ToDictionary(r => r.Key, r => (IReadOnlyList<string>)r.Value.Select(m => m.ToString()).ToList()),
        Defaults = settings.Defaults.ToDictionary(d => d.Key.ToString().ToLowerInvariant(), d => d.Value.ToString()),
        RateLimits = settings.RateLimits.ToDictionary(r => r.Key, r => new ModelRateLimit(r.Value.RequestsPerMinute, r.Value.TokensPerMinute)),
        CaptureContent = settings.CaptureContent,
        RetentionDays = settings.RetentionDays,
    };

    internal static TenantModelSettings ToGateway(ModelSettings settings, TenantModelSettings current) => current with
    {
        Connections = settings.Connections.ToDictionary(c => c.Key, c => new TenantConnection
        {
            Provider = c.Value.Provider,
            Endpoint = c.Value.Endpoint,
            Settings = c.Value.Settings,
            Credential = c.Value.Secret is { } secret ? new SecretReference(secret) : null,
            AllowInsecureTransport = c.Value.AllowInsecureTransport,
        }),
        PermittedConnections = settings.PermittedConnections,
        PermittedModels = settings.PermittedModels,
        Routes = settings.Routes.ToDictionary(r => r.Key, r => (IReadOnlyList<ModelRef>)r.Value.Select(ModelRef.Parse).ToList()),
        Defaults = settings.Defaults.ToDictionary(d => Enum.Parse<ModelKind>(d.Key, ignoreCase: true), d => ModelRef.Parse(d.Value)),
        RateLimits = settings.RateLimits.ToDictionary(r => r.Key, r => new ConnectionRateLimit(r.Value.RequestsPerMinute, r.Value.TokensPerMinute)),
        CaptureContent = settings.CaptureContent,
        RetentionDays = settings.RetentionDays,
    };

    private static ModelInfo ToStudio(ModelDescriptor descriptor) => new(descriptor.Reference.ToString(), descriptor.Kind.ToString())
    {
        Capabilities = Enum.GetValues<ModelCapabilities>().Where(c => c != ModelCapabilities.None && descriptor.Capabilities.HasFlag(c)).Select(c => c.ToString()).ToList(),
        ContextWindow = descriptor.ContextWindow,
        MaxOutputTokens = descriptor.MaxOutputTokens,
        EmbeddingDimensions = descriptor.EmbeddingDimensions,
    };
}

/// <summary>The components' versions, and whether this Studio supports them (L06, section 8): the major version this build was tested against.</summary>
internal static class PlaneVersions
{
    public const int SupportedMajor = 1;

    public static PlaneHealth Health(Type componentType)
    {
        var assembly = componentType.Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? assembly.GetName().Version?.ToString();
        var major = assembly.GetName().Version?.Major ?? 0;
        return new PlaneHealth(Reachable: true, version, Supported: major == SupportedMajor) { Detail = "in process" };
    }
}
