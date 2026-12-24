using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using static Prism.Agents.Diagnostics.PrismAgentsTelemetryNames;

namespace Prism.Agents.Diagnostics;

/// <summary>The telemetry of one advance of a run by the stepper (design 11, sections 2 to 4; OBS-1 to OBS-4, TEN-10): the span of the run's
/// segment, from a claim to a rest, which every step of the segment shares and the first step opens; the span of the step beneath it, which is
/// the current activity while the step runs, so that the framework's agent span, the gateway's model spans and the tool spans are its
/// descendants; the logging scope of the step; and the step's metrics. A segment that resumes a run, after a park or in another process, starts
/// its span as a child of the trace context the run was started in, with a link to it, or as a new trace with the link alone, as
/// <c>Prism:Agents:Telemetry:ResumeMode</c> says. A replayed step has a step span marked as replayed. Nothing here holds content but the spans'
/// content attributes, which <see cref="ContentCapture"/> governs.</summary>
internal sealed class StepTelemetry
{
    private static readonly ConditionalWeakTable<IRunSegment, SegmentSpans> Segments = [];
    private static readonly AsyncLocal<StepTelemetry?> CurrentStep = new();

    private readonly IServiceProvider _services;
    private readonly IRunSegment _segment;
    private readonly RunCursor _cursor;
    private readonly TimeProvider _time;
    private readonly long _started;
    private readonly Lock _gate = new();
    private SegmentState? _state;
    private Activity? _step;
    private IDisposable? _scope;
    private ILogger _logger = NullLogger.Instance;
    private RunRecord? _run;
    private TimeSpan _toolTime;
    private TimeSpan _modelTime;
    private bool _committed;

    /// <summary>Starts the telemetry of an advance.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="segment">The segment the host lends the stepper.</param>
    /// <param name="cursor">The step advanced.</param>
    /// <param name="time">The host's clock.</param>
    public StepTelemetry(IServiceProvider services, IRunSegment segment, RunCursor cursor, TimeProvider time)
    {
        _services = services;
        _segment = segment;
        _cursor = cursor;
        _time = time;
        _started = time.GetTimestamp();
        Metrics = AgentMetrics.Of(services);
    }

    /// <summary>The telemetry of the step in flight in this flow of execution, for the parts beneath the stepper: the tool pipeline, the context
    /// journal and the commit.</summary>
    public static StepTelemetry? Current => CurrentStep.Value;

    /// <summary>The metrics of the host.</summary>
    public AgentMetrics Metrics { get; }

    /// <summary>Whether, and how, content reaches the step's spans.</summary>
    public ContentCapture Capture { get; private set; } = ContentCapture.Off;

    /// <summary>The step's span; null when nobody listens.</summary>
    public Activity? Span => _step;

    /// <summary>The run, once the step has begun.</summary>
    public RunRecord? Run => _run;

    /// <summary>The step's logger, under the step's scope.</summary>
    public ILogger Logger => _logger;

    /// <summary>Begins the step, once the run's record is read: opens the segment's span where the segment has none, starts the step's span
    /// beneath it as the current activity, and opens the logging scope. It is synchronous, so that the current activity, the step and the scope
    /// it sets flow on to the rest of the step.</summary>
    /// <param name="run">The run's record.</param>
    /// <param name="resumed">Whether the run had rested before this step: a step after the first, or one entered again.</param>
    /// <param name="replayed">Whether the step's response is already recorded, so that no model is called.</param>
    public void Begin(RunRecord run, bool resumed, bool replayed)
    {
        _run = run;
        var options = _services.GetService<IOptions<PrismAgentsOptions>>()?.Value.Telemetry;
        _state = Segments.GetValue(_segment, _ => new SegmentSpans()).Enter(run, () => OpenSegment(run, resumed, options?.ResumeMode ?? TelemetryResumeMode.Continue));
        var parent = _state.Span?.Context ?? default;
        _step = parent == default
            ? StartRooted(Spans.Step, default, null)
            : AgentSpans.Source.StartActivity(Spans.Step, ActivityKind.Internal, parent);
        if (_step is not null)
        {
            AgentSpans.TagRun(_step, run);
            _step.SetTag(Attributes.Step, _cursor.Step);
            _step.SetTag(Attributes.Replayed, replayed);
        }

        CurrentStep.Value = this;
        _logger = _services.GetService<ILoggerFactory>()?.CreateLogger(AgentLog.Category) ?? NullLogger.Instance;
        _scope = _logger.BeginScope(RunLogScope.Of(run, _cursor.Step));
        AgentLog.StepStarted(_logger, _cursor.Step, replayed);
    }

