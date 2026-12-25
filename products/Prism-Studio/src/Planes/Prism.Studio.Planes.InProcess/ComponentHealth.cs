using System.Reflection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Prism.Studio.Planes.InProcess;

/// <summary>The health of a component in this process (L06, section 8): its own health checks, which its registration added to the host's,
/// run by name. Prism Gateway's are named <c>prism-gateway-*</c>; every other check that is not Studio's own (<c>prism-studio-*</c>) is
/// Prism-Agents' or the Prism AI Workflow host's beneath it, which the agent and run planes share.</summary>
public sealed class ComponentHealth(HealthCheckService checks)
{
    /// <summary>The prefix of Studio's own checks, which a plane never runs, so that a plane's check cannot run itself.</summary>
    public const string StudioPrefix = "prism-studio";

    /// <summary>Prism Gateway's checks.</summary>
    public static bool OwnedByGateway(string name) => name.StartsWith("prism-gateway", StringComparison.Ordinal);

    /// <summary>Prism-Agents' checks and those of the workflow host beneath it.</summary>
    public static bool OwnedByAgents(string name) => !OwnedByGateway(name) && !name.StartsWith(StudioPrefix, StringComparison.Ordinal);

    /// <summary>Runs a component's checks: unreachable when any is unhealthy, naming the failing checks.</summary>
    public async ValueTask<(bool Reachable, string? Detail)> RunAsync(Func<string, bool> owns, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(owns);
        var report = await checks.CheckHealthAsync(r => owns(r.Name), ct);
        var failing = report.Entries.Where(e => e.Value.Status == HealthStatus.Unhealthy).Select(e => e.Key).Order(StringComparer.Ordinal).ToList();
        return failing.Count == 0 ? (true, null) : (false, "Unhealthy: " + string.Join(", ", failing));
    }

    /// <summary>A plane's health: the component's checks where the host has them, and its version against the one this build was tested with.</summary>
    internal static async ValueTask<PlaneHealth> CheckAsync(ComponentHealth? health, string component, Type componentType, Func<string, bool> owns, CancellationToken ct)
    {
        var (reachable, detail) = health is null ? (true, null) : await health.RunAsync(owns, ct);
        var version = PlaneVersions.Of(componentType);
        var supported = PlaneVersions.SupportsComponent(component, version);
        return new PlaneHealth(reachable, version, supported)
        {
            Detail = detail ?? (supported ? "in process" : $"{component} {version} is outside the range this Studio was tested against ({PlaneVersions.Tested(component)})."),
        };
    }
}

/// <summary>The components' versions, and whether this Studio supports them (L06, section 8): the version each was tested at is embedded at build
/// time; a component of the same major version, at that version or later, is supported. An unsupported version is a warning, never a refusal.</summary>
public static class PlaneVersions
{
    /// <summary>The version of a component this build was tested against; null when none is embedded.</summary>
    public static string? Tested(string component) => typeof(PlaneVersions).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "PrismStudio.Tested." + component)?.Value;

    /// <summary>The version of the assembly that holds a component's type, without its build metadata.</summary>
    public static string? Of(Type componentType)
    {
        ArgumentNullException.ThrowIfNull(componentType);
        var assembly = componentType.Assembly;
        return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? assembly.GetName().Version?.ToString();
    }

    /// <summary>Whether a version of a component is supported: the same major version as the tested one, and not older.</summary>
    public static bool SupportsComponent(string component, string? version) => IsWithin(Tested(component), version);

    /// <summary>Whether a version is supported by a tested one.</summary>
    public static bool IsWithin(string? tested, string? version)
    {
        if (Numbers(tested) is not { } floor || Numbers(version) is not { } actual)
        {
            return false;
        }

        return actual.Major == floor.Major && actual >= floor;
    }

    // The numeric part of a semantic version; a pre-release label is not compared.
    private static Version? Numbers(string? version) =>
        version is null ? null : Version.TryParse(version.Split('-', '+')[0], out var parsed) ? parsed : null;
}
