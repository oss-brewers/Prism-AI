namespace Prism.Agents;

/// <summary>The settings of telemetry, under <c>Prism:Agents:Telemetry</c> (design 11, section 5). The rest of the section comes with WP-8.1.</summary>
public sealed class TelemetryOptions
{
    /// <summary>Whether prompt and response content may reach a span (OBS-4). Content is captured for a tenant only when this and the tenant's
    /// <c>CaptureContent</c> are both on. Default: false.</summary>
    public bool CaptureContent { get; set; }
}
