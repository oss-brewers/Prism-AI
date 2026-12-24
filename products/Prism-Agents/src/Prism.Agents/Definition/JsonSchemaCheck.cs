using System.Text.Json;
using Prism.Agents.Tools.Pipeline;

namespace Prism.Agents.Definition;

/// <summary>Checks a JSON value against a JSON schema with the checker that the runtime applies to a tool call's arguments and to an agent's
/// structured output (design 04, section 9.1; design 06, section 4.1): the same subset of JSON Schema and the same faults, so that a value
/// judged outside a run, such as by the evaluation harness (WP-8.7), is judged as a run judges it.</summary>
public static class JsonSchemaCheck
{
    /// <summary>What is wrong with a value; none when it matches the schema.</summary>
    /// <param name="schema">The JSON schema.</param>
    /// <param name="value">The value.</param>
    /// <returns>The faults, in order, each naming the JSON pointer of the value it is about.</returns>
    public static IReadOnlyList<string> Faults(JsonElement schema, JsonElement value) => JsonSchemaChecker.Check(schema, value);
}
