using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Plugins;

namespace PrismRag.Infrastructure.Plugins;

/// <summary>
/// The readiness of a host as far as its plugins go. The host is not ready while a plugin that serves a
/// selected infrastructure port is unhealthy; it is degraded while any other plugin is unhealthy or degraded.
/// A host registers it among its health checks, so that <c>/health/ready</c> reflects the plugin registry.
/// </summary>
public sealed class PluginReadinessCheck(PluginRegistry registry, PortSelectionOptions selection) : IHealthCheck
{
    /// <summary>The name the check is registered under.</summary>
    public const string Name = "plugins";

    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var essential = PortId.Infrastructure
            .Select(port => selection.ProviderFor(port) is { } key ? registry.FindProvider(port, key)?.PluginId : null)
            .Where(id => id is not null)
            .ToHashSet(StringComparer.Ordinal);

        var troubled = registry.Plugins
            .Where(plugin => plugin.Status == PluginStatus.Enabled && plugin.Health is { State: not HealthState.Healthy })
            .ToArray();
        var data = troubled.ToDictionary(plugin => plugin.Manifest.Id, plugin => (object)$"{plugin.Health!.State}: {plugin.Health.Description}", StringComparer.Ordinal);

        var blocking = troubled.Where(plugin => plugin.Health!.State == HealthState.Unhealthy && essential.Contains(plugin.Manifest.Id)).ToArray();
        if (blocking.Length > 0)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy(
                $"A plugin that serves a selected infrastructure port is unhealthy: {string.Join(", ", blocking.Select(plugin => plugin.Manifest.Id))}.", data: data));
        }

        return Task.FromResult(troubled.Length > 0
            ? HealthCheckResult.Degraded($"Plugins with trouble: {string.Join(", ", troubled.Select(plugin => plugin.Manifest.Id))}.", data: data)
            : HealthCheckResult.Healthy());
    }
}