    /// <summary>Reads the policy on content for the run's spans (<see cref="Capture"/>).</summary>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>A task that completes when the policy is read.</returns>
    public async ValueTask ReadCaptureAsync(CancellationToken ct)
    {
        if (_run is not null)
        {
            Capture = await ContentCapture.ForAsync(_services, _run, ct);
        }
    }

    /// <summary>Counts time the step spent in a tool, which the step's overhead leaves out.</summary>
    public void AddToolTime(TimeSpan duration)
    {
        lock (_gate)
        {
            _toolTime += duration;
        }
    }

    /// <summary>Counts the time of the step's model call, which the step's overhead leaves out.</summary>
    public void AddModelTime(TimeSpan duration) => _modelTime += duration;

    /// <summary>The step's commit, with its time, by the journal's kind.</summary>
    public void Committed(TimeSpan duration)
    {
        _committed = true;
        if (_run is not null)
        {
            Metrics.StepCommitted(_run.Tenant, StoreKind, duration);
            AgentLog.StepCommitted(_logger, _cursor.Step, duration.TotalMilliseconds);
        }
    }

    /// <summary>The kind of the host's journal.</summary>
    public string StoreKind => _services.GetService<IStepJournal>()?.Descriptor.Id ?? "unknown";

    /// <summary>Ends the step with its outcome; a rest ends the segment's span.</summary>
    /// <param name="outcome">The outcome.</param>
    public void Complete(StepOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        var rest = outcome switch
        {
            StepOutcome.Continue => null,
            StepOutcome.Wait => "wait",
            StepOutcome.Suspend => "suspend",
            StepOutcome.Finished => "end",
            _ => "superseded",
        };

        if (outcome is StepOutcome.Finished { Completion: { Status: Runs.RunStatus.Failed, Error: { } error } })
        {
            AgentSpans.Fail(_step, error.Code);
        }

        if (_run is not null && _committed)
        {
            var duration = _time.GetElapsedTime(_started);
            Metrics.StepCompleted(_run.Tenant, _run.ActiveAgent ?? _run.AgentName, StoreKind, duration, duration - _modelTime - _toolTime);
        }

        End(rest, outcome);
    }

    /// <summary>Ends the step that threw: a failure of the host, which may advance it again, or a cancellation.</summary>
    /// <param name="exception">What was thrown.</param>
    public void Fail(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var cancelled = exception is OperationCanceledException;
        if (!cancelled)
        {
            AgentSpans.Fail(_step, (exception as AgentException)?.Error.Code ?? AgentErrorCodes.Unexpected, exception.GetType().Name);
            using (Scope())
            {
                AgentLog.StepFailed(_logger, _cursor.Step, exception.GetType().Name);
            }
        }

        End(cancelled ? "cancelled" : "failed", null);
    }

    /// <summary>Ends the span of a segment that a run's end closes outside the stepper, such as a cancellation by the host.</summary>
    /// <param name="segment">The segment.</param>
    /// <param name="run">The run.</param>
    /// <param name="completion">How it ended.</param>
    public static void EndSegment(IRunSegment? segment, RunRecord run, RunCompletion completion)
    {
        if (segment is not null && Segments.TryGetValue(segment, out var spans))
        {
            spans.Rest(run.Id, "end", completion, AgentMetrics.Shared);
        }
    }

    private void End(string? rest, StepOutcome? outcome)
    {
        var saved = Activity.Current;
        StopSafely(_step);
        if (rest is not null && _run is not null && _state is not null)
        {
            if (outcome is StepOutcome.Wait wait && _state.Span is { } span)
            {
                foreach (var request in wait.Requests)
                {
                    span.AddEvent(new ActivityEvent(PrismAgentsTelemetryNames.Events.ApprovalRequested, tags: new ActivityTagsCollection
                    {
                        [Attributes.ApprovalRequest] = request.RequestId,
                        [Attributes.ToolName] = request.Tool,
                        [Attributes.Step] = request.Step,
                    }));
                }
            }

            using (Scope())
            {
                AgentLog.SegmentRested(_logger, _cursor.Step, rest);
            }

            Segments.GetValue(_segment, _ => new SegmentSpans()).Rest(_run.Id, rest, (outcome as StepOutcome.Finished)?.Completion, Metrics);
        }

        _scope?.Dispose();
        if (CurrentStep.Value == this)
        {
            CurrentStep.Value = null;
        }

        Activity.Current = saved;
    }

