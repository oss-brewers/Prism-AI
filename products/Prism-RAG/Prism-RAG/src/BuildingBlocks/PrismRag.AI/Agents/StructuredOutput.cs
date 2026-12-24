using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Agents;

namespace PrismRag.AI.Agents;

/// <summary>
/// The structured output of an agent (FR-AGT-011): the JSON Schema is given to the model as its response format, and
/// the answer is parsed and checked against it. An answer that is not valid is sent back once with what is wrong; a
/// second one that is not valid fails the node with <see cref="InvalidCode"/>.
/// </summary>
public sealed class StructuredOutputHandler
{
    /// <summary>The code of an answer that is still not valid after its repair.</summary>
    public const string InvalidCode = "agent.structured_output_invalid";

    /// <summary>How many times an answer that is not valid is sent back.</summary>
    public const int Repairs = 1;

    /// <summary>The handler of a schema.</summary>
    /// <param name="schema">The JSON Schema of the answer.</param>
    /// <param name="name">The schema's name, which some providers ask for.</param>
    public StructuredOutputHandler(JsonElement schema, string name = "answer")
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("A structured output's schema is a JSON object.", nameof(schema));
        }

        Schema = schema.Clone();
        Format = ChatResponseFormat.ForJsonSchema(Schema, name);
    }

    /// <summary>The schema.</summary>
    public JsonElement Schema { get; }

    /// <summary>The response format the model is asked for.</summary>
    public ChatResponseFormat Format { get; }

    /// <summary>The answer as JSON and checked, or what is wrong with it. A fenced code block around the JSON is allowed.</summary>
    public (JsonElement? Value, IReadOnlyList<string> Problems) Parse(string answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var text = Unfenced(answer);
        JsonElement value;
        try
        {
            using var document = JsonDocument.Parse(text);
            value = document.RootElement.Clone();
        }
        catch (JsonException failure)
        {
            return (null, [$"The answer is not JSON: {failure.Message}"]);
        }

        var faults = JsonSchemaChecker.Check(Schema, value);
        return faults.Count == 0 ? (value, []) : (null, faults);
    }

    /// <summary>The message that sends an answer back, with what is wrong with it.</summary>
    public static string RepairPrompt(IReadOnlyList<string> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        return "Your answer does not match the JSON Schema it must follow:\n- " + string.Join("\n- ", problems)
            + "\nAnswer again with only the corrected JSON value, and nothing before or after it.";
    }

    private static string Unfenced(string answer)
    {
        var text = answer.Trim();
        if (!text.StartsWith("```", StringComparison.Ordinal))
        {
            return text;
        }

        var start = text.IndexOf('\n', StringComparison.Ordinal);
        var end = text.LastIndexOf("```", StringComparison.Ordinal);
        return start < 0 || end <= start ? text.Trim('`') : text[(start + 1)..end].Trim();
    }
}
