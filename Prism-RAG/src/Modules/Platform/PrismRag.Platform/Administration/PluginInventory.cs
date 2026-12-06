using Microsoft.Extensions.Configuration;
using PrismRag.Abstractions.Plugins;
using PrismRag.Infrastructure.Plugins;

namespace PrismRag.Platform.Administration;

/// <summary>One plugin of the host, as the plugin inventory shows it (FR-ADM-005).</summary>
/// <param name="Id">The plugin's id.</param>
/// <param name="DisplayName">Its name.</param>
/// <param name="Version">Its version.</param>
/// <param name="ContractVersion">The contract version it was built against.</param>
/// <param name="Kind"><c>infrastructure</c> when it serves an infrastructure port, else <c>catalogue</c>.</param>
/// <param name="Origin">Where it came from: <c>compiled-in</c> or <c>dynamic</c>.</param>
/// <param name="Stability">How settled it is.</param>
/// <param name="License">The SPDX identifier of its licence, when it says.</param>
/// <param name="Status"><c>enabled</c> or <c>disabled</c>.</param>
/// <param name="Implements">The ports it implements: its capabilities.</param>
/// <param name="Providers">The infrastructure providers it registered, as <c>Port:key</c>, and whether each is the one selected.</param>
/// <param name="Health">Its last health report: <c>healthy</c>, <c>degraded</c> or <c>unhealthy</c>; none without a health check, or before one ran.</param>
/// <param name="HealthDescription">What that report said, when it was not healthy.</param>
/// <param name="HealthCheckedAt">When that report was made.</param>
/// <param name="Configuration"><c>valid</c>, <c>invalid</c>, or <c>none</c> for a plugin without settings.</param>
/// <param name="ConfigurationErrors">Why its settings are not valid, each naming the setting.</param>
internal sealed record PluginInventoryEntry(
    string Id,
    string DisplayName,
    string Version,
    string ContractVersion,
    string Kind,
    string Origin,
    string Stability,
    string? License,
    string Status,
    IReadOnlyList<string> Implements,
    IReadOnlyList<PluginProviderEntry> Providers,
    string? Health,
    string? HealthDescription,
    DateTimeOffset? HealthCheckedAt,
    string Configuration,
    IReadOnlyList<string> ConfigurationErrors);

/// <summary>An infrastructure provider a plugin registered.</summary>
/// <param name="Port">The port.</param>
/// <param name="Key">The provider key a deployment selects it by.</param>
/// <param name="Selected">Whether the deployment selected it.</param>
internal sealed record PluginProviderEntry(string Port, string Key, bool Selected);

/// <summary>
/// The plugin inventory of the host (FR-ADM-005): every plugin present, loaded or not, with its version, kind, ports,
/// providers, last health and the state of its settings as the configuration gives them now, so that a plugin that is
/// present but misconfigured shows its validation error.
/// </summary>
internal sealed class PluginInventory(PluginRegistry registry, PortSelectionOptions selection, IConfiguration configuration)
{
    public IReadOnlyList<PluginInventoryEntry> List() =>
        [.. registry.Plugins.Select(plugin =>
        {
            var manifest = plugin.Manifest;
            var problems = PluginHost.SettingsProblems(manifest, configuration);
            return new PluginInventoryEntry(
                manifest.Id,
                manifest.DisplayName,
                manifest.Version.ToString(),
                manifest.ContractVersion,
                manifest.Implements.Any(port => port.IsInfrastructure) ? "infrastructure" : "catalogue",
                plugin.Origin == PluginOrigin.Dynamic ? "dynamic" : "compiled-in",
                manifest.Stability switch { PluginStability.Stable => "stable", PluginStability.Preview => "preview", _ => "experimental" },
                manifest.License,
                plugin.Status == PluginStatus.Enabled ? "enabled" : "disabled",
                [.. manifest.Implements.Select(port => port.Value)],
                [.. registry.Registrations
                    .Where(registration => registration.PluginId == manifest.Id && registration.Key is not null)
                    .Select(registration => new PluginProviderEntry(registration.Port.Value, registration.Key!, selection.ProviderFor(registration.Port) == registration.Key))],
                plugin.Health is { } health ? DependencyHealth.StateName(health.State) : null,
                plugin.Health is { State: not Abstractions.Operations.HealthState.Healthy } troubled ? troubled.Description : null,
                plugin.HealthCheckedAt,
                manifest.OptionsType is null ? "none" : problems.Count == 0 ? "valid" : "invalid",
                problems);
        })];
}
