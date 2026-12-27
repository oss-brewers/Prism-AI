using Prism.Studio.Canvas;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;

namespace Prism.Studio.Nodes.Execution;

/// <summary>
/// Counts the node starts of one run against its step limit (design document 04, section 6.6). The count is kept in the
/// run's state, each node executor's starts under its own key (its id) in the scope <see cref="NodeExecutor.StepsScope"/>,
/// so that it is checkpointed with the run and holds across a resume on any replica; one key per executor because two
/// executors may not write the same key in one superstep. The executors of a superstep run concurrently and see the state
/// as it was when the superstep began, so the starts are counted here too, in memory, from what the state held when the
/// counter began: a run never starts more nodes than its limit, even when many start at once or when a superstep failed
/// and its starts never reached the state. The compiler makes one for each workflow it compiles, which one run owns at a
/// time, and each node executor of the workflow registers with it.
/// </summary>
public sealed class RunStepCounter
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _executors = new(StringComparer.Ordinal);
    private string[]? _snapshot;
    private int? _started;

    /// <summary>The ids of the executors whose starts are counted, whose keys hold the run's starts.</summary>
    public IReadOnlyCollection<string> Executors
    {
        get
        {
            lock (_gate)
            {
                return _snapshot ??= [.. _executors.Order(StringComparer.Ordinal)];
            }
        }
    }

    /// <summary>Adds an executor whose starts are counted.</summary>
    public void Register(string executorId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executorId);
        lock (_gate)
        {
            if (_executors.Add(executorId))
            {
                _snapshot = null;
            }
        }
    }

    /// <summary>
    /// Counts a node start, given the starts the run's state held when the current superstep began. The count in memory
    /// begins from the state, and goes on from there: it holds starts the state does not hold yet, those of the current
    /// superstep or of one that failed. A state of no starts is a run that is starting, whose first superstep starts only
    /// its entry node, so the count begins again, as it does when the state holds more starts than the count.
    /// </summary>
    /// <param name="committed">The starts the run's state held when the current superstep began.</param>
    /// <param name="maximum">The most starts the run may make.</param>
    /// <returns>The run-wide number of this start, from 1, or null when it would go past the limit; a refused start is not counted.</returns>
    public int? TryStart(int committed, int maximum)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(committed);
        lock (_gate)
        {
            var started = _started is { } counted && committed != 0 ? Math.Max(counted, committed) : committed;
            if ((long)started + 1 > maximum)
            {
                _started = started;
                return null;
            }

            _started = started + 1;
            return _started;
        }
    }

    /// <summary>Forgets the starts counted in memory, as when the run is restored from a checkpoint: the next start counts from the state.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _started = null;
        }
    }
}