    // The step's scope again, for a record written after the step's own flow has returned to the stepper's caller.
    private IDisposable? Scope() => _run is null ? null : _logger.BeginScope(RunLogScope.Of(_run, _cursor.Step));

    private SegmentState OpenSegment(RunRecord run, bool resumed, TelemetryResumeMode mode)
    {
        var stored = AgentSpans.StoredContext(run);
        ActivityLink[]? links = resumed && stored != default ? [new ActivityLink(stored)] : null;
        var parent = stored != default && (!resumed || mode == TelemetryResumeMode.Continue) ? stored : default;
        var span = StartRooted(Spans.Run, parent, links);
        if (span is not null)
        {
            AgentSpans.TagRun(span, run);
            span.SetTag(Attributes.AgentVersion, run.AgentVersion);
            span.SetTag(Attributes.RootRunId, run.RootRun.Value);
            span.SetTag(Attributes.HostInstance, _segment.HostInstance);
            span.SetTag(Attributes.Resumed, resumed);
        }

        var agent = run.ActiveAgent ?? run.AgentName;
        Metrics.SegmentStarted(run.Tenant, agent);
        return new SegmentState(span, run.Tenant, agent, Metrics);
    }

    // Ends a span of the stepper. A listener is called synchronously as a span ends, and one that throws must not fail the step or the run: the
    // end of a span is telemetry, never the run's outcome (NFR-REL-2; the finding of WP-4.13). OpenTelemetry's SDK catches its exporters' failures
    // itself; a raw listener's are dropped here.
    private static void StopSafely(Activity? span)
    {
        if (span is null)
        {
            return;
        }

        try
        {
            span.Stop();
        }
        catch (Exception)
        {
            // Dropped: a listener's failure, whatever it is, is not the run's.
        }
    }

    // A span with the parent given, or a root when none is given: never a child of whatever activity happens to be current, so that two runs, of
    // two tenants or not, never share a trace by accident.
    private static Activity? StartRooted(string name, ActivityContext parent, IEnumerable<ActivityLink>? links)
    {
        if (parent != default)
        {
            return AgentSpans.Source.StartActivity(name, ActivityKind.Internal, parent, links: links);
        }

        var previous = Activity.Current;
        Activity.Current = null;
        var activity = AgentSpans.Source.StartActivity(name, ActivityKind.Internal, default(ActivityContext), links: links);
        if (activity is null)
        {
            Activity.Current = previous;
        }

        return activity;
    }

    /// <summary>The open segment of a run on a segment of a host.</summary>
    private sealed record SegmentState(Activity? Span, Tenancy.TenantId Tenant, string Agent, AgentMetrics Metrics);

    /// <summary>The open segments of the runs a host's segment carries; one in practice.</summary>
    private sealed class SegmentSpans
    {
        private readonly Dictionary<RunId, SegmentState> _open = [];

        public SegmentState Enter(RunRecord run, Func<SegmentState> open)
        {
            lock (_open)
            {
                if (!_open.TryGetValue(run.Id, out var state))
                {
                    state = open();
                    _open[run.Id] = state;
                }

                return state;
            }
        }

        public void Rest(RunId run, string rest, RunCompletion? completion, AgentMetrics fallback)
        {
            SegmentState? state;
            lock (_open)
            {
                if (!_open.Remove(run, out state))
                {
                    return;
                }
            }

            if (state.Span is { } span)
            {
                span.SetTag(Attributes.Rest, rest);
                if (completion is not null)
                {
                    span.SetTag(Attributes.Status, AgentMetrics.Wire(completion.Status));
                    span.SetTag(Attributes.EndReason, AgentMetrics.Wire(completion.Reason));
                    if (completion.Status == Runs.RunStatus.Failed)
                    {
                        AgentSpans.Fail(span, completion.Error?.Code);
                    }
                }
                else if (rest == "failed")
                {
                    AgentSpans.Fail(span, AgentErrorCodes.Unexpected, "failed");
                }

                var saved = Activity.Current;
                StopSafely(span);
                Activity.Current = saved;
            }

            (state.Metrics ?? fallback).SegmentRested(state.Tenant, state.Agent);
        }
    }
}
