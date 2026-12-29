using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Operations;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Plugins;

namespace PrismRag.Platform.Endpoints;

/// <summary>What the host says about itself.</summary>
/// <param name="Product">The name of the product.</param>
/// <param name="Version">The version of the build.</param>
/// <param name="Environment">The environment the host runs in.</param>
/// <param name="Roles">The roles this host runs.</param>
/// <param name="Plugins">The plugins of this host.</param>
/// <param name="Telemetry">Whether and under which name this host exports its telemetry.</param>
internal sealed record SystemInfo(
    string Product,
    string Version,
    string Environment,
    IReadOnlyList<string> Roles,
    IReadOnlyList<PluginInfo> Plugins,
    TelemetryInfo Telemetry);

/// <summary>Where the logs, traces and metrics of the host go.</summary>
/// <param name="Exporting">True when an OTLP endpoint is configured, so that telemetry leaves the process.</param>
/// <param name="ServiceName">The name the telemetry of this host appears under.</param>
internal sealed record TelemetryInfo(bool Exporting, string ServiceName);

/// <summary>One plugin of the host.</summary>
/// <param name="Id">The id of the plugin.</param>
/// <param name="DisplayName">Its name.</param>
/// <param name="Version">Its version.</param>
/// <param name="Status">Whether it is loaded: <c>enabled</c> or <c>disabled</c>.</param>
/// <param name="Implements">The ports it implements.</param>
/// <param name="Health">Its last health report, when it has one: <c>healthy</c>, <c>degraded</c> or <c>unhealthy</c>.</param>
internal sealed record PluginInfo(string Id, string DisplayName, string Version, string Status, IReadOnlyList<string> Implements, string? Health);

/// <summary>The endpoints under <c>/rag/v1/system</c>.</summary>
internal static class SystemEndpoints
{
    /// <summary>Maps <c>GET /rag/v1/system/info</c>.</summary>
    public static IEndpointRouteBuilder MapSystemEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapGet("/rag/v1/system/info", GetInfo)
            .WithName("GetSystemInfo")
            .WithTags("System")
            .AllowAnonymousBecause("The version, roles and plugins of the host, which the web client reads before sign-in.")
            .WithSummary("The version, the roles and the plugins of this host.")
            .Produces<SystemInfo>();

        return endpoints;
    }

    private static SystemInfo GetInfo(HostRoleOptions roles, PluginRegistry registry, IHostEnvironment environment, IConfiguration configuration) => new(
        "Prism-RAG",
        HostHeartbeatService.BuildVersion,
        environment.EnvironmentName,
        roles.RoleNames,
        [.. registry.Plugins.Select(plugin => new PluginInfo(
            plugin.Manifest.Id,
            plugin.Manifest.DisplayName,
            plugin.Manifest.Version.ToString(),
            plugin.Status == PluginStatus.Enabled ? "enabled" : "disabled",
            [.. plugin.Manifest.Implements.Select(port => port.Value)],
            HealthName(plugin.Health?.State)))],
        new TelemetryInfo(
            !string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]),
            configuration["OTEL_SERVICE_NAME"] is { Length: > 0 } name ? name : environment.ApplicationName));

    private static string? HealthName(HealthState? state) => state switch
    {
        HealthState.Healthy => "healthy",
        HealthState.Degraded => "degraded",
        HealthState.Unhealthy => "unhealthy",
        _ => null,
    };
}
