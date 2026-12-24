using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Runs;
using Prism.Agents.Tenancy;
using static Prism.Agents.Diagnostics.PrismAgentsTelemetryNames;

namespace Prism.Agents.Diagnostics;

/// <summary>The instruments of design 11, section 3, on the meter <see cref="PrismAgentsTelemetry.Name"/> (OBS-2, TEN-10, PLT-10). One set per
/// container, found by <see cref="Of"/> and not registered (it is no extension point): the meter comes from the host's <see cref="IMeterFactory"/>
/// where it has one, and is otherwise the set's own, scoped to it, so that two hosts in one process never add to each other's instruments and a
/// test can listen to its host's alone. The tenant is a dimension only when
/// <c>Prism:Agents:Telemetry:MetricsByTenant</c> is set. No dimension carries content: names of agents, tools, providers and codes only. Token
/// and cost metrics are Prism Gateway's (<c>prism.gateway.model.tokens</c>, <c>prism.gateway.model.cost</c>) and are not duplicated.</summary>
internal sealed class AgentMetrics : IDisposable
{
    private static readonly ConditionalWeakTable<object, AgentMetrics> Sets = [];
    private readonly Meter _meter;
    private readonly bool _ownsMeter;
    private readonly IOptions<PrismAgentsOptions>? _options;
    private readonly Counter<long> _runStarted;
    private readonly Counter<long> _runEnded;
    private readonly Histogram<double> _runActiveTime;
    private readonly UpDownCounter<long> _runActive;
    private readonly Histogram<double> _stepDuration;
    private readonly Histogram<double> _stepOverhead;
    private readonly Histogram<double> _stepCommit;
    private readonly Counter<long> _toolCalls;
    private readonly Histogram<double> _toolDuration;
    private readonly Counter<long> _approvalRequests;
    private readonly Histogram<double> _approvalWait;
    private readonly Counter<long> _quotaRefusals;
    private readonly Counter<long> _budgetStops;
    private readonly Counter<long> _sandboxExecutions;
    private readonly Histogram<double> _sandboxDuration;
    private readonly Histogram<double> _contextDuration;
    private readonly Counter<long> _guardrailVerdicts;

    /// <summary>Creates the instruments.</summary>
    /// <param name="factory">The host's meter factory; the set's own meter when null.</param>
    /// <param name="options">The settings, for <c>MetricsByTenant</c>; off when null.</param>
    public AgentMetrics(IMeterFactory? factory, IOptions<PrismAgentsOptions>? options)
    {
        _options = options;
        if (factory is not null)
        {
            _meter = factory.Create(new MeterOptions(PrismAgentsTelemetry.Name) { Version = PrismAgentsTelemetry.Version });
        }
        else
        {
            _meter = new Meter(new MeterOptions(PrismAgentsTelemetry.Name) { Version = PrismAgentsTelemetry.Version, Scope = this });
            _ownsMeter = true;
        }

        _runStarted = _meter.CreateCounter<long>(Metrics.RunStarted, "{run}", "Runs started.");
        _runEnded = _meter.CreateCounter<long>(Metrics.RunEnded, "{run}", "Runs ended, by status and end reason.");
        _runActiveTime = _meter.CreateHistogram<double>(Metrics.RunActiveTime, "s", "The active time of runs that ended.");
        _runActive = _meter.CreateUpDownCounter<long>(Metrics.RunActive, "{segment}", "Segments of runs in flight in this process.");
        _stepDuration = _meter.CreateHistogram<double>(Metrics.StepDuration, "s", "The duration of a step.");
        _stepOverhead = _meter.CreateHistogram<double>(Metrics.StepOverhead, "ms", "A step's duration less its time in the model and in tools.");
        _stepCommit = _meter.CreateHistogram<double>(Metrics.StepCommitDuration, "ms", "The time of the journal's step commit.");
        _toolCalls = _meter.CreateCounter<long>(Metrics.ToolCalls, "{call}", "Tool calls, by outcome.");
        _toolDuration = _meter.CreateHistogram<double>(Metrics.ToolDuration, "s", "The duration of a tool call that ran.");
        _approvalRequests = _meter.CreateCounter<long>(Metrics.ApprovalRequests, "{request}", "Approvals requested.");
        _approvalWait = _meter.CreateHistogram<double>(Metrics.ApprovalWait, "s", "The time from an approval's request to its decision.");
        _quotaRefusals = _meter.CreateCounter<long>(Metrics.QuotaRefusals, "{run}", "Starts refused by a quota.");
        _budgetStops = _meter.CreateCounter<long>(Metrics.BudgetStops, "{run}", "Runs stopped by a limit of their budget.");
        _sandboxExecutions = _meter.CreateCounter<long>(Metrics.SandboxExecutions, "{execution}", "Sandbox executions, by outcome.");
        _sandboxDuration = _meter.CreateHistogram<double>(Metrics.SandboxDuration, "s", "The duration of a sandbox execution.");
        _contextDuration = _meter.CreateHistogram<double>(Metrics.ContextDuration, "s", "The duration of a context provider's call.");
        _guardrailVerdicts = _meter.CreateCounter<long>(Metrics.GuardrailVerdicts, "{verdict}", "Guardrail verdicts other than an allow.");
    }

