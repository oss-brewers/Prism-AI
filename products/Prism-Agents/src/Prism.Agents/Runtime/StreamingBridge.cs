using Microsoft.Extensions.AI;

namespace Prism.Agents.Runtime;

/// <summary>Turns the model's streamed updates into deltas as they arrive (design 04, section 7.2; NFR-PERF-2): the text and the reasoning of
/// each update, in order, with no buffering. <see cref="Models.StepJournalChatClient"/> hands each update over the moment it arrives, before it
/// forwards it, beneath the framework's function-invoking client, which holds back what follows a function call.</summary>
internal static class StreamingBridge
{
    /// <summary>The deltas of an update.</summary>
    /// <param name="update">The update.</param>
    /// <returns>Each text and reasoning part that is not empty, in order.</returns>
    public static IEnumerable<(string Text, bool Reasoning)> Deltas(ChatResponseUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        foreach (var content in update.Contents)
        {
            switch (content)
            {
                case TextReasoningContent { Text.Length: > 0 } reasoning:
                    yield return (reasoning.Text, true);
                    break;
                case TextContent { Text.Length: > 0 } text:
                    yield return (text.Text, false);
                    break;
            }
        }
    }
}
