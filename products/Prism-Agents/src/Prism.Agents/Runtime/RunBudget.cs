using System.Globalization;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;

namespace Prism.Agents.Runtime;

/// <summary>What a run has left of its steps, tokens, cost and active time (design 04, section 6; AGT-4), computed from the totals that its
/// committed steps wrote to its record, so that it is the same after a resume, on any instance, as before a crash; no limit is kept in memory
/// only. The stepper checks it before each step; within a step the model chain's budget refuses a call it cannot cover (WP-1.4), and the
/// step's cancellation is set to the active time that remains.</summary>
/// <param name="Limits">The run's limits.</param>
/// <param name="StepsTaken">The steps committed.</param>
/// <param name="TokensUsed">The input and output tokens of the committed steps.</param>
/// <param name="CostUsed">The cost of the committed steps whose cost is known.</param>
/// <param name="ActiveTimeUsed">The running time used.</param>
internal sealed record RunBudget(RunLimits Limits, int StepsTaken, long TokensUsed, decimal CostUsed, TimeSpan ActiveTimeUsed)
{
    /// <summary>The budget of a run, from its record.</summary>
    /// <param name="run">The run's record.</param>
    /// <returns>The budget.</returns>
    public static RunBudget Of(RunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return new RunBudget(run.Limits, run.StepCount, run.InputTokens + run.OutputTokens, run.Cost ?? 0, run.ActiveTime);
    }

    public int RemainingSteps => Math.Max(0, Limits.MaxSteps - StepsTaken);

    public long RemainingTokens => Math.Max(0, Limits.MaxTokens - TokensUsed);

    /// <summary>The cost left; null where the run has no cost budget.</summary>
    public decimal? RemainingCost => Limits.MaxCost is { } max ? Math.Max(0, max - CostUsed) : null;

    public TimeSpan RemainingActiveTime => Limits.MaxActiveTime > ActiveTimeUsed ? Limits.MaxActiveTime - ActiveTimeUsed : TimeSpan.Zero;

    /// <summary>The end of a run that has nothing left to take a step with, in the order steps, tokens, cost, time; or null. The step limit ends
    /// the run at the limit, never after it: a run of at most N steps takes N.</summary>
    /// <returns>The completion, or null when the run may take a step.</returns>
    public RunCompletion? Exhausted()
    {
        if (RemainingSteps == 0)
        {
            return Failed(RunEndReason.StepLimit, AgentErrorCodes.RunStepLimit, $"The run took its {Limits.MaxSteps} steps (MaxSteps) without a final answer.");
        }

        if (RemainingTokens == 0)
        {
            return Failed(RunEndReason.TokenBudget, AgentErrorCodes.RunTokenBudget,
                string.Create(CultureInfo.InvariantCulture, $"The run used {TokensUsed} tokens of its budget of {Limits.MaxTokens} (MaxTokens)."));
        }

        if (RemainingCost == 0)
        {
            return Failed(RunEndReason.CostBudget, AgentErrorCodes.RunCostBudget,
                string.Create(CultureInfo.InvariantCulture, $"The run cost {CostUsed} of its budget of {Limits.MaxCost} (MaxCost)."));
        }

        return RemainingActiveTime == TimeSpan.Zero
            ? Failed(RunEndReason.TimeLimit, AgentErrorCodes.RunTimeLimit,
                string.Create(CultureInfo.InvariantCulture, $"The run used {ActiveTimeUsed:c} of its active time of {Limits.MaxActiveTime:c} (MaxActiveTime)."))
            : null;
    }

    /// <summary>A failed completion with the reason and the error of the catalogue.</summary>
    /// <param name="reason">Why the run ended.</param>
    /// <param name="code">The error's code.</param>
    /// <param name="message">What happened.</param>
    /// <returns>The completion.</returns>
    public static RunCompletion Failed(RunEndReason reason, string code, string message) =>
        new() { Status = RunStatus.Failed, Reason = reason, Error = AgentErrorCatalogue.Create(code, message) };
}
