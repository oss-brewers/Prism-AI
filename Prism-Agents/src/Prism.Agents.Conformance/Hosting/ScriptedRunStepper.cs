using System.Collections.Concurrent;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;

namespace Prism.Agents.Conformance.Hosting;

/// <summary>A stepper that follows a script, for <c>TCK-RUNHOST</c> (design 08, section 8): the suite drives it, so the suite tests the host and
/// nothing else. Each advance records the cursor, the answers and the segment it was given, emits a stored <c>step.started</c>, a transient text
/// delta and, unless the advance throws or holds, a stored <c>step.completed</c>, and does what its script says next; when the script is used up,
/// the run completes.</summary>
public sealed class ScriptedRunStepper : IRunStepper
{
    private readonly ConcurrentDictionary<RunId, ConcurrentQueue<ScriptedAdvance>> _scripts = new();
    private readonly ConcurrentDictionary<RunId, List<RecordedAdvance>> _advances = new();
    private readonly TimeProvider _time;

    /// <summary>Creates a stepper.</summary>
    /// <param name="time">The clock of its events; the system's when null.</param>
    public ScriptedRunStepper(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>Adds to a run's script.</summary>
    /// <param name="run">The run.</param>
    /// <param name="advances">What its next advances do, in order.</param>
    /// <returns>This stepper.</returns>
    public ScriptedRunStepper Script(RunId run, params ScriptedAdvance[] advances)
    {
        ArgumentNullException.ThrowIfNull(advances);
        var queue = _scripts.GetOrAdd(run, _ => new ConcurrentQueue<ScriptedAdvance>());
        foreach (var advance in advances)
        {
            queue.Enqueue(advance);
        }

        return this;
    }

    /// <summary>The advances of a run so far, in order.</summary>
    /// <param name="run">The run.</param>
    /// <returns>The advances.</returns>
    public IReadOnlyList<RecordedAdvance> Advances(RunId run)
    {
        var list = _advances.GetOrAdd(run, _ => []);
        lock (list)
        {
            return [.. list];
        }
    }

    /// <summary>Waits until a run has been advanced a number of times.</summary>
    /// <param name="run">The run.</param>
    /// <param name="count">The advances to wait for.</param>
    /// <param name="ct">Stops the waiting.</param>
    /// <returns>The advances.</returns>
    public async Task<IReadOnlyList<RecordedAdvance>> WaitForAdvancesAsync(RunId run, int count, CancellationToken ct)
    {
        while (true)
        {
            var advances = Advances(run);
            if (advances.Count >= count)
            {
                return advances;
            }

            await Task.Delay(5, ct);
        }
    }

    /// <inheritdoc />
    public async ValueTask<StepOutcome> AdvanceAsync(RunCursor cursor, IRunSegment segment, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        ArgumentNullException.ThrowIfNull(segment);
        var list = _advances.GetOrAdd(cursor.Run, _ => []);
        lock (list)
        {
            list.Add(new RecordedAdvance(cursor, [.. segment.Answers], segment.HostInstance, segment.StopRequested));
        }

        var advance = _scripts.TryGetValue(cursor.Run, out var queue) && queue.TryDequeue(out var next) ? next : ScriptedAdvance.Finish();
        await segment.EmitAsync(new StepStartedEvent { Run = cursor.Run, RootRun = cursor.Run, Agent = "scripted", Step = cursor.Step, At = _time.GetUtcNow() }, ct);
        await segment.EmitAsync(new ContentDeltaEvent { Run = cursor.Run, RootRun = cursor.Run, Agent = "scripted", Step = cursor.Step, At = _time.GetUtcNow(), Text = "step " + cursor.Step }, ct);
        switch (advance.Kind)
        {
            case ScriptedAdvanceKind.Throw:
                throw advance.Failure!;
            case ScriptedAdvanceKind.Hold:
                await advance.Release!.Task.WaitAsync(ct);
                break;
        }

        await segment.EmitAsync(new StepCompletedEvent { Run = cursor.Run, RootRun = cursor.Run, Agent = "scripted", Step = cursor.Step, At = _time.GetUtcNow(), Usage = Storage.StepUsage.Unknown }, ct);
        switch (advance.Kind)
        {
            case ScriptedAdvanceKind.Wait:
                return new StepOutcome.Wait(cursor, advance.Pending.Count > 0
                    ? [.. advance.Pending.Select(r => r with { Step = cursor.Step })]
                    : [.. advance.Requests.Select(r => new PendingRequest(r, PendingRequestKind.Approval) { Step = cursor.Step, CallId = r, Tool = "scripted_tool" })]);
            case ScriptedAdvanceKind.Suspend:
                return new StepOutcome.Suspend(cursor, advance.Reason ?? "tenant.suspended");
            case ScriptedAdvanceKind.Finish:
                var completion = new RunCompletion { Status = advance.Status, Reason = advance.EndReason, Output = advance.Status == RunStatus.Completed ? "done" : null };
                await segment.EmitAsync(new RunEndedEvent
                {
                    Run = cursor.Run,
                    RootRun = cursor.Run,
                    Agent = "scripted",
                    At = _time.GetUtcNow(),
                    Status = completion.Status,
                    Reason = completion.Reason,
                    Usage = UsageTotals.None,
                }, ct);
                return new StepOutcome.Finished(completion);
            case ScriptedAdvanceKind.Supersede:
                return new StepOutcome.Superseded(cursor);
            default:
                return new StepOutcome.Continue(cursor.Next());
        }
    }
}

/// <summary>What a scripted advance does.</summary>
public enum ScriptedAdvanceKind
{
    /// <summary>Commits the step: <see cref="StepOutcome.Continue"/>.</summary>
    Continue,

