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

    /// <summary>Whether a run's input may carry a part by reference (<c>Prism:Agents:Files:AllowUriInput</c>; design 04, section 9.2).</summary>
    public bool AllowUriInput { get; init; }

    /// <summary>The kinds of hosted tool the deployment permits (<c>Prism:Agents:Tools:HostedTools</c>; design 05, section 10): none by default. A
    /// tenant's permission of a kind counts only where the deployment permits it too (WP-9.4, R-4).</summary>
    public IReadOnlyList<HostedToolKind> HostedTools { get; init; } = [];

    /// <summary>The ceiling of a tenant's own limit on concurrent runs; none when null (<c>Prism:Agents:Quotas:MaxConcurrentRuns</c>, else
    /// <c>DefaultConcurrentRuns</c>; WP-9.4, R-3).</summary>
    public int? ConcurrentRunsCeiling { get; init; }

    /// <summary>The hosts at which a tenant may register an MCP server of its own (<c>Prism:Agents:Tools:McpServerHosts</c>; design 09, section 2):
    /// none by default.</summary>
    public IReadOnlyList<string> McpServerHosts { get; init; } = [];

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
            HostedTools = options.Tools.HostedTools is { } hosted ? [.. hosted.Where(Enum.IsDefined).Distinct()] : [],
            McpServerHosts = options.Tools.McpServerHosts is { } mcpHosts ? [.. mcpHosts.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim())] : [],
            AllowUriInput = options.Files?.AllowUriInput ?? false,
            ConcurrentRunsCeiling = ConcurrentRunQuota.Ceiling(options.Quotas),
        };
    }
}
