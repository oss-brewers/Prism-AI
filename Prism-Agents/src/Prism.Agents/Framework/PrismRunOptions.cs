using System.Security.Claims;
using Microsoft.Agents.AI;

namespace Prism.Agents.Framework;

/// <summary>The framework run options that carry what Prism-Agents needs into a run started through Agent Framework's surface (design 04,
/// section 3.1): the authenticated caller, whom the tenant is resolved from and whose name a decision is recorded under; an idempotency key; the
/// user the run acts for; parameter overrides; and limits. Pass it to <c>RunAsync</c> or <c>RunStreamingAsync</c> of a <see cref="PrismAgent"/>
/// or of an agent governed with <c>UsePrismAgents</c>.</summary>
public sealed class PrismRunOptions : AgentRunOptions
{
    /// <summary>Options with nothing set.</summary>
    public PrismRunOptions()
    {
    }

    /// <summary>A copy of other options.</summary>
    /// <param name="options">The options to copy.</param>
    public PrismRunOptions(PrismRunOptions options)
        : base(options ?? throw new ArgumentNullException(nameof(options)))
    {
        Caller = options.Caller;
        IdempotencyKey = options.IdempotencyKey;
        User = options.User;
        Parameters = options.Parameters;
        Limits = options.Limits;
    }

    /// <summary>The authenticated caller, as the host knows it: what the tenant resolver reads (TEN-2), and who decides an approval answered
    /// through the framework's surface.</summary>
    public ClaimsPrincipal? Caller { get; set; }

    /// <summary>A key that makes a retried start return the first run (AGT-14).</summary>
    public string? IdempotencyKey { get; set; }

    /// <summary>The end user the run acts for.</summary>
    public RunPrincipal? User { get; set; }

    /// <summary>Overrides of the agent's model parameters (MDL-7).</summary>
    public ModelParameters? Parameters { get; set; }

    /// <summary>The run's limits in place of the agent's, never above the ceiling (AGT-4).</summary>
    public RunLimits? Limits { get; set; }

    /// <inheritdoc />
    public override AgentRunOptions Clone() => new PrismRunOptions(this);
}
