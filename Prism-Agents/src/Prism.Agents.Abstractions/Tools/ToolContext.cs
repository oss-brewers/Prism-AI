using System.Globalization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Tools;

/// <summary>What a tool receives with each call (design 04, section 5.7; TOOL-7, SEC-6): the tenant, the run, the step, the call and its
/// attempt, the end user the run acts for, and the host's services. A tool method takes a parameter of this type when it wants one: the tool
/// pipeline binds it from <see cref="AIFunctionArguments.Context"/>, and it is left out of the schema the model sees, so the model can neither
/// see nor supply it. It reaches a tool by that parameter alone: no static and no async-local holds it.</summary>
public sealed class ToolContext
{
    /// <summary>The run's tenant.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The end user the run acts for; null for a run with no user, which is anonymous and never the identity of the process (SEC-6).</summary>
    public RunPrincipal? User { get; init; }

    /// <summary>The run's session.</summary>
    public required SessionId Session { get; init; }

    /// <summary>The run.</summary>
    public required RunId Run { get; init; }

    /// <summary>The agent whose step requested the call.</summary>
    public required string Agent { get; init; }

    /// <summary>The step.</summary>
    public required int Step { get; init; }

    /// <summary>The provider's identifier of the call: the same on every attempt (STA-4).</summary>
    public required string CallId { get; init; }

    /// <summary>The attempt: 1, or higher when the call runs again after a restart.</summary>
    public int Attempt { get; init; } = 1;

    /// <summary>Whether the run is a dry run, in which a tool that changes state is not executed (design 04, section 9.5).</summary>
    public bool DryRun { get; init; }

    /// <summary>The key by which a tool or a system it calls recognises a repeat: <c>&lt;run id&gt;:&lt;step&gt;:&lt;call id&gt;</c>, the same
    /// on every attempt (STA-4).</summary>
    public string IdempotencyKey => string.Create(CultureInfo.InvariantCulture, $"{Run}:{Step}:{CallId}");

    /// <summary>Where the tool writes its log.</summary>
    public required ILogger Logger { get; init; }

    /// <summary>The host's services, such as the file store.</summary>
    public required IServiceProvider Services { get; init; }

    /// <summary>Cancelled when the call is to stop: at the tool's timeout, or when the run is cancelled.</summary>
    public CancellationToken Cancellation { get; init; }

    /// <summary>The context that the tool pipeline placed in a call's arguments, where it placed one.</summary>
    /// <param name="arguments">The arguments of a call.</param>
    /// <returns>The context, or null.</returns>
    public static ToolContext? From(AIFunctionArguments arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return arguments.Context is { } context && context.TryGetValue(typeof(ToolContext), out var value) ? value as ToolContext : null;
    }
}