    /// <summary>The set of a process with no container, such as a part built by hand in a test: its own meter, which nobody shares.</summary>
    public static AgentMetrics Shared { get; } = new(null, null);

    /// <summary>The meter of the set.</summary>
    public Meter Meter => _meter;

    /// <summary>Whether the tenant is a dimension.</summary>
    public bool ByTenant => _options?.Value.Telemetry?.MetricsByTenant == true;

    /// <summary>The set of a container, made at its first use; <see cref="Shared"/> without a container. Every provider of one container, its
    /// root and its scopes, has one scope factory, which keys the set.</summary>
    /// <param name="services">The container's services.</param>
    /// <returns>The set.</returns>
    public static AgentMetrics Of(IServiceProvider? services)
    {
        if (services is null)
        {
            return Shared;
        }

        var key = (object?)services.GetService<IServiceScopeFactory>() ?? services;
        return Sets.GetValue(key, _ => new AgentMetrics(services.GetService<IMeterFactory>(), services.GetService<IOptions<PrismAgentsOptions>>()));
    }

    public void RunStarted(TenantId tenant, string agent) => _runStarted.Add(1, Tags(tenant, (Attributes.AgentName, agent)));

    public void RunEnded(TenantId tenant, string agent, RunStatus status, RunEndReason reason, TimeSpan? activeTime)
    {
        _runEnded.Add(1, Tags(tenant, (Attributes.AgentName, agent), (Attributes.Status, Wire(status)), (Attributes.EndReason, Wire(reason))));
        if (activeTime is { } active)
        {
            _runActiveTime.Record(active.TotalSeconds, Tags(tenant, (Attributes.AgentName, agent), (Attributes.Status, Wire(status))));
        }

        if (IsBudgetStop(reason))
        {
            _budgetStops.Add(1, Tags(tenant, (Attributes.AgentName, agent), (Attributes.EndReason, Wire(reason))));
        }
    }

    public void SegmentStarted(TenantId tenant, string agent) => _runActive.Add(1, Tags(tenant, (Attributes.AgentName, agent)));

    public void SegmentRested(TenantId tenant, string agent) => _runActive.Add(-1, Tags(tenant, (Attributes.AgentName, agent)));

    public void StepCompleted(TenantId tenant, string agent, string storeKind, TimeSpan duration, TimeSpan overhead)
    {
        _stepDuration.Record(duration.TotalSeconds, Tags(tenant, (Attributes.AgentName, agent)));
        _stepOverhead.Record(Math.Max(0, overhead.TotalMilliseconds), Tags(tenant, (Attributes.StoreKind, storeKind)));
    }

