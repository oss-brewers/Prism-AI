namespace Prism.Agents.Runs;

/// <summary>Why a run ended (design 04, sections 6 and 7.3; AGT-3). Every run that ends has exactly one.</summary>
public enum RunEndReason
{
    /// <summary>A final answer.</summary>
    Completed,

    /// <summary>The step limit was reached: <c>run.step_limit</c>.</summary>
    StepLimit,

    /// <summary>The token budget was reached: <c>run.token_budget</c>.</summary>
    TokenBudget,

    /// <summary>The cost budget was reached: <c>run.cost_budget</c>.</summary>
    CostBudget,

    /// <summary>The time limit was reached: <c>run.time_limit</c>.</summary>
    TimeLimit,

    /// <summary>The same call was repeated too many times in a row: <c>run.loop_detected</c>.</summary>
    LoopDetected,

    /// <summary>The model failed after the gateway's retries and fallbacks: <c>model.*</c>.</summary>
    ModelFailed,

    /// <summary>A tool marked to end the run failed: <c>tool.failed</c>.</summary>
    ToolFailed,

    /// <summary>A guardrail blocked the input or the output: <c>guardrail.blocked</c>.</summary>
    GuardrailBlocked,

    /// <summary>The output did not match its schema after the repairs: <c>output.invalid</c>.</summary>
    OutputInvalid,

    /// <summary>A hook vetoed the run or a model call: <c>hook.vetoed</c>.</summary>
    HookVetoed,

    /// <summary>Knowledge that the agent requires could not be reached: <c>knowledge.unavailable</c>.</summary>
    KnowledgeUnavailable,

    /// <summary>The tenant's quota ran out during the run: <c>quota.exhausted</c>.</summary>
    QuotaExhausted,

    /// <summary>The version of the agent the run started with cannot be resolved: <c>agent.version_unavailable</c>.</summary>
    AgentVersionUnavailable,

    /// <summary>An approval expired under a rule that ends the run: <c>approval.expired</c>.</summary>
    ApprovalExpired,

    /// <summary>The run host gave up or lost the run: <c>host.retries_exhausted</c>, <c>host.lost</c>.</summary>
    HostFailed,

    /// <summary>The run was cancelled: <c>run.cancelled</c>.</summary>
    Cancelled,
}
