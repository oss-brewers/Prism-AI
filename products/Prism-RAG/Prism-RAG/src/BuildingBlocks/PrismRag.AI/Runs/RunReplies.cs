using PrismRag.Abstractions.Common;
using System.Text.Json;
using PrismRag.Abstractions.Agents;

namespace PrismRag.AI.Runs;

/// <summary>A reply to a run's request was refused: its shape is not what the request asked for. The run stays suspended.</summary>
public sealed class RunReplyRejectedException : Exception
{
    /// <summary>The code of the refusal.</summary>
    public const string Code = "run.reply_invalid";

    /// <summary>Creates the exception.</summary>
    public RunReplyRejectedException()
        : this(["The reply is not what the request asked for."])
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public RunReplyRejectedException(string message)
        : base(message) => Faults = [message];

    /// <summary>Creates the exception with a message and its cause.</summary>
    public RunReplyRejectedException(string message, Exception innerException)
        : base(message, innerException) => Faults = [message];

    /// <summary>Creates the exception for the faults found.</summary>
    public RunReplyRejectedException(IReadOnlyList<string> faults)
        : base($"The reply is not what the request asked for: {string.Join(" ", faults ?? [])}") => Faults = faults ?? [];

    /// <summary>What is wrong with the reply.</summary>
    public IReadOnlyList<string> Faults { get; }
}

/// <summary>
/// What a reply to a request must be (design document 04, section 6.3): to an approval, an object with
/// <c>approved</c> true or false and an optional <c>reason</c>; to an input whose question carries a form schema
/// (<c>data.schema</c>), a value that meets it; to any other input, any JSON value.
/// </summary>
public static class ReplyRules
{
    /// <summary>The faults of a reply to a request; none when it may be given.</summary>
    public static IReadOnlyList<string> Check(HostPendingRequest request, JsonElement reply)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (reply.ValueKind == JsonValueKind.Undefined)
        {
            return ["The reply is empty."];
        }

        if (request.PortId.StartsWith(RunEventProjector.ApprovalPortPrefix, StringComparison.Ordinal))
        {
            var faults = new List<string>();
            if (reply.ValueKind != JsonValueKind.Object || !reply.TryGetProperty("approved", out var approved) || approved.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                faults.Add("A reply to an approval has 'approved', true or false.");
            }
            else if (reply.TryGetProperty("reason", out var reason) && reason.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            {
                faults.Add("The reason of an approval is text.");
            }

            return faults;
        }

        return Schema(request.Payload) is { } schema ? JsonSchemaChecker.Check(schema, reply) : [];
    }

    // The form schema a question carries, at data.schema of the question a node asked, or at schema.
    private static JsonElement? Schema(JsonElement question)
    {
        if (question.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (question.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("schema", out var nested) && nested.ValueKind == JsonValueKind.Object)
        {
            return nested;
        }

        return question.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.Object ? schema : null;
    }
}
