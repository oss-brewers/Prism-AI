namespace Prism.Agents.Sandbox;

/// <summary>Whether a sandbox provider can serve (design 10, section 1; design 11, section 7). The health check of WP-8.2 reports it.</summary>
/// <param name="Healthy">Whether the provider can acquire a sandbox now.</param>
/// <param name="Description">Why not, or what was checked; safe to show, with no credential and no internal address.</param>
public sealed record SandboxHealth(bool Healthy, string? Description = null)
{
    /// <summary>Healthy, with nothing more to say.</summary>
    public static SandboxHealth Ok { get; } = new(true);
}
