using Microsoft.Extensions.Diagnostics.HealthChecks;
using Prism.Studio.Planes;

namespace Prism.Studio.Host;

/// <summary>A plane's readiness (L06, section 8; L11, section 4): unhealthy when its component does not answer, degraded when the component's
/// version is outside the range this Studio was tested against, which is a warning and never a refusal.</summary>
public sealed class PlaneHealthCheck(IPlane plane) : IHealthCheck
{
    /// <summary>The name of the check of a plane.</summary>
    public static string NameOf(string plane) => $"prism-studio-plane-{plane}";

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var health = await plane.CheckAsync(cancellationToken);
        var data = new Dictionary<string, object> { ["component"] = plane.Component, ["version"] = health.Version ?? "unknown" };
        return !health.Reachable ? HealthCheckResult.Unhealthy(health.Detail ?? $"{plane.Component} does not answer.", data: data)
            : !health.Supported ? HealthCheckResult.Degraded(health.Detail ?? $"{plane.Component} {health.Version} is not a tested version.", data: data)
            : HealthCheckResult.Healthy(health.Detail, data);
    }
}
