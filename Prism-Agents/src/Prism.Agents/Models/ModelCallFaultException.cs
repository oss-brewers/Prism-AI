using Prism.Gateway;

namespace Prism.Agents.Models;

/// <summary>A model call failed with an exception that is not Prism Gateway's (design 05, section 5.1): thrown by a decorator of
/// <see cref="IModelGateway"/> above the gateway's pipeline, or by the client it returned, where a provider beneath the gateway would have been
/// wrapped as a <see cref="ModelException"/>. <see cref="BudgetChatClient"/>, the last decorator of Prism-Agents before the gateway's client,
/// wraps it, so that <see cref="ModelErrorMapper"/> ends the run with <see cref="Runs.RunEndReason.ModelFailed"/> and <c>unexpected</c>, as it
/// ends it for a gateway code it does not know, instead of the host taking it for a failure of its own and repeating the model call.</summary>
internal sealed class ModelCallFaultException(Exception inner)
    : Exception("The model call failed with an exception that is not Prism Gateway's.", inner)
{
    /// <summary>Whether an exception of a model call is wrapped: not one the gateway or the budget threw, nor a cancellation the step asked for
    /// (the caller's, or the run's active time), which are mapped or handled as they are. A cancellation nobody asked for, such as a client's
    /// own time-out above the gateway, is wrapped.</summary>
    /// <param name="exception">What the call threw.</param>
    /// <param name="ct">The call's cancellation.</param>
    /// <returns>Whether it is wrapped.</returns>
    public static bool Wraps(Exception exception, CancellationToken ct) => exception switch
    {
        ModelException or AgentException or ModelCallFaultException => false,
        OperationCanceledException => !ct.IsCancellationRequested,
        _ => true,
    };
}
