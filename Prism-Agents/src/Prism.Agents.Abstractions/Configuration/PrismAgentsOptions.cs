namespace Prism.Agents;

/// <summary>The settings of Prism-Agents, bound from .NET configuration under <c>Prism:Agents</c> and validated when the host starts
/// (design 01, section 7; design 11, section 8; PLT-6, EXT-3). Each section is added by the work package that gives it content.</summary>
public sealed class PrismAgentsOptions
{
    /// <summary>The configuration section of every setting: <c>Prism:Agents</c>.</summary>
    public const string SectionName = "Prism:Agents";

    /// <summary>Single-tenant or a resolver; the deletion grace period and deadline (<c>Prism:Agents:Tenancy</c>).</summary>
    public TenancyOptions Tenancy { get; set; } = new();

    /// <summary>The default limits of a run, and their ceilings (<c>Prism:Agents:Limits</c>).</summary>
    public LimitsOptions Limits { get; set; } = new();

    /// <summary>The stores; the in-memory stores' capacity and whether production may use them (<c>Prism:Agents:Stores</c>).</summary>
    public StoresOptions Stores { get; set; } = new();

    /// <summary>The deployment's tool policy, which a tenant's narrows (<c>Prism:Agents:Tools</c>).</summary>
    public ToolsOptions Tools { get; set; } = new();

    /// <summary>The deployment's sandbox policy: the provider, the minimum isolation level, the limits, the destinations (<c>Prism:Agents:Sandbox</c>).</summary>
    public SandboxOptions Sandbox { get; set; } = new();

    /// <summary>The maximum age of a fetched secret (<c>Prism:Agents:Secrets</c>).</summary>
    public SecretsOptions Secrets { get; set; } = new();

    /// <summary>Content capture (<c>Prism:Agents:Telemetry</c>).</summary>
    public TelemetryOptions Telemetry { get; set; } = new();

    /// <summary>Whether what a resumed step needs exactly may be redacted at once (<c>Prism:Agents:Redaction</c>).</summary>
    public RedactionOptions Redaction { get; set; } = new();

    /// <summary>The limits of the file store: the size of a file, of a run's files and of a tenant's, the media types (<c>Prism:Agents:Files</c>).</summary>
    public FilesOptions Files { get; set; } = new();

    /// <summary>The outbound guard's limits on calls to destinations a model, a tool or a tenant chose (<c>Prism:Agents:Http</c>).</summary>
    public HttpOptions Http { get; set; } = new();

    /// <summary>The run hosts: the in-process host's event log, retention and retries (<c>Prism:Agents:RunHost</c>).</summary>
    public RunHostOptions RunHost { get; set; } = new();

    /// <summary>The deployment's default quotas: <c>Prism:Agents:Quotas</c> (WP-3.4).</summary>
    public QuotasOptions Quotas { get; set; } = new();

    /// <summary>How long a new session may be continued (<c>Prism:Agents:Sessions</c>; WP-5.1).</summary>
    public SessionsOptions Sessions { get; set; } = new();

    /// <summary>The deployment's approval rules, whether a tenant may relax an author's, approval on expiry and the default expiry
    /// (<c>Prism:Agents:Approvals</c>; WP-4.6).</summary>
    public ApprovalsOptions Approvals { get; set; } = new();

    /// <summary>The retention of runs and files, the bounds of a tenant's retention, and how often the retention service runs
    /// (<c>Prism:Agents:Retention</c>; WP-3.10).</summary>
    public RetentionOptions Retention { get; set; } = new();
}
