namespace Prism.Agents.Hosting;

/// <summary>What a run host says of itself (design 08, section 1).</summary>
/// <param name="Id">The host's identifier, such as <c>in-process</c>.</param>
/// <param name="Durable">Whether a run survives the process that holds it. The in-process host is not durable.</param>
/// <param name="Capabilities">What the host does beyond the port's minimum.</param>
public sealed record RunHostDescriptor(string Id, bool Durable, RunHostCapabilities Capabilities);
