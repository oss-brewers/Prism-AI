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
}
