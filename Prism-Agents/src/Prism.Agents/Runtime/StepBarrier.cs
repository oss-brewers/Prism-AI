using Microsoft.Extensions.AI;

namespace Prism.Agents.Runtime;

/// <summary>The barrier behind <c>Terminate</c> (design 04, section 5.6; probe B6, B7): a segment passes one request to the model, or to the
/// journal that answers for it. When nothing set <c>Terminate</c>, such as when an unknown call is the last of a response, the function-invoking
/// client asks again although <c>MaximumIterationsPerRequest</c> is one; that request is answered with an empty marker response, which ends the
/// client's loop, and neither the model nor the budget is reached. The stepper drops the marker before it commits, so a step ends at a
/// checkpoint in every case (STA-1).</summary>
internal sealed class StepBarrier
{
    /// <summary>The message identifier of the marker.</summary>
    public const string MarkerId = "prism.step-barrier";

    private int _requests;

    /// <summary>Counts a request of the segment, and says whether the barrier answers it.</summary>
    /// <returns>True for every request after the first.</returns>
    public bool Holds() => ++_requests > 1;

    /// <summary>The marker response: one assistant message with no content and no call, which ends the loop.</summary>
    /// <returns>A new marker.</returns>
    public static ChatResponse Marker() =>
        new(new ChatMessage(ChatRole.Assistant, (IList<AIContent>)[]) { MessageId = MarkerId }) { ResponseId = MarkerId, FinishReason = ChatFinishReason.Stop };

    /// <summary>Whether a message of the step is the marker, whole or as the framework assembled it from a stream.</summary>
    /// <param name="message">The message.</param>
    /// <returns>True for the marker.</returns>
    public static bool IsMarker(ChatMessage message) => string.Equals(message.MessageId, MarkerId, StringComparison.Ordinal);
}
