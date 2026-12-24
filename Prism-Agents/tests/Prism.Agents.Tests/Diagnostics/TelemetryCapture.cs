using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents.Diagnostics;
using Prism.Agents.Testing;

namespace Prism.Agents.Tests.Diagnostics;

/// <summary>What the telemetry tests of WP-8.1 share: the spans of Prism-Agents' and Prism Gateway's sources, kept per trace so that tests running
/// side by side never see each other's; the measurements of one host's meter, filtered by the meter's instance; and the log records of one host,
/// with their scopes. No process-wide count is read.</summary>
internal sealed class SpanCapture : IDisposable
{
    private readonly ConcurrentQueue<Activity> _stopped = new();
    private readonly ActivityListener _listener;

    public SpanCapture()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name is PrismAgentsTelemetry.Name or "Prism.Gateway",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _stopped.Enqueue,
        };
        ActivitySource.AddActivityListener(_listener);
    }

    /// <summary>Every span of the traces that a span of the run belongs to.</summary>
    public IReadOnlyList<Activity> OfRun(RunId run)
    {
        var traces = _stopped.Where(a => Equals(a.GetTagItem(PrismAgentsTelemetryNames.Attributes.RunId), run.Value)).Select(a => a.TraceId).ToHashSet();
        return [.. _stopped.Where(a => traces.Contains(a.TraceId))];
    }

    /// <summary>Every span of a trace.</summary>
    public IReadOnlyList<Activity> OfTrace(ActivityTraceId trace) => [.. _stopped.Where(a => a.TraceId == trace)];

    /// <summary>The tree of spans, one per line, indented by depth, children by start time; the variable part of a name (an agent's, a tool's,
    /// a model's) is kept, ids are not.</summary>
    public static string Tree(IReadOnlyList<Activity> spans)
    {
        var ids = spans.Select(s => s.SpanId).ToHashSet();
        var children = spans.ToLookup(s => ids.Contains(s.ParentSpanId) ? s.ParentSpanId : default);
        var text = new StringBuilder();
        void Walk(ActivitySpanId parent, int depth)
        {
            foreach (var span in children[parent].OrderBy(s => s.StartTimeUtc).ThenBy(s => s.OperationName, StringComparer.Ordinal))
            {
                // The framework's agent span names the agent's random id in parentheses; the tree keeps the name.
                var name = span.DisplayName.IndexOf('(', StringComparison.Ordinal) is > 0 and var cut ? span.DisplayName[..cut] : span.DisplayName;
                text.Append(' ', depth * 2).Append(name).Append('\n');
                Walk(span.SpanId, depth + 1);
            }
        }

        Walk(default, 0);
        return text.ToString();
    }

    public void Dispose() => _listener.Dispose();
}

/// <summary>The measurements of one host's meter.</summary>
internal sealed class MetricCapture : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly ConcurrentQueue<(Instrument Instrument, double Value, KeyValuePair<string, object?>[] Tags)> _measurements = new();

    public MetricCapture(Meter meter)
    {
        Meter = meter;
        _listener.InstrumentPublished = (instrument, l) =>
        {
            if (ReferenceEquals(instrument.Meter, meter))
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((i, v, t, _) => _measurements.Enqueue((i, v, t.ToArray())));
        _listener.SetMeasurementEventCallback<double>((i, v, t, _) => _measurements.Enqueue((i, v, t.ToArray())));
        _listener.Start();
    }

    public Meter Meter { get; }

    public static MetricCapture Of(AgentTestHost host) => new(AgentMetrics.Of(host.Services).Meter);

    public IReadOnlyList<(Instrument Instrument, double Value, KeyValuePair<string, object?>[] Tags)> Measurements => [.. _measurements];

    public IReadOnlyList<(double Value, KeyValuePair<string, object?>[] Tags)> Of(string instrument) =>
        [.. _measurements.Where(m => m.Instrument.Name == instrument).Select(m => (m.Value, m.Tags))];

    public double Sum(string instrument) => Of(instrument).Sum(m => m.Value);

    public void Dispose() => _listener.Dispose();
}

/// <summary>The log records of one host, each with the values of the scopes it was written under.</summary>
internal sealed class LogCapture : ILoggerProvider, ISupportExternalScope
{
    private readonly ConcurrentQueue<Record> _records = new();
    private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

    public IReadOnlyList<Record> Records => [.. _records];

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

    public void Dispose()
    {
    }

    /// <summary>Adds the capture to a host's services, at the level of debug.</summary>
    public static Action<IServiceCollection> Into(LogCapture capture) =>
        s => s.AddLogging(b => b.AddProvider(capture).SetMinimumLevel(LogLevel.Debug));

    internal sealed record Record(string Category, LogLevel Level, EventId EventId, string Message, IReadOnlyDictionary<string, object?> Scope, Exception? Exception);

    private sealed class Logger(LogCapture owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => owner._scopes.Push(state);

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Debug;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var scope = new Dictionary<string, object?>(StringComparer.Ordinal);
            owner._scopes.ForEachScope((value, s) =>
            {
                if (value is IEnumerable<KeyValuePair<string, object?>> pairs)
                {
                    foreach (var (key, item) in pairs)
                    {
                        s[key] = item;
                    }
                }
            }, scope);
            var text = formatter(state, exception);
            if (state is IEnumerable<KeyValuePair<string, object?>> values)
            {
                text += " " + string.Join(" ", values.Select(v => $"{v.Key}={v.Value}"));
            }

            owner._records.Enqueue(new Record(category, logLevel, eventId, text, scope, exception));
        }
    }
}
