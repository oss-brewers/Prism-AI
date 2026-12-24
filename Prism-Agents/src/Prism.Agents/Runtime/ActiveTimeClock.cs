namespace Prism.Agents.Runtime;

/// <summary>Counts the active time of a step (design 04, section 6; ADR-023): the time its segment runs, measured on the host's clock, and
/// nothing while the run waits for a person or a host. A step whose model response an earlier segment recorded, such as one that waited for an
/// approval, carries the time that call took, which the journal keeps (<c>StartedAt</c> to <c>RespondedAt</c>); the time between the two
/// segments is not counted. The commit adds the total to the run's, so it holds across instances.</summary>
internal sealed class ActiveTimeClock
{
    private readonly TimeProvider _time;
    private readonly long _started;

    private ActiveTimeClock(TimeProvider time)
    {
        _time = time;
        _started = time.GetTimestamp();
    }

    /// <summary>The time carried from an earlier segment of the step.</summary>
    public TimeSpan Carried { get; private set; }

    /// <summary>The step's active time so far.</summary>
    public TimeSpan Elapsed => _time.GetElapsedTime(_started) + Carried;

    /// <summary>Starts counting.</summary>
    /// <param name="time">The host's clock.</param>
    /// <returns>The clock.</returns>
    public static ActiveTimeClock Start(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return new ActiveTimeClock(time);
    }

    /// <summary>Carries the time of a model call that an earlier segment of the step made.</summary>
    /// <param name="startedAt">When the call started.</param>
    /// <param name="respondedAt">When its response was complete.</param>
    public void Carry(DateTimeOffset startedAt, DateTimeOffset respondedAt)
    {
        if (respondedAt > startedAt)
        {
            Carried += respondedAt - startedAt;
        }
    }
}
