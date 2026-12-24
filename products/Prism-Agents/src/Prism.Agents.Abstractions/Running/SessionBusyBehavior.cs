namespace Prism.Agents;

/// <summary>What a start does when another run is advancing the session it continues (design 07, section 2).</summary>
public enum SessionBusyBehavior
{
    /// <summary>The start is refused with <c>session.busy</c>, a conflict that a retry can pass. The default.</summary>
    Refuse,

    /// <summary>The start waits until the run that holds the session has ended, within the call's cancellation, and then starts.</summary>
    Queue,
}
