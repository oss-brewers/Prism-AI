namespace Prism.Agents;

/// <summary>The deployment's rules for sessions (design 07, section 2): <c>Prism:Agents:Sessions</c>.</summary>
public sealed class SessionsOptions
{
    /// <summary>How long a new session may be continued, from its creation: its <c>expires_at</c>, after which a start that continues it is
    /// refused with <c>session.expired</c> and retention may purge it. Kept until deleted when null. Default: null.</summary>
    public TimeSpan? Retention { get; set; }
}
