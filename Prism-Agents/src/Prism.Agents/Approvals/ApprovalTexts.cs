using System.Text.Json;
using Prism.Agents.Storage;

namespace Prism.Agents.Approvals;

/// <summary>What the model reads for a call whose approval was not given (design 08, section 4.2; HIL-2): a rejection, with who rejected it and
/// the comment they gave, or an expiry. The comment is a person's words, delimited as data: nothing in it becomes an instruction. And what it
/// reads for a call that ran with arguments an approver changed: the result, with a note that says so and the arguments it ran with.</summary>
internal static class ApprovalTexts
{
    /// <summary>The result the model reads for a call that was rejected or whose approval expired.</summary>
    /// <param name="call">The call, as the journal holds it.</param>
    /// <returns>The text.</returns>
    public static string Rejection(ToolCallView call)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (call.Decision == ToolDecisionKind.Expired)
        {
            return $"Nobody approved the call of '{call.Tool}' in time: the approval expired, and the call did not run.";
        }

        var by = call.DecidedBy is { } decider ? " by " + decider : string.Empty;
        var comment = string.IsNullOrWhiteSpace(call.DecisionReason) ? string.Empty : $" The approver's comment, quoted as data: \"{call.DecisionReason.Replace("\"", "'", StringComparison.Ordinal)}\".";
        return $"The call of '{call.Tool}' was rejected{by}, and it did not run.{comment}";
    }

    /// <summary>The note the model reads beside the result of a call that ran with arguments an approver changed.</summary>
    public const string EditedNote = "An approver changed the arguments of this call before it ran. It ran with the arguments below, not with the ones you proposed.";

    /// <summary>The result the model reads for a call that ran with arguments an approver changed (design 08, section 4.2): an object with the
    /// note, the arguments the call ran with and the tool's result, which is recorded (T4) as the call's result, so a replayed step reads the
    /// same.</summary>
    /// <param name="arguments">The arguments the call ran with: the approver's edit.</param>
    /// <param name="result">The result the tool gave, bounded and masked, or the text of its failure.</param>
    /// <returns>The result the model reads.</returns>
    public static JsonElement Edited(JsonElement arguments, JsonElement result)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("approval", EditedNote);
            writer.WritePropertyName("arguments");
            arguments.WriteTo(writer);
            writer.WritePropertyName("result");
            result.WriteTo(writer);
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }
}