    /// <summary>Waits for requests: <see cref="StepOutcome.Wait"/>.</summary>
    Wait,

    /// <summary>Stops until resumed: <see cref="StepOutcome.Suspend"/>.</summary>
    Suspend,

    /// <summary>Ends the run: <see cref="StepOutcome.Finished"/>.</summary>
    Finish,

    /// <summary>Learns another segment holds the run: <see cref="StepOutcome.Superseded"/>.</summary>
    Supersede,

    /// <summary>Throws, as a failure of the host such as a store that could not be reached.</summary>
    Throw,

    /// <summary>Holds the step until released or cancelled, then commits it.</summary>
    Hold,
}

/// <summary>One advance of a <see cref="ScriptedRunStepper"/>'s script.</summary>
public sealed record ScriptedAdvance
{
    private ScriptedAdvance()
    {
    }

    /// <summary>What the advance does.</summary>
    public ScriptedAdvanceKind Kind { get; private init; }

    /// <summary>The requests of a wait.</summary>
    public IReadOnlyList<string> Requests { get; private init; } = [];

    /// <summary>The requests of a wait, with their terms, where the script gives them whole (<see cref="WaitFor"/>).</summary>
    public IReadOnlyList<PendingRequest> Pending { get; private init; } = [];

    /// <summary>The reason of a suspension.</summary>
    public string? Reason { get; private init; }

    /// <summary>The status a finish ends with.</summary>
    public RunStatus Status { get; private init; } = RunStatus.Completed;

    /// <summary>The end reason a finish ends with.</summary>
    public RunEndReason EndReason { get; private init; } = RunEndReason.Completed;

    /// <summary>What a throw throws.</summary>
    public Exception? Failure { get; private init; }

    /// <summary>What releases a hold.</summary>
    public TaskCompletionSource? Release { get; private init; }

    /// <summary>The step is committed.</summary>
    /// <returns>The advance.</returns>
    public static ScriptedAdvance Continue() => new() { Kind = ScriptedAdvanceKind.Continue };

    /// <summary>The step waits for these requests.</summary>
    /// <param name="requests">The requests' identifiers.</param>
    /// <returns>The advance.</returns>
    public static ScriptedAdvance Wait(params string[] requests) => new() { Kind = ScriptedAdvanceKind.Wait, Requests = requests };

    /// <summary>The step waits for these requests, each with its terms, such as an approval's approver rules (WP-4.7).</summary>
    /// <param name="requests">The requests.</param>
    /// <returns>The advance.</returns>
    public static ScriptedAdvance WaitFor(params PendingRequest[] requests) =>
        new() { Kind = ScriptedAdvanceKind.Wait, Requests = [.. requests.Select(r => r.RequestId)], Pending = requests };

    /// <summary>The run stops until resumed.</summary>
    /// <param name="reason">Why.</param>
    /// <returns>The advance.</returns>
    public static ScriptedAdvance Suspend(string reason = "tenant.suspended") => new() { Kind = ScriptedAdvanceKind.Suspend, Reason = reason };

    /// <summary>The run ends.</summary>
    /// <param name="status">Its terminal status.</param>
    /// <param name="reason">Why.</param>
    /// <returns>The advance.</returns>
    public static ScriptedAdvance Finish(RunStatus status = RunStatus.Completed, RunEndReason reason = RunEndReason.Completed) =>
        new() { Kind = ScriptedAdvanceKind.Finish, Status = status, EndReason = reason };

    /// <summary>Another segment holds the run.</summary>
    /// <returns>The advance.</returns>
    public static ScriptedAdvance Supersede() => new() { Kind = ScriptedAdvanceKind.Supersede };

    /// <summary>The advance throws.</summary>
    /// <param name="failure">What it throws.</param>
    /// <returns>The advance.</returns>
    public static ScriptedAdvance Throw(Exception failure) => new() { Kind = ScriptedAdvanceKind.Throw, Failure = failure ?? throw new ArgumentNullException(nameof(failure)) };

    /// <summary>The step is held until released or cancelled, then committed.</summary>
    /// <param name="release">What releases it.</param>
    /// <returns>The advance.</returns>
    public static ScriptedAdvance Hold(TaskCompletionSource release) => new() { Kind = ScriptedAdvanceKind.Hold, Release = release ?? throw new ArgumentNullException(nameof(release)) };
}

/// <summary>An advance as the scripted stepper received it.</summary>
/// <param name="Cursor">The cursor.</param>
/// <param name="Answers">The answers of the segment.</param>
/// <param name="HostInstance">The segment's process.</param>
/// <param name="StopRequested">Whether the segment asked to stop after the step.</param>
public sealed record RecordedAdvance(RunCursor Cursor, IReadOnlyList<RequestAnswer> Answers, string HostInstance, bool StopRequested);
