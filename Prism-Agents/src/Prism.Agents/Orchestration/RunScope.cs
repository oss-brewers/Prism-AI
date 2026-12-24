using Prism.Agents.Hosting;
using Prism.Agents.Storage;

namespace Prism.Agents.Orchestration;

/// <summary>The run whose step is executing on the calling context (design 04, section 10.2): its record, its step and the segment of the
/// host that holds it. A child started from a tool of that step joins the run's tree, and its events reach the host through the run's segment.
/// The stepper enters a scope for the time of a step's execution; nothing outside a step sees one.</summary>
internal sealed class RunScope
{
    private static readonly AsyncLocal<RunScope?> Ambient = new();

    private RunScope(RunRecord run, int step, IRunSegment segment)
    {
        Run = run;
        Step = step;
        Segment = segment;
    }

    /// <summary>The scope of the step executing on the calling context, or null.</summary>
    public static RunScope? Current => Ambient.Value;

    /// <summary>The run's record, as the step read it.</summary>
    public RunRecord Run { get; }

    /// <summary>The step.</summary>
    public int Step { get; }

    /// <summary>The segment of the host that holds the run.</summary>
    public IRunSegment Segment { get; }

    /// <summary>Enters the scope of a step; disposing it restores the scope that was current before.</summary>
    /// <param name="run">The run's record.</param>
    /// <param name="step">The step.</param>
    /// <param name="segment">The host's segment.</param>
    /// <returns>What leaves the scope.</returns>
    public static IDisposable Enter(RunRecord run, int step, IRunSegment segment)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(segment);
        var previous = Ambient.Value;
        Ambient.Value = new RunScope(run, step, segment);
        return new Exit(previous);
    }

    private sealed class Exit(RunScope? previous) : IDisposable
    {
        public void Dispose() => Ambient.Value = previous;
    }
}
