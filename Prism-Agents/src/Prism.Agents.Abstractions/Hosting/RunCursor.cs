using Prism.Agents.Tenancy;

namespace Prism.Agents.Hosting;

/// <summary>The serialisable position of a run, and all that a host checkpoints (design 08, sections 1 and 3.4): the run, its tenant, the step
/// to advance and the format the cursor was written in. Message content, tool results and counters live in the stores of Prism-Agents, so a
/// checkpoint is a few hundred bytes.</summary>
/// <param name="Run">The run.</param>
/// <param name="Tenant">The run's tenant.</param>
/// <param name="Step">The step to advance, from 0.</param>
/// <param name="FormatVersion">The format of the cursor; <see cref="CurrentFormatVersion"/> for one written by this release.</param>
public sealed record RunCursor(RunId Run, TenantId Tenant, int Step, int FormatVersion)
{
    /// <summary>The format this release writes. A release reads what any earlier release of the same major version wrote (STA-5).</summary>
    public const int CurrentFormatVersion = 1;

    /// <summary>The cursor of a run that has taken no step.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <returns>The cursor at step 0.</returns>
    public static RunCursor Start(TenantId tenant, RunId run) => new(run, tenant, 0, CurrentFormatVersion);

    /// <summary>The cursor of the step after this one.</summary>
    /// <returns>The cursor.</returns>
    public RunCursor Next() => this with { Step = Step + 1, FormatVersion = CurrentFormatVersion };
}
