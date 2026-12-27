using Prism.Studio.Apps.Domain;
using Prism.Studio.Planes;

namespace Prism.Studio.Apps.Tracing;

/// <summary>Where a deployment's telemetry back end shows one trace (T11.1): an address with <c>{traceId}</c> in it, such as
/// <c>https://traces.example/trace/{traceId}</c>; none when unset.</summary>
public sealed class RunTraceOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Studio:Telemetry";

    /// <summary>The address of a trace, with <c>{traceId}</c>.</summary>
    public string? TraceLink { get; set; }
}

/// <summary>
/// Reads a run's trace from its components through the planes (T11.1; L09, section 3.3): a flow's instance events from the run plane, with the child
/// run of each agent node from the agent plane; an agent's events and journal from the agent plane, with the tree of its child runs; and the run's
/// model calls from the gateway's ledger by the run's tag, through the model plane. Nothing is copied into Studio: the trace is made at each read.
/// </summary>
/// <param name="agents">The agent plane.</param>
/// <param name="runs">The run plane, where the host has Prism AI Workflow.</param>
/// <param name="models">The model plane, for the ledger.</param>
/// <param name="options">Where the telemetry back end shows a trace.</param>
/// <param name="time">The clock.</param>
public sealed class RunTraces(IAgentPlane agents, IRunPlane? runs = null, IModelPlane? models = null, RunTraceOptions? options = null, TimeProvider? time = null)
{
    /// <summary>The most child runs read for one trace.</summary>
    public const int MaximumChildRuns = 100;

    /// <summary>The run's trace, as the caller may read it.</summary>
    /// <param name="by">The principal the run is read as.</param>
    /// <param name="link">The run's link.</param>
    /// <param name="status">The run's status, as the run routes name it.</param>
    /// <param name="content">Whether the caller may read the run's content.</param>
    /// <param name="ct">Cancels the read.</param>
    public async ValueTask<RunTrace> ReadAsync(Principal by, RunLink link, string status, bool content, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(link);
        var budget = new Budget();
        RunTrace trace;
        if (link.Component == RunComponent.Workflow && runs is not null)
        {
            var events = await ReadAllAsync(runs.ReadEventsAsync(by, link.ComponentRef, 0, follow: false, ct), ct);
            var children = new Dictionary<string, AgentRunMaterial>(StringComparer.Ordinal);
            foreach (var child in RunTraceAssembler.ChildRunsOfFlow(events).Take(MaximumChildRuns))
            {
                budget.Runs.Add(child);
                if (await ReadAgentAsync(by, new RunId(child), 1, budget, ct) is { } material)
                {
                    children[child] = material;
                }
            }

            trace = RunTraceAssembler.Flow(status, link.Run.Value, events, children, content);
        }
        else
        {
            var material = await ReadAgentAsync(by, link.Run, 0, budget, ct) ?? new AgentRunMaterial(link.Run, [], null);
            trace = RunTraceAssembler.Agent(status, material, content);
        }

        var calls = await ModelCallsAsync(by, link, [link.Run.Value, .. budget.Runs], ct);
        if (calls is not null)
        {
            trace = trace with
            {
                ModelCalls = calls,
                Usage = calls.Count > 0 ? Total(calls) : trace.Usage,
            };
        }

        if (trace.TraceId is { } id && options?.TraceLink is { Length: > 0 } template)
        {
            trace = trace with { TelemetryLink = template.Replace("{traceId}", Uri.EscapeDataString(id), StringComparison.Ordinal) };
        }

        return trace;
    }

    private sealed class Budget
    {
        public List<string> Runs { get; } = [];
    }

