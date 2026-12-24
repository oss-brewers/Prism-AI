using Prism.Agents.Events;

namespace Prism.Agents.Hosting;

/// <summary>An event of a run as its host delivers it (design 08, section 1): with the host's sequence, gap-free per run for a stored event and
/// 0 for a text delta, which is delivered live and never stored.</summary>
/// <param name="Run">The run.</param>
/// <param name="Sequence">The host's sequence; 0 for a transient event.</param>
/// <param name="At">When the event happened.</param>
/// <param name="Event">The event.</param>
public sealed record RunHostEvent(RunId Run, long Sequence, DateTimeOffset At, RunEvent Event);
