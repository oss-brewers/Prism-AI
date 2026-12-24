namespace Prism.Agents;

/// <summary>The settings of the run hosts, under <c>Prism:Agents:RunHost</c> (design 08, section 2).</summary>
public sealed class RunHostOptions
{
    /// <summary>The in-process host (<c>Prism:Agents:RunHost:InProcess</c>).</summary>
    public InProcessRunHostOptions InProcess { get; set; } = new();
}