    // An agent's run and its child runs, depth first, within the trace's budget; null when the component does not know the run.
    private async ValueTask<AgentRunMaterial?> ReadAgentAsync(Principal by, RunId run, int depth, Budget budget, CancellationToken ct)
    {
        IReadOnlyList<ComponentEvent> events;
        AgentRunRecord? record;
        try
        {
            record = await agents.GetRunRecordAsync(by, run, ct);
            if (record is null && depth > 0)
            {
                return null;
            }

            events = await ReadAllAsync(agents.ReadEventsAsync(by, run, 0, follow: false, includeTree: false, ct), ct);
        }
        catch (PlaneException) when (depth > 0)
        {
            // A child the component no longer has, or one the caller may not read: the trace shows its delegation without its steps.
            return null;
        }
        catch (PlaneException failure) when (failure.Error.Kind == ErrorKind.NotFound)
        {
            // A run whose component no longer has it: the trace is what the link holds.
            return null;
        }

        var children = new Dictionary<string, AgentRunMaterial>(StringComparer.Ordinal);
        if (depth < RunTraceAssembler.MaximumDepth)
        {
            foreach (var child in RunTraceAssembler.ChildRunsOfAgent(events))
            {
                if (budget.Runs.Count >= MaximumChildRuns)
                {
                    break;
                }

                budget.Runs.Add(child);
                if (await ReadAgentAsync(by, new RunId(child), depth + 1, budget, ct) is { } material)
                {
                    children[child] = material;
                }
            }
        }

        return new AgentRunMaterial(run, events, record) { Children = children };
    }

    // The run's model calls from the gateway's ledger, by the run's tag and its children's: read as the workspace's system, for the run the caller
    // was already allowed to read. Null when the host has no model plane or the ledger cannot be read.
    private async ValueTask<IReadOnlyList<TraceModelCall>?> ModelCallsAsync(Principal by, RunLink link, IReadOnlyList<string> runIds, CancellationToken ct)
    {
        if (models is null)
        {
            return null;
        }

        var reader = new Principal(by.Workspace, "system:run-trace", PrincipalKind.System).WithPermissions(["gateway.usage.read"]);
        var now = (time ?? TimeProvider.System).GetUtcNow();
        var calls = new List<TraceModelCall>();
        try
        {
            foreach (var run in runIds.Distinct(StringComparer.Ordinal))
            {
                string? cursor = null;
                var pages = 0;
                do
                {
                    var page = await models.QueryUsageAsync(reader, new UsageQueryRequest
                    {
                        From = link.StartedAt.AddMinutes(-1),
                        To = now.AddMinutes(1),
                        RunId = run,
                        PageSize = 1000,
                        Cursor = cursor,
                    }, ct);
                    calls.AddRange(page.Records.Select(r => new TraceModelCall(r.Id, r.Model)
                    {
                        Connection = r.Connection,
                        RunId = r.RunId ?? run,
                        Feature = r.Feature,
                        Outcome = r.Outcome,
                        At = r.OccurredAt,
                        DurationMs = (long)r.Duration.TotalMilliseconds,
                        Usage = new TraceUsage
                        {
                            InputTokens = r.InputTokens,
                            OutputTokens = r.OutputTokens,
                            Cost = RunTraceAssembler.Money(r.Cost),
                            Currency = r.Cost is null ? null : r.Currency,
                        },
                    }));
                    cursor = page.NextCursor;
                }
                while (cursor is not null && ++pages < 10);
            }
        }
        catch (PlaneException)
        {
            return null;
        }

        return [.. calls.OrderBy(c => c.At)];
    }

    // The ledger's sum: a cost only where every call had a price, since an unknown part is not zero.
    private static TraceUsage Total(IReadOnlyList<TraceModelCall> calls)
    {
        var complete = calls.All(c => c.Usage.Cost is not null);
        return new TraceUsage
        {
            InputTokens = calls.Sum(c => c.Usage.InputTokens ?? 0),
            OutputTokens = calls.Sum(c => c.Usage.OutputTokens ?? 0),
            Cost = complete ? RunTraceAssembler.Money(calls.Sum(c => decimal.Parse(c.Usage.Cost!, System.Globalization.CultureInfo.InvariantCulture))) : null,
            Currency = complete ? calls.Select(c => c.Usage.Currency).FirstOrDefault(c => c is not null) : null,
        };
    }

    private static async ValueTask<IReadOnlyList<ComponentEvent>> ReadAllAsync(IAsyncEnumerable<ComponentEvent> source, CancellationToken ct)
    {
        var list = new List<ComponentEvent>();
        await foreach (var item in source.WithCancellation(ct))
        {
            if (item.Sequence is not null)
            {
                list.Add(item);
            }
        }

        return list;
    }
}
