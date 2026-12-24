using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Prism.Agents.Storage;
using Prism.Agents.Tools.Pipeline;
using Prism.Gateway;

namespace Prism.Agents.Runtime;

/// <summary>Structured output (design 04, section 9.1; AGT-7). <see cref="OutputMode.Native"/> asks through
/// <see cref="ChatResponseFormat.ForJsonSchema(JsonElement, string?, string?)"/>, where every model of the step's route declares structured
/// output; <see cref="OutputMode.Validated"/>, and a native contract whose route has a model without it, put the schema into the instructions,
/// and any model can answer. In both modes the final answer is parsed and checked against the schema with the extracted
/// <see cref="JsonSchemaChecker"/>: a provider's promise is not taken on trust. An invalid answer is repaired in another step: the model is
/// sent the list of what is wrong and asked for the corrected JSON alone, up to <c>RunLimits.MaxOutputRepairs</c> times, each step counting
/// against the step limit and the budget; then the run ends with <c>output.invalid</c>, the last answer and its errors in the result.</summary>
internal static class OutputContract
{
    /// <summary>The author of a repair request in the session's history, by which the repairs of a run are counted when it resumes.</summary>
    public const string RepairAuthor = "prism.output-repair";

    /// <summary>Writes the contract onto the options of a step's model call.</summary>
    /// <param name="options">The options.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="route">The models the step could be answered from; none for a replayed step, or where Prism Gateway's catalogue is not
    /// registered, and the declared mode stands.</param>
    /// <param name="logger">Where a native contract that falls to validated is reported.</param>
    public static void Apply(ChatOptions options, AgentDefinition agent, IReadOnlyList<ModelDescriptor> route, ILogger logger)
    {
        if (agent.Output is not { } output)
        {
            return;
        }

        var plain = route.FirstOrDefault(m => !m.Has(ModelCapabilities.StructuredOutput));
        if (output.Mode == OutputMode.Native && plain is null)
        {
            options.ResponseFormat = ChatResponseFormat.ForJsonSchema(output.Schema, output.Name);
            return;
        }

        if (plain is not null && output.Mode == OutputMode.Native)
        {
            logger.LogWarning("Agent {Agent}: the model {Model} does not declare structured output, so the output {Output} is asked for in the instructions and validated.",
                agent.Name, plain.Reference, output.Name);
        }

        options.Instructions = string.IsNullOrEmpty(options.Instructions) ? Instruction(output) : options.Instructions + "\n\n" + Instruction(output);
    }

    /// <summary>The instruction that asks for the output in validated mode.</summary>
    /// <param name="output">The contract.</param>
    /// <returns>The instruction.</returns>
    public static string Instruction(OutputSchema output)
    {
        return $"When you give your final answer, answer with one JSON value alone, with nothing before or after it, that matches this JSON schema ('{output.Name}'):\n{output.Schema.GetRawText()}";
    }

    /// <summary>Parses a final answer and checks it against the schema.</summary>
    /// <param name="output">The contract.</param>
    /// <param name="text">The answer's text.</param>
    /// <returns>The value, and what is wrong with it: none when it matches.</returns>
    public static (JsonElement? Value, IReadOnlyList<string> Errors) Check(OutputSchema output, string? text)
    {
        var json = Unfenced(text);
        if (json.Length == 0)
        {
            return (null, ["The answer is empty; one JSON value that matches the schema is expected."]);
        }

        JsonElement value;
        try
        {
            using var document = JsonDocument.Parse(json);
            value = document.RootElement.Clone();
        }
        catch (JsonException exception)
        {
            return (null, [$"The answer is not JSON: {exception.Message}"]);
        }

        var errors = JsonSchemaChecker.Check(output.Schema, value);
        return errors.Count == 0 ? (value, []) : (value, errors);
    }

    /// <summary>The request that asks the model to repair its answer: what is wrong, and the corrected JSON alone.</summary>
    /// <param name="output">The contract.</param>
    /// <param name="errors">What is wrong.</param>
    /// <returns>The message, from the user's side.</returns>
    public static ChatMessage RepairRequest(OutputSchema output, IReadOnlyList<string> errors)
    {
        return new ChatMessage(ChatRole.User,
            $"Your answer does not match the JSON schema of '{output.Name}':\n- {string.Join("\n- ", errors)}\nReply with the corrected JSON alone, with nothing before or after it.");
    }

    /// <summary>How many times a run has asked for a repair, from the session's history.</summary>
    /// <param name="history">The session's messages.</param>
    /// <param name="run">The run.</param>
    /// <returns>The repairs asked so far.</returns>
    public static int RepairsIn(IEnumerable<StoredMessage> history, RunId run)
    {
        return history.Count(m => m.Run == run && string.Equals(m.AuthorAgent, RepairAuthor, StringComparison.Ordinal));
    }

    // A model in validated mode may fence its JSON as code; the fence is not part of the answer.
    private static string Unfenced(string? text)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var firstLine = trimmed.IndexOf('\n', StringComparison.Ordinal);
        var body = firstLine < 0 ? string.Empty : trimmed[(firstLine + 1)..];
        return (body.EndsWith("```", StringComparison.Ordinal) ? body[..^3] : body).Trim();
    }
}
