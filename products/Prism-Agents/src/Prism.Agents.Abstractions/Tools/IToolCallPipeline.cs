using System.Text.Json;
using Prism.Agents.Events;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Tools;

/// <summary>The one way to a tool for a call that does not come from the model's response (design 06, section 11; SBX-9): code in a sandbox, a
/// tool a provider ran, or another origin. The call passes the same screening and execution as a call of the model, with its origin recorded;
/// which origins may call which tools is the origin policy's, and by default only the model's calls run. The model's own calls take the same
/// stages through the function-invoking client's invoker. There is no second path to a tool.</summary>
public interface IToolCallPipeline
{
    /// <summary>Screens a call, then executes it if it may run.</summary>
    /// <param name="request">The call, its run and its origin.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>What the caller reads: the tool's result, its failure, or why the call did not run.</returns>
    /// <exception cref="AgentException"><c>run.not_found</c>: the tenant has no such run.</exception>
    ValueTask<ToolResult> InvokeAsync(ToolCallRequest request, CancellationToken ct);
}

/// <summary>A call of a tool that does not come from the model's response (design 06, section 11).</summary>
/// <param name="Tool">The tool's name.</param>
/// <param name="Arguments">The arguments, a JSON object.</param>
/// <param name="Origin">Where the call comes from. It is the caller's to state, never read from the arguments.</param>
/// <param name="CallId">The call's identifier, unique in the step: the same on every attempt (STA-4).</param>
public sealed record ToolCallRequest(string Tool, JsonElement Arguments, ToolCallOrigin Origin, string CallId)
{
    /// <summary>The run's tenant.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The run the call is made in.</summary>
    public required RunId Run { get; init; }

    /// <summary>The step the call is made in.</summary>
    public required int Step { get; init; }
}

/// <summary>What a call through <see cref="IToolCallPipeline"/> gave (design 06, sections 4 and 5).</summary>
public sealed record ToolResult
{
    /// <summary>How the call ended.</summary>
    public required ToolCallOutcome Outcome { get; init; }

    /// <summary>What the caller reads: the result, bounded and masked as the tool's result policy says; the safe message of a failure; or the
    /// reason the call did not run.</summary>
    public required JsonElement Content { get; init; }

    /// <summary>The code of a failure or a denial; null when the call succeeded.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>Whether the result was cut to its limit.</summary>
    public bool Truncated { get; init; }

    /// <summary>The file the whole result was stored in, where it was over its limit or binary.</summary>
    public FileId? ResultFile { get; init; }
}
