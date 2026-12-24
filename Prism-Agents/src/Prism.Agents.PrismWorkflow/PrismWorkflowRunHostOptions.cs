namespace Prism.Agents.PrismWorkflow;

/// <summary>The settings of the Prism AI Workflow host, bound from <c>Prism:Agents:RunHost:PrismWorkflow</c> (design 08, sections 3.2, 3.8 and
/// 3.9), with <see cref="VersionGrace"/> from <c>Prism:Agents:RunHost:VersionGrace</c>. Validated when the host starts.</summary>
public sealed class PrismWorkflowRunHostOptions
{
    /// <summary>The configuration section of these settings.</summary>
    public const string SectionName = "Prism:Agents:RunHost:PrismWorkflow";

    /// <summary>The key of <see cref="VersionGrace"/>.</summary>
    public const string VersionGraceKey = "Prism:Agents:RunHost:VersionGrace";

    /// <summary>How many times an instance is attempted before a failure of the host ends its run with <c>host.retries_exhausted</c>
    /// (<c>StartInstanceRequest.MaxAttempts</c>). At least 1; 3 by default.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>The name of this process, as the segments' commits and Prism AI Workflow's leases name it; the machine and the process when
    /// unset.</summary>
    public string? HostInstance { get; set; }

    /// <summary>How long a process that is stopping waits for its runs to reach a step boundary before it gives them up, to be resumed from
    /// their last checkpoint by another (design 08, section 3.8). Positive; 20 seconds by default, within the 30 seconds that a stop is
    /// allowed.</summary>
    public TimeSpan DrainGrace { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>How often the projector looks for runs whose instance stored events in another process (design 08, section 3.6). Positive;
    /// 5 seconds by default.</summary>
    public TimeSpan ProjectionSweepInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a version of an agent that this process no longer holds stays resolvable for its runs in flight, counted from the
    /// last time a process reported it (<c>agent_versions.last_seen_at</c>; design 08, section 3.9). Within it, a claim of such a run is
    /// rescheduled so that a process that holds the version takes it; past it, the run ends with <c>agent.version_unavailable</c>. Positive;
    /// 15 minutes by default.</summary>
    public TimeSpan VersionGrace { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How often this process reports the versions of agents it holds (design 08, section 3.9). Positive, and shorter than
    /// <see cref="VersionGrace"/>; 5 minutes by default.</summary>
    public TimeSpan VersionReportInterval { get; set; } = TimeSpan.FromMinutes(5);
}
