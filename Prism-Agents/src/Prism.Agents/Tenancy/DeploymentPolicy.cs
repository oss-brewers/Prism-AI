using Prism.Agents.Sandbox;
using Prism.Agents.Tools;

namespace Prism.Agents.Tenancy;

/// <summary>What the deployment allows, against which a tenant's settings are narrowed (design 09, section 2): read from <c>Prism:Agents</c>.</summary>
internal sealed record DeploymentPolicy(
    RunLimits LimitCeiling,
    IReadOnlyList<string>? AllowedTools,
    ToolRisk MaxRisk,
    bool CaptureContent,
    SandboxIsolation SandboxMinimum,
    SandboxLimits SandboxLimits,
    IReadOnlyList<SandboxDestination> SandboxDestinations)
{
    public static DeploymentPolicy From(PrismAgentsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var destinations = new List<SandboxDestination>();
        foreach (var text in options.Sandbox.AllowedDestinations ?? [])
        {
            if (SandboxDestination.TryParse(text, out var destination) && !destinations.Contains(destination))
            {
                destinations.Add(destination);
            }
        }

        return new DeploymentPolicy(
            RunLimits.FromOptions(options.Limits.Ceiling),
            options.Tools.Allowed is { } allowed ? [.. allowed.Distinct(StringComparer.Ordinal)] : null,
            options.Tools.MaxRisk,
            options.Telemetry.CaptureContent,
            options.Sandbox.EffectiveMinimum(options.Tenancy),
            SandboxLimits.FromOptions(options.Sandbox.Limits),
            destinations);
    }
}
