using Prism.Agents.Runs;
using Prism.Gateway;

namespace Prism.Agents.Models;

/// <summary>What a failed model call means for a run: the error, with the gateway's code, retry flag and retry time unchanged (EXT-6), and
/// the reason the run ends; or no reason, where the run does not end and the run host repeats the step.</summary>
/// <param name="Error">The error.</param>
/// <param name="EndReason">The reason the run ends; null when it does not end.</param>
internal sealed record ModelFailure(AgentError Error, RunEndReason? EndReason)
{
    /// <summary>Whether the failure ends the run.</summary>
    public bool EndsRun => EndReason is not null;
}

/// <summary>Maps a failure of a step's model call to a <see cref="ModelFailure"/> (design 05, section 5.1). Every exception of Prism Gateway
/// ends the run with <see cref="RunEndReason.ModelFailed"/> and the gateway's code, except two: a used-up quota ends it with
/// <see cref="RunEndReason.QuotaExhausted"/> and <c>quota.exhausted</c>, and <c>gateway.unavailable</c> does not end it (SEC-9: the call is
/// refused, the step fails as a failure of the host, and the host repeats it). When the run's active time had ended, the run ends with
/// <c>run.time_limit</c>, whatever the call ended with. The budget's refusals end it with their budget's reason. An exception that is not the
/// gateway's, thrown from above its pipeline (<see cref="ModelCallFaultException"/>), ends it with <see cref="RunEndReason.ModelFailed"/> and
/// <c>unexpected</c>. Nothing here retries: retry
/// and fallback are the gateway's, and a step is retried at one level only (ADR-014).</summary>
internal static class ModelErrorMapper
{
    /// <summary>Maps a failure of a model call.</summary>
    /// <param name="exception">What the chain threw.</param>
    /// <param name="activeTimeEnded">Whether the run's active time had ended when the call failed.</param>
    /// <returns>The failure; null for an exception that is not a failure of model access, such as the caller's cancellation before the
    /// run's active time ended, which the stepper handles.</returns>
    public static ModelFailure? Map(Exception exception, bool activeTimeEnded = false)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (activeTimeEnded && exception is ModelException or OperationCanceledException or ModelCallFaultException)
        {
            return new(AgentErrorCatalogue.Create(AgentErrorCodes.RunTimeLimit, "The run's active time ended during a model call."), RunEndReason.TimeLimit);
        }

        return exception switch
        {
            QuotaExceededException quota => new(Quota(quota), RunEndReason.QuotaExhausted),
            GatewayUnavailableException unavailable => new(FromGateway(unavailable, AgentErrorCodes.GatewayUnavailable), null),
            ModelException model => new(FromGateway(model, Code(model)), RunEndReason.ModelFailed),
            AgentException { Error.Code: AgentErrorCodes.RunTokenBudget } budget => new(budget.Error, RunEndReason.TokenBudget),
            AgentException { Error.Code: AgentErrorCodes.RunCostBudget or AgentErrorCodes.LimitsCostUnpriced } budget => new(budget.Error, RunEndReason.CostBudget),
            AgentException { Error.Code: AgentErrorCodes.ContextWindowExceeded } window => new(window.Error, RunEndReason.ModelFailed),
            ModelCallFaultException fault => new(Fault(fault), RunEndReason.ModelFailed),
            _ => null,
        };
    }

    // The gateway's code where the catalogue has it; a code of the gateway's own operations, which a model call does not raise, as unexpected.
    private static string Code(ModelException exception) => exception.Code switch
    {
        GatewayErrorCodes.AuthFailed or GatewayErrorCodes.RateLimited or GatewayErrorCodes.Timeout or GatewayErrorCodes.Unavailable
            or GatewayErrorCodes.BadRequest or GatewayErrorCodes.BadResponse or GatewayErrorCodes.CapabilityMissing
            or GatewayErrorCodes.ModelUnknown or GatewayErrorCodes.ConnectionUnknown or GatewayErrorCodes.RouteUnknown
            or GatewayErrorCodes.NotPermitted or GatewayErrorCodes.EndpointBlocked => exception.Code,
        _ => AgentErrorCodes.Unexpected,
    };

    // An exception of a model call that is not the gateway's ends the run as an unknown code of the gateway does: unexpected, with the default
    // message, since what an unknown exception says is not the caller's to read; the exception's type is kept for the operator.
    private static AgentError Fault(ModelCallFaultException fault) =>
        AgentErrorCatalogue.Create(AgentErrorCodes.Unexpected, metadata: new Dictionary<string, object?> { ["exception"] = fault.InnerException?.GetType().Name });

    // A used-up quota ends the run with quota.exhausted, and carries what the gateway said: the quota, the limit, the use and the next period.
    private static AgentError Quota(QuotaExceededException quota)
    {
        var error = AgentErrorCatalogue.Create(AgentErrorCodes.QuotaExhausted, quota.Message, quota.RetryAfter, new Dictionary<string, object?>
        {
            ["gatewayCode"] = quota.Code,
            ["quota"] = quota.Quota.ToString(),
            ["limit"] = quota.Limit,
            ["used"] = quota.Used,
            ["resetsAt"] = quota.ResetsAt,
        });
        return error with { Retryable = quota.Retryable };
    }

    private static AgentError FromGateway(ModelException exception, string code)
    {
        var metadata = new Dictionary<string, object?> { ["gatewayCode"] = exception.Code };
        if (exception.Model is { } model)
        {
            metadata["model"] = model.ToString();
        }

        if (exception.Detail is { } detail)
        {
            metadata["detail"] = detail;
        }

        if (exception.ProviderRequestId is { } requestId)
        {
            metadata["providerRequestId"] = requestId;
        }

        if (exception is ModelCapabilityException capability)
        {
            metadata["capability"] = capability.Capability.ToString();
        }

        var error = AgentErrorCatalogue.Create(code, code == AgentErrorCodes.Unexpected ? null : exception.Message, exception.RetryAfter, metadata);
        return error with { Retryable = exception.Retryable };
    }
}
