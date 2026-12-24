namespace Prism.Agents;

/// <summary>The settings of telemetry, under <c>Prism:Agents:Telemetry</c> (design 11, sections 2, 3 and 5).</summary>
public sealed class TelemetryOptions
{
    /// <summary>Whether prompt and response content may reach a span (OBS-4). Content is captured for a tenant only when this and the tenant's
    /// <c>CaptureContent</c> are both on, and then only after the redactor, with the purpose <c>Telemetry</c>. Default: false.</summary>
    public bool CaptureContent { get; set; }

    /// <summary>Whether the tenant is a dimension of every metric (TEN-10). Off by default: a deployment with thousands of tenants would
    /// otherwise multiply every series by that number.</summary>
    public bool MetricsByTenant { get; set; }

    /// <summary>How a segment of a run that resumes, after a park or in another process, joins the run's trace (design 11, section 2).
    /// Default: <see cref="TelemetryResumeMode.Continue"/>.</summary>
    public TelemetryResumeMode ResumeMode { get; set; } = TelemetryResumeMode.Continue;
}

/// <summary>How a resumed segment of a run joins the run's trace (<c>Prism:Agents:Telemetry:ResumeMode</c>).</summary>
public enum TelemetryResumeMode
{
    /// <summary>The segment's span is a child of the trace context the run was started in, so the trace id is the same, and it carries a link to
    /// that context for a backend that does not attach late spans.</summary>
    Continue = 0,

    /// <summary>The segment starts a new trace, with a link to the trace context the run was started in.</summary>
    Link = 1,
}
