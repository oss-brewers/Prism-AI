namespace Prism.Agents.Tenancy;

/// <summary>A tenant's retention periods (design 02, section 10; design 09, section 2; NFR-SEC-2): each replaces the deployment's, within the
/// bounds the deployment sets (<c>Prism:Agents:Retention:Minimum</c> and <c>Maximum</c>). A period outside them is refused when written with
/// <c>settings.exceeds_deployment</c>, and brought within them when read. Audit records keep their own retention, which only the command-line tool
/// applies (<c>prism-agents audit purge</c>).</summary>
public sealed record RetentionSettings
{
    /// <summary>How long a finished run is kept, with its journal, context items and files, after it ended; the deployment's
    /// <c>Prism:Agents:Retention:Runs</c> when null.</summary>
    public TimeSpan? Runs { get; init; }

    /// <summary>How long a new session may be continued, from its creation: its expiry, after which a start that continues it is refused and
    /// retention deletes it; the deployment's <c>Prism:Agents:Sessions:Retention</c> when null. A change applies to sessions created after it.</summary>
    public TimeSpan? Sessions { get; init; }
}