    public void StepCommitted(TenantId tenant, string storeKind, TimeSpan duration) =>
        _stepCommit.Record(duration.TotalMilliseconds, Tags(tenant, (Attributes.StoreKind, storeKind)));

    public void ToolCall(TenantId tenant, string agent, string tool, string outcome, TimeSpan? duration)
    {
        _toolCalls.Add(1, Tags(tenant, (Attributes.AgentName, agent), (Attributes.ToolName, tool), (Attributes.ToolOutcome, outcome)));
        if (duration is { } ran)
        {
            _toolDuration.Record(ran.TotalSeconds, Tags(tenant, (Attributes.ToolName, tool)));
        }
    }

    public void ApprovalRequested(TenantId tenant, string agent, string tool) =>
        _approvalRequests.Add(1, Tags(tenant, (Attributes.AgentName, agent), (Attributes.ToolName, tool)));

    public void ApprovalDecided(TenantId tenant, string agent, string tool, string decision, TimeSpan wait) =>
        _approvalWait.Record(Math.Max(0, wait.TotalSeconds), Tags(tenant, (Attributes.AgentName, agent), (Attributes.ToolName, tool), (Attributes.ApprovalDecision, decision)));

    public void QuotaRefused(TenantId tenant, string quota) => _quotaRefusals.Add(1, Tags(tenant, (Attributes.Quota, quota)));

    public void SandboxExecuted(TenantId? tenant, string provider, string isolation, string outcome, TimeSpan duration)
    {
        _sandboxExecutions.Add(1, Tags(tenant, (Attributes.SandboxProvider, provider), (Attributes.SandboxIsolation, isolation), (Attributes.SandboxOutcome, outcome)));
        _sandboxDuration.Record(duration.TotalSeconds, Tags(tenant, (Attributes.SandboxProvider, provider)));
    }

    public void ContextProvided(TenantId tenant, string provider, TimeSpan duration) =>
        _contextDuration.Record(duration.TotalSeconds, Tags(tenant, (Attributes.ContextProvider, provider)));

    public void GuardrailVerdict(TenantId tenant, string guardrail, string stage, string verdict) =>
        _guardrailVerdicts.Add(1, Tags(tenant, (Attributes.Guardrail, guardrail), (Attributes.GuardrailStage, stage), (Attributes.GuardrailVerdict, verdict)));

    public void Dispose()
    {
        if (_ownsMeter)
        {
            _meter.Dispose();
        }
    }

    /// <summary>The wire name of a status: <c>completed</c>, <c>failed</c>, and so on.</summary>
    public static string Wire(RunStatus status) => Snake(status.ToString());

    /// <summary>The wire name of an end reason: <c>token_budget</c>, <c>host_failed</c>, and so on.</summary>
    public static string Wire(RunEndReason reason) => Snake(reason.ToString());

    /// <summary>Whether an end is a stop by a limit of the run's budget (design 11, section 3: budget and quota refusals).</summary>
    public static bool IsBudgetStop(RunEndReason reason) =>
        reason is RunEndReason.StepLimit or RunEndReason.TokenBudget or RunEndReason.CostBudget or RunEndReason.TimeLimit or RunEndReason.QuotaExhausted;

    private TagList Tags(TenantId? tenant, params ReadOnlySpan<(string Key, string Value)> tags)
    {
        var list = new TagList();
        foreach (var (key, value) in tags)
        {
            list.Add(key, value);
        }

        if (tenant is { } id && ByTenant)
        {
            list.Add(Attributes.TenantId, id.Value);
        }

        return list;
    }

    private static string Snake(string name)
    {
        var builder = new System.Text.StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0)
            {
                builder.Append('_');
            }

            builder.Append(char.ToLowerInvariant(name[i]));
        }

        return builder.ToString();
    }
}
