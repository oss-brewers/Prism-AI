using System.Diagnostics.Metrics;

namespace Prism.Agents.Sandbox.Executor;

/// <summary>The executor's metrics (design 10, section 9; design 11, section 3), on the meter <c>Prism.Agents.Sandbox.Executor</c>: the
/// sandboxes in use, the time a request waited for one, and the executions by outcome.</summary>
internal sealed class ExecutorMetrics
{
    /// <summary>The meter's name.</summary>
    public const string MeterName = "Prism.Agents.Sandbox.Executor";

    private readonly UpDownCounter<int> _inUse;
    private readonly Histogram<double> _queueTime;
    private readonly Counter<long> _executions;

    public ExecutorMetrics(IMeterFactory meters)
    {
        ArgumentNullException.ThrowIfNull(meters);
        Meter = meters.Create(MeterName);
        _inUse = Meter.CreateUpDownCounter<int>("prism.agents.sandbox.executor.in_use", "{sandbox}", "Sandboxes in use.");
        _queueTime = Meter.CreateHistogram<double>("prism.agents.sandbox.executor.queue_time", "s", "How long a request waited for a sandbox.");
        _executions = Meter.CreateCounter<long>("prism.agents.sandbox.executor.executions", "{execution}", "Executions, by outcome.");
    }

    /// <summary>The meter, for a test's listener.</summary>
    public Meter Meter { get; }

    public void Acquired() => _inUse.Add(1);

    public void Released() => _inUse.Add(-1);

    public void Waited(TimeSpan time) => _queueTime.Record(time.TotalSeconds);

    /// <summary>Counts an execution: <c>succeeded</c>, <c>failed</c> (a program that exited with another code), <c>timed_out</c>,
    /// <c>refused</c>, <c>busy</c> or <c>error</c>.</summary>
    public void Executed(string outcome) => _executions.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
}
