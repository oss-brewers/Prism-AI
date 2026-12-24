namespace Prism.Agents.Hosting;

/// <summary>What a run host answered to a start (design 08, section 1).</summary>
/// <param name="Duplicate">Whether the run had been started before; a second start with the same run changes nothing.</param>
/// <param name="HostReference">The host's reference to the run.</param>
public sealed record RunHostStart(bool Duplicate, string HostReference);
