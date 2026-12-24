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
    /// <summary>The shortest retention period a tenant may set (<c>Prism:Agents:Retention:Minimum</c>; WP-3.10).</summary>
    public TimeSpan RetentionMinimum { get; init; } = TimeSpan.FromDays(1);

    /// <summary>The longest retention period a tenant may set; no bound when null (<c>Prism:Agents:Retention:Maximum</c>; WP-3.10).</summary>
    public TimeSpan? RetentionMaximum { get; init; }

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
            destinations)
        {
            RetentionMinimum = options.Retention?.Minimum ?? TimeSpan.FromDays(1),
            RetentionMaximum = options.Retention?.Maximum,
        };
    }
}
