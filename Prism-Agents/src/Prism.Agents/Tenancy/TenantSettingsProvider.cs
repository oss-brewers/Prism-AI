using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Prism.Agents.Storage;

namespace Prism.Agents.Tenancy;

/// <summary>A tenant's settings in effect, after the narrowing rule (design 09, section 2).</summary>
/// <param name="Tenant">The tenant.</param>
/// <param name="Record">The tenant's record; null for a tenant that was never created, which has the deployment's settings.</param>
/// <param name="Version">The version of the settings; 0 for the deployment's alone.</param>
/// <param name="Settings">The settings, every member resolved against the deployment's.</param>
/// <param name="Clamped">The fields whose stored value was wider than the deployment's, and was clamped.</param>
internal sealed record EffectiveTenantSettings(TenantId Tenant, TenantRecord? Record, int Version, TenantSettings Settings, IReadOnlyList<string> Clamped);

/// <summary>Reads a tenant's settings in effect (design 09, section 2; TEN-5, TEN-13). The tenant's record is read on every call, so its status
/// and its current version are never stale; the settings of one version are immutable, and are cached for
/// <c>Prism:Agents:Tenancy:SettingsCacheExpiry</c> after the narrowing rule has been applied to them. A change of the settings is a new
/// version, which the next read sees: it applies to the next run without a restart, while a run in flight asks for the version it started
/// under. A store that cannot be read refuses, with <c>tenant.unavailable</c> (design 09, section 10).</summary>
internal sealed class TenantSettingsProvider(ITenantStore store, IOptions<PrismAgentsOptions> options, TimeProvider time, ILoggerFactory? loggers = null)
{
    private readonly ConcurrentDictionary<(TenantId Tenant, DateTimeOffset Created, int Version), Entry> _cache = new();
    private readonly ILogger _logger = (ILogger?)loggers?.CreateLogger<TenantSettingsProvider>() ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
    private readonly DeploymentPolicy _deployment = DeploymentPolicy.From(options.Value);

    /// <summary>What the deployment allows.</summary>
    public DeploymentPolicy Deployment => _deployment;

    /// <summary>The tenant's settings in effect: the current version, or the version a run started under.</summary>
    public async ValueTask<EffectiveTenantSettings> GetAsync(TenantId tenant, int? version, CancellationToken ct)
    {
        TenantRecord? record;
        TenantSettingsVersion? stored = null;
        var wanted = version;
        try
        {
            record = await store.GetAsync(tenant, ct);
            wanted ??= record?.SettingsVersion ?? 0;
            if (record is null || wanted == 0)
            {
                return new EffectiveTenantSettings(tenant, record, 0, SettingsNarrowing.Narrow(null, _deployment).Settings, []);
            }

            var key = (tenant, record.CreatedAt, wanted.Value);
            var now = time.GetUtcNow();
            if (_cache.TryGetValue(key, out var entry) && now - entry.ReadAt < options.Value.Tenancy.SettingsCacheExpiry)
            {
                return entry.Settings with { Record = record };
            }

            stored = await store.ReadSettingsAsync(tenant, wanted, ct);
            if (stored is null)
            {
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.TenantUnavailable,
                    $"The tenant '{tenant}' has no version {wanted} of its settings."));
            }

            var (settings, clamped) = SettingsNarrowing.Narrow(stored.Settings, _deployment);
            if (clamped.Count > 0)
            {
                _logger.LogWarning("The settings of the tenant {Tenant} at version {Version} are wider than the deployment allows, and were clamped: {Fields}.",
                    tenant, wanted, string.Join(", ", clamped));
            }

            var effective = new EffectiveTenantSettings(tenant, record, wanted.Value, settings, clamped);
            _cache[key] = new Entry(effective, now);
            return effective;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (AgentException exception) when (exception.Error.Code == AgentErrorCodes.TenantUnavailable)
        {
            throw;
        }
        catch (Exception exception) when (exception is not ArgumentException)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.TenantUnavailable,
                $"The settings of the tenant '{tenant}' could not be read. A retry can succeed."), exception);
        }
    }

    private sealed record Entry(EffectiveTenantSettings Settings, DateTimeOffset ReadAt);
}
