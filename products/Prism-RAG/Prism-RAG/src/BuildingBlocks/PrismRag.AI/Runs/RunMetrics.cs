using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Agents.AI.Workflows;

namespace PrismRag.AI.Runs;

/// <summary>
/// The metrics of workflow runs (meter <c>PrismRag.Runs</c>, WP-9.8): how long each node took, by its type, which for an
/// ingestion pipeline is the duration of each stage; and the runs that came to rest and how long they took, by kind and
/// status.
/// </summary>
public static class RunMetrics
{
    /// <summary>The meter's name, and the activity source's.</summary>
    public const string MeterName = "Prism.Rag.Runs";

    /// <summary>The source of the spans of run segments, each continuing the trace of what started the run.</summary>
    public static readonly ActivitySource Source = new(MeterName);

    private static readonly Meter _meter = new(MeterName);
    private static readonly Histogram<double> _node = _meter.CreateHistogram<double>("prism.rag.runs.node.duration", "s", "How long a node of a run took, by its type and outcome.");
    private static readonly Counter<long> _ended = _meter.CreateCounter<long>("prism.rag.runs.ended", "{run}", "Runs that came to rest, by kind and status.");
    private static readonly Histogram<double> _duration = _meter.CreateHistogram<double>("prism.rag.runs.duration", "s", "How long a run took from its start to its rest, by kind and status.");

    /// <summary>
    /// Turns on the Agent Framework's tracing of a workflow under <see cref="Source"/>: a span for the session, each run of
    /// it and each node it executes (the framework records no payloads). Without it the framework runs the nodes outside any span, and the
    /// model calls of an ingestion run would start traces of their own (NFR-OBS-002).
    /// </summary>
    public static WorkflowBuilder Instrument(WorkflowBuilder builder) =>
        builder.WithOpenTelemetry(
            options =>
            {
                options.DisableWorkflowBuild = true;
                options.DisableEdgeGroupProcess = true;
                options.DisableMessageSend = true;
            },
            Source);

    /// <summary>The type of a node from its executor's id, <c>&lt;type&gt;:&lt;nodeId&gt;</c>.</summary>
    public static string NodeTypeOf(string executorId)
    {
        ArgumentNullException.ThrowIfNull(executorId);
        var separator = executorId.IndexOf(':', StringComparison.Ordinal);
        return separator > 0 ? executorId[..separator] : executorId;
    }

    /// <summary>Records a node that completed (<c>completed</c>) or failed (<c>failed</c>).</summary>
    public static void NodeEnded(string nodeType, string outcome, TimeSpan duration) =>
        _node.Record(duration.TotalSeconds, new TagList { { "node_type", nodeType }, { "outcome", outcome } });

    /// <summary>Records a run that came to rest with a status, and how long it took when that is known.</summary>
    public static void RunEnded(string kind, string status, TimeSpan? duration)
    {
        var tags = new TagList { { "kind", kind }, { "status", status } };
        _ended.Add(1, tags);
        if (duration is { } took && took >= TimeSpan.Zero)
        {
            _duration.Record(took.TotalSeconds, tags);
        }
    }
}
