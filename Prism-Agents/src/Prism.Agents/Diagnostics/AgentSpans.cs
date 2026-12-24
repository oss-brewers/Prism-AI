using System.Diagnostics;
using Prism.Agents.Storage;
using static Prism.Agents.Diagnostics.PrismAgentsTelemetryNames;

namespace Prism.Agents.Diagnostics;

/// <summary>The spans of design 11, section 2 that Prism-Agents emits itself, on <see cref="PrismAgentsTelemetry.ActivitySource"/>, each with the
/// three suite attributes (SUITE-OBS-2) and, on failure, <c>prism.error.code</c>. Nothing here creates a span when nobody listens.</summary>
internal static class AgentSpans
{
    /// <summary>The source of every span.</summary>
    public static ActivitySource Source => PrismAgentsTelemetry.ActivitySource;

    /// <summary>The trace context of the current activity in the W3C form, which a new run keeps (<c>runs.trace_parent</c>), so that every
    /// segment of the run joins the caller's trace (SUITE-OBS-1); null when there is none.</summary>
    public static string? CurrentTraceParent() =>
        Activity.Current is { IdFormat: ActivityIdFormat.W3C, Id: { } id } current && current.TraceId != default ? id : null;

    /// <summary>The stored trace context of a run, or default when it has none or it cannot be read.</summary>
    public static ActivityContext StoredContext(RunRecord run) =>
        run.TraceParent is { } parent && ActivityContext.TryParse(parent, null, isRemote: true, out var context) ? context : default;

    /// <summary>The three suite attributes and the agent, on a span of a run.</summary>
    public static void TagRun(Activity activity, RunRecord run)
    {
        activity.SetTag(Attributes.TenantId, run.Tenant.Value);
        activity.SetTag(Attributes.RunId, run.Id.Value);
        activity.SetTag(Attributes.SessionId, run.Session.Value);
        activity.SetTag(Attributes.AgentName, run.ActiveAgent ?? run.AgentName);
    }

    /// <summary>Marks a span failed with the stable code of the error.</summary>
    public static void Fail(Activity? activity, string? code, string? description = null)
    {
        if (activity is null)
        {
            return;
        }

        if (code is not null)
        {
            activity.SetTag(Attributes.ErrorCode, code);
        }

        // The description is a code or a fixed text, never an exception's message, which may carry content.
        activity.SetStatus(ActivityStatusCode.Error, description ?? code);
    }

    /// <summary>The function-invoking client's span of the tool call in flight, where the current activity is one.</summary>
    public static Activity? CurrentToolSpan() =>
        Activity.Current is { } current && current.Source.Name == PrismAgentsTelemetry.Name && current.OperationName.StartsWith(Spans.ExecuteTool, StringComparison.Ordinal)
            ? current
            : null;

    /// <summary>Puts the suite attributes on the framework's span of the inner agent, where it is the current activity, so that every span of
    /// the source names its tenant and run (SUITE-OBS-2).</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="session">The run's session.</param>
    /// <param name="step">The step.</param>
    public static void TagAgentSpan(Tenancy.TenantId tenant, RunId run, SessionId session, int step)
    {
        // The framework renames a chat span of its own to invoke_agent, so the span is known by its display name or its operation tag.
        if (Activity.Current is { } current && current.Source.Name == PrismAgentsTelemetry.Name && current.GetTagItem(Attributes.TenantId) is null
            && (current.DisplayName.StartsWith(Spans.InvokeAgent, StringComparison.Ordinal) || Equals(current.GetTagItem("gen_ai.operation.name"), Spans.InvokeAgent)))
        {
            current.SetTag(Attributes.TenantId, tenant.Value);
            current.SetTag(Attributes.RunId, run.Value);
            current.SetTag(Attributes.SessionId, session.Value);
            current.SetTag(Attributes.Step, step);
        }
    }

    /// <summary>Starts a span of a run beneath the current activity, such as a context provider's call or the step commit.</summary>
    /// <param name="name">The span's name.</param>
    /// <param name="run">The run, for the suite attributes; none when unknown.</param>
    /// <param name="step">The step, where there is one.</param>
    /// <returns>The span, or null when nobody listens.</returns>
    public static Activity? StartChild(string name, RunRecord? run, int? step)
    {
        var activity = Source.StartActivity(name, ActivityKind.Internal);
        if (activity is null)
        {
            return null;
        }

        if (run is not null)
        {
            TagRun(activity, run);
        }

        if (step is { } index)
        {
            activity.SetTag(Attributes.Step, index);
        }

        return activity;
    }
}
