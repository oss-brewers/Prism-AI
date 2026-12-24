using Microsoft.Extensions.AI;
using Prism.Agents.Tenancy;
using Prism.Gateway;

namespace Prism.Agents.Models;

/// <summary>What the model chain of one run knows (design 05, section 2): who the run is, which agent it runs with which parameters, its
/// budget, and the step in flight with the instant at which the run's active time ends. The decorators are built once for a run; the stepper
/// calls <see cref="BeginStep"/> before each step, so that each step's request carries its own index and deadline.</summary>
internal sealed class RunModelContext
{
    /// <summary>The feature of a step's model call.</summary>
    public const string RunFeature = "agents.run";

    /// <summary>The feature of a summary that a context strategy writes (design 05, section 2).</summary>
    public const string SummaryFeature = "agents.summary";

    /// <summary>The feature of a guardrail that asks a model.</summary>
    public const string GuardrailFeature = "agents.guardrail";

    private readonly TimeProvider _time;
    private ResolvedRoute? _route;

    public RunModelContext(TenantId tenant, RunId run, SessionId session, UserId? user, AgentDefinition agent, ModelBudget budget, TimeProvider time,
        ModelParameters? parameters = null, string feature = RunFeature)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(budget);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentException.ThrowIfNullOrWhiteSpace(feature);
        Tenant = tenant;
        Run = run;
        Session = session;
        User = user;
        Agent = agent;
        Budget = budget;
        _time = time;
        Parameters = parameters ?? agent.Parameters;
        Feature = feature;
    }

    public TenantId Tenant { get; }

    public RunId Run { get; }

    public SessionId Session { get; }

    /// <summary>The user the run acts for, where there is one.</summary>
    public UserId? User { get; }

    public AgentDefinition Agent { get; }

    /// <summary>The parameters in effect: the agent's, overridden field by field by the run's (MDL-7).</summary>
    public ModelParameters Parameters { get; }

    /// <summary>The budget of the run, or of the tree of runs it belongs to.</summary>
    public ModelBudget Budget { get; }

    /// <summary>What the calls serve: <see cref="RunFeature"/> for a step.</summary>
    public string Feature { get; }

    /// <summary>The step in flight; -1 before the first.</summary>
    public int Step { get; private set; } = -1;

    /// <summary>The instant at which the run's active time ends; no retry, wait or fallback of the gateway goes beyond it (GW-API-8).</summary>
    public DateTimeOffset? Deadline { get; private set; }

    /// <summary>Requests for a client made in the step in flight: one for a step that reaches a model, none for one replayed.</summary>
    public int RequestsInStep { get; private set; }

    /// <summary>Where each update of a streamed model call goes the moment it arrives, before it is forwarded (design 04, section 7.2): the
    /// stepper's deltas. None when nothing listens.</summary>
    public Func<ChatResponseUpdate, CancellationToken, ValueTask>? OnUpdate { get; set; }

    /// <summary>The parts of the step's request manifest that the chain and the context add, by name (design 07, section 1): what the context
    /// providers supplied (<c>context</c>) and what the context strategy did to the history (<c>history</c>). They are written with the step's
    /// response (T1). Emptied when a step begins.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, System.Text.Json.JsonElement> ManifestParts { get; } = new(StringComparer.Ordinal);

    /// <summary>The tools the model's provider runs that the step in flight may offer (WP-6.10): its request carries no other tool that is not a
    /// function, and none at all when it is empty, as for every call that is not a step's.</summary>
    public IReadOnlyList<AITool> HostedTools { get; set; } = [];

    /// <summary>The models the step could be answered from, once asked for in the step.</summary>
    internal ResolvedRoute? Route => _route;

    /// <summary>Starts a step: its index, and the active time the run has left, from which the deadline of its model call is taken.</summary>
    /// <param name="step">The step's index.</param>
    /// <param name="remainingActiveTime">What remains of the run's active time; a time already spent leaves a deadline of now.</param>
    public void BeginStep(int step, TimeSpan remainingActiveTime)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(step);
        Step = step;
        Deadline = _time.GetUtcNow() + (remainingActiveTime > TimeSpan.Zero ? remainingActiveTime : TimeSpan.Zero);
        RequestsInStep = 0;
        _route = null;
        ManifestParts.Clear();
    }

    /// <summary>Whether the run's active time had ended at the instant given: a failure of a model call then ends the run with
    /// <c>run.time_limit</c>, whatever the gateway threw (design 05, section 5.1).</summary>
    public bool ActiveTimeEnded() => Deadline is { } deadline && _time.GetUtcNow() >= deadline;

    internal void Remember(ResolvedRoute route) => _route = route;

    internal void CountRequest() => RequestsInStep++;

    internal DateTimeOffset Now() => _time.GetUtcNow();

    /// <summary>The clock of the run.</summary>
    internal TimeProvider Time => _time;
}
