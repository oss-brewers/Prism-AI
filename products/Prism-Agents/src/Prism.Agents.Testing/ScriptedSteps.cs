using Microsoft.Extensions.AI;
using Prism.Gateway.Testing;

namespace Prism.Agents.Testing;

/// <summary>Helpers that script one step of a model through Prism Gateway's <see cref="ScriptedResponse"/> (GWY-8): tool calls, an answer,
/// and the usage reported with each.</summary>
public static class ScriptedSteps
{
    /// <summary>A response that calls one tool.</summary>
    /// <param name="name">The tool.</param>
    /// <param name="arguments">Its arguments: a dictionary, or an object whose properties are the arguments.</param>
    /// <param name="callId">The call's identifier; <c>call_1_&lt;name&gt;</c> when null.</param>
    /// <returns>The response.</returns>
    public static ScriptedResponse ToolCall(string name, object? arguments = null, string? callId = null) => ToolCalls((name, arguments, callId));

    /// <summary>A response that calls several tools at once, in order.</summary>
    /// <param name="calls">The tools and their arguments; a call with no identifier gets <c>call_&lt;n&gt;_&lt;name&gt;</c>.</param>
    /// <returns>The response.</returns>
    public static ScriptedResponse ToolCalls(params (string Name, object? Arguments, string? CallId)[] calls)
    {
        ArgumentNullException.ThrowIfNull(calls);
        if (calls.Length == 0)
        {
            throw new ArgumentException("A response with tool calls has at least one.", nameof(calls));
        }

        var contents = calls.Select((c, i) => new FunctionCallContent(c.CallId ?? $"call_{i + 1}_{c.Name}", c.Name, Arguments(c.Arguments))).ToList();
        return new ScriptedResponse { ToolCalls = contents, FinishReason = ChatFinishReason.ToolCalls };
    }

    /// <summary>A final answer.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The response.</returns>
    public static ScriptedResponse Answer(string text) => ScriptedResponse.WithText(text ?? throw new ArgumentNullException(nameof(text)));

    /// <summary>The same response, reporting this usage.</summary>
    /// <param name="response">The response.</param>
    /// <param name="inputTokens">Input tokens.</param>
    /// <param name="outputTokens">Output tokens.</param>
    /// <returns>The response with the usage.</returns>
    public static ScriptedResponse WithUsage(this ScriptedResponse response, long inputTokens, long outputTokens)
    {
        ArgumentNullException.ThrowIfNull(response);
        return response with { Usage = new UsageDetails { InputTokenCount = inputTokens, OutputTokenCount = outputTokens, TotalTokenCount = inputTokens + outputTokens } };
    }

    private static Dictionary<string, object?> Arguments(object? arguments) => arguments switch
    {
        null => [],
        IDictionary<string, object?> dictionary => new Dictionary<string, object?>(dictionary, StringComparer.Ordinal),
        _ => ScriptedJson.Arguments(arguments),
    };
}
