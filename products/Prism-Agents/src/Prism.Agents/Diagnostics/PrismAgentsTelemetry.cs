using System.Diagnostics;

namespace Prism.Agents.Diagnostics;

/// <summary>The telemetry of Prism-Agents (design 11, section 1; OBS-1 to OBS-5, PLT-10): one activity source and one meter, both named
/// <see cref="Name"/>, which carry everything, the framework's own instrumentation included. They are built on <c>System.Diagnostics</c> only: the
/// core references no OpenTelemetry package, registers no listener and no exporter, and sends nothing anywhere. A host subscribes to the name,
/// with <c>AddPrismAgentsTelemetry</c> of the OpenTelemetry package or by hand:
/// <code>
/// builder.Services.AddOpenTelemetry()
///     .WithTracing(t =&gt; t.AddSource(PrismAgentsTelemetry.Name))
///     .WithMetrics(m =&gt; m.AddMeter(PrismAgentsTelemetry.Name));
/// </code></summary>
public static class PrismAgentsTelemetry
{
    /// <summary>The name of the activity source and of the meter: <c>Prism.Agents</c>.</summary>
    public const string Name = "Prism.Agents";

    /// <summary>The version of the instrumentation, which the source and the meter carry.</summary>
    public const string Version = "1.0";

    /// <summary>The service name of a process that is Prism-Agents' alone: <c>prism-agents</c>. A library does not name a process; the
    /// OpenTelemetry package sets it on the resource only when the host has chosen no service name.</summary>
    public const string ServiceName = "prism-agents";

    /// <summary>The service namespace of the suite: <c>prism</c>.</summary>
    public const string ServiceNamespace = "prism";

    /// <summary>The activity source of every span Prism-Agents emits itself. The framework's instrumentation and the tool spans of the
    /// function-invoking client are given the same name.</summary>
    public static ActivitySource ActivitySource { get; } = new(Name, Version);
}
