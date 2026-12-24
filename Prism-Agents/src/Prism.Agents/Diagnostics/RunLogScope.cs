using System.Collections;
using System.Globalization;
using Prism.Agents.Storage;
using static Prism.Agents.Diagnostics.PrismAgentsTelemetryNames;

namespace Prism.Agents.Diagnostics;

/// <summary>The logging scope of a run's work (design 11, section 4; OBS-3, TEN-10): the three suite attributes, the agent and the step, as
/// structured values that a provider with scopes attaches to every record written beneath it. .NET adds the trace and the span of the current
/// activity. It carries identifiers only, never content.</summary>
internal sealed class RunLogScope : IReadOnlyList<KeyValuePair<string, object?>>
{
    private readonly KeyValuePair<string, object?>[] _values;

    private RunLogScope(KeyValuePair<string, object?>[] values) => _values = values;

    /// <summary>The scope of a run, at a step where there is one.</summary>
    public static RunLogScope Of(RunRecord run, int? step)
    {
        ArgumentNullException.ThrowIfNull(run);
        List<KeyValuePair<string, object?>> values =
        [
            new(Attributes.TenantId, run.Tenant.Value),
            new(Attributes.RunId, run.Id.Value),
            new(Attributes.SessionId, run.Session.Value),
            new(Attributes.AgentName, run.ActiveAgent ?? run.AgentName),
        ];
        if (step is { } index)
        {
            values.Add(new(Attributes.Step, index));
        }

        return new RunLogScope([.. values]);
    }

    public int Count => _values.Length;

    public KeyValuePair<string, object?> this[int index] => _values[index];

    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => ((IEnumerable<KeyValuePair<string, object?>>)_values).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public override string ToString() => string.Join(' ', _values.Select(v => string.Create(CultureInfo.InvariantCulture, $"{v.Key}={v.Value}")));
}
