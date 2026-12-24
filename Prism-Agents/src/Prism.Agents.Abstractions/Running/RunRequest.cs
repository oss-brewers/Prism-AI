using System.Security.Claims;
using Microsoft.Extensions.AI;
using Prism.Agents.Hosting;
using Prism.Agents.Internal;
using Prism.Agents.Tenancy;

namespace Prism.Agents;

/// <summary>A request to start a run of an agent (design 04, section 4; AGT-14).</summary>
public sealed record RunRequest
{
    private readonly IReadOnlyList<ChatMessage> _input = [];
    private readonly IReadOnlyDictionary<string, string> _userTokens = new Dictionary<string, string>();
    private readonly IReadOnlyDictionary<string, string> _metadata = new Dictionary<string, string>();
    private readonly IReadOnlyDictionary<string, string> _headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The agent's name.</summary>
    public required string Agent { get; init; }

    /// <summary>The version of the agent; the current one when null.</summary>
    public string? AgentVersion { get; init; }

    /// <summary>The input messages.</summary>
    public required IReadOnlyList<ChatMessage> Input { get => _input; init => _input = Frozen.List(value); }

    /// <summary>The session the run continues; a new session when null.</summary>
    public SessionId? Session { get; init; }

    /// <summary>The run's identifier; generated when null. It is the run host's idempotency key.</summary>
    public RunId? Run { get; init; }

    /// <summary>A key that makes a retried start return the first run, within the tenant (AGT-14).</summary>
    public string? IdempotencyKey { get; init; }

    /// <summary>The authenticated caller, as the host knows it: what the tenant resolver reads (TEN-2).</summary>
    public ClaimsPrincipal? Caller { get; init; }

    /// <summary>The run's tenant, for the host's own code that knows it already, as <see cref="IAgentRunner.AttachAsync"/> takes it: an agent
    /// node of a business workflow starts its run in the workflow instance's tenant (design 08, section 7). When set, the tenant resolver is
    /// not asked and <see cref="Caller"/> is not read for the tenant; every other check of admission applies to it.</summary>
    public TenantId? Tenant { get; init; }

    /// <summary>The headers of the request the call came with, for a resolver made with <c>TenantResolvers.FromHeader</c>, which the host
    /// accepts in the development environment only. Not part of the request's idempotency hash.</summary>
    public IReadOnlyDictionary<string, string> Headers { get => _headers; init => _headers = Frozen.Headers(value); }

    /// <summary>The end user the run acts for.</summary>
    public RunPrincipal? User { get; init; }

    /// <summary>Overrides of the agent's model parameters, field by field (MDL-7).</summary>
    public ModelParameters? Parameters { get; init; }

    /// <summary>The run's limits in place of the agent's, never above the tenant's or the deployment's ceiling (AGT-4).</summary>
    public RunLimits? Limits { get; init; }

    /// <summary>How the run host begins the run.</summary>
    public RunStartMode Mode { get; init; } = RunStartMode.Interactive;

    /// <summary>Whether tools with side effects are not executed (AGT-17).</summary>
    public bool DryRun { get; init; }

    /// <summary>What the start does when another run is advancing the session it continues (design 07, section 2): refuse with
    /// <c>session.busy</c>, the default, or wait until that run has ended and then start. One run at a time advances a session.</summary>
    public SessionBusyBehavior WhenSessionBusy { get; init; }

    /// <summary>Tokens of the user for other services, by audience, such as the user's Prism-RAG token.</summary>
    public IReadOnlyDictionary<string, string> UserTokens { get => _userTokens; init => _userTokens = Frozen.Map(value); }

    /// <summary>The host's own facts about the run, kept with it and never sent to the model.</summary>
    public IReadOnlyDictionary<string, string> Metadata { get => _metadata; init => _metadata = Frozen.Map(value); }
}
