using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Contexts;

/// <summary>What one context provider supplied, as the model is sent it and as the journal keeps it (design 07, sections 1 and 4; SEC-3): one
/// user message after the history, delimited as data with its origin, <c>&lt;context source="key"&gt;</c>. A provider's instructions go in the
/// block, never in the agent's instructions; its tools are dropped, since a tool the agent was not given is not one its tenant may use (SEC-2),
/// and their names are recorded. A contribution beyond the provider's allowance is cut, with a marker that says so.</summary>
internal sealed partial record ContextBlock
{
    /// <summary>The format of a recorded block.</summary>
    public const int FormatVersion = 1;

    /// <summary>The marker at the end of a block that was cut.</summary>
    public const string TruncationMarker = "[truncated: this context was cut to its allowance of {0} tokens]";

    private static readonly CompositeFormat Marker = CompositeFormat.Parse(TruncationMarker);

    /// <summary>The provider's key.</summary>
    public required string Key { get; init; }

    /// <summary>The delimited text the model is sent; none when the provider supplied nothing or failed.</summary>
    public string? Text { get; init; }

    /// <summary>Its estimated size in tokens.</summary>
    public int Tokens { get; init; }

    /// <summary>Whether it was cut to the allowance.</summary>
    public bool Truncated { get; init; }

    /// <summary>The names of the tools the provider supplied, which were dropped.</summary>
    public IReadOnlyList<string> DroppedTools { get; init; } = [];

    /// <summary>The parts of the provider's messages that are not text, which were dropped.</summary>
    public int DroppedContents { get; init; }

    /// <summary>Why the provider supplied nothing, where it failed and the run went on.</summary>
    public string? Failure { get; init; }

    /// <summary>A conservative estimate of the tokens of a text, where no counter of the model is at hand: one for every four characters.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The estimate.</returns>
    public static int Estimate(string? text) => string.IsNullOrEmpty(text) ? 0 : (text.Length + 3) / 4;

    /// <summary>The block of what a provider supplied.</summary>
    /// <param name="key">The provider's key.</param>
    /// <param name="instructions">The instructions it supplied.</param>
    /// <param name="messages">The messages it supplied.</param>
    /// <param name="tools">The tools it supplied.</param>
    /// <param name="maxTokens">Its allowance, where it has one.</param>
    /// <returns>The block.</returns>
    public static ContextBlock Of(string key, string? instructions, IEnumerable<ChatMessage> messages, IEnumerable<AITool>? tools, int? maxTokens)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(messages);
        var body = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(instructions))
        {
            body.Append(instructions.Trim()).Append('\n');
        }

        var dropped = 0;
        foreach (var message in messages)
        {
            foreach (var content in message.Contents)
            {
                if (content is TextContent { Text: { } text })
                {
                    if (text.Length > 0)
                    {
                        body.Append(text.Trim()).Append('\n');
                    }
                }
                else
                {
                    dropped++;
                }
            }
        }

        var droppedTools = tools?.Select(t => t.Name).ToList() ?? [];
        var supplied = body.ToString().TrimEnd();
        if (supplied.Length == 0)
        {
            return new ContextBlock { Key = key, DroppedTools = droppedTools, DroppedContents = dropped };
        }

        var truncated = false;
        if (maxTokens is { } allowance && Estimate(supplied) > allowance)
        {
            supplied = supplied[..Math.Min(supplied.Length, allowance * 4)].TrimEnd() + "\n" + string.Format(CultureInfo.InvariantCulture, Marker, allowance);
            truncated = true;
        }

        var delimited = $"<context source=\"{Attribute(key)}\">\n{Neutralise(supplied)}\n</context>";
        return new ContextBlock { Key = key, Text = delimited, Tokens = Estimate(delimited), Truncated = truncated, DroppedTools = droppedTools, DroppedContents = dropped };
    }

    /// <summary>The block of a provider that failed, and that the run goes on without.</summary>
    /// <param name="key">The provider's key.</param>
    /// <param name="failure">Why.</param>
    /// <returns>The block.</returns>
    public static ContextBlock Failed(string key, string failure) => new() { Key = key, Failure = failure };

    /// <summary>The message the model is sent, after the history; none when the block is empty.</summary>
    /// <returns>The message.</returns>
    public ChatMessage? ToMessage() => Text is null
        ? null
        : new ChatMessage(ChatRole.User, Text).WithAgentRequestMessageSource(AgentRequestMessageSourceType.AIContextProvider, Key);

    /// <summary>The block as the journal keeps it.</summary>
    /// <returns>The recorded form.</returns>
    public JsonElement ToJson()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("format_version", FormatVersion);
            w.WriteString("key", Key);
            if (Text is null)
            {
                w.WriteNull("text");
            }
            else
            {
                w.WriteString("text", Text);
            }

            w.WriteNumber("tokens", Tokens);
            w.WriteBoolean("truncated", Truncated);
            w.WriteStartArray("dropped_tools");
            foreach (var tool in DroppedTools)
            {
                w.WriteStringValue(tool);
            }

            w.WriteEndArray();
            w.WriteNumber("dropped_contents", DroppedContents);
            if (Failure is null)
            {
                w.WriteNull("failure");
            }
            else
            {
                w.WriteString("failure", Failure);
            }

            w.WriteEndObject();
        }

        return JsonElement.Parse(buffer.WrittenSpan);
    }

    /// <summary>A block as the journal kept it.</summary>
    /// <param name="content">The recorded form.</param>
    /// <returns>The block.</returns>
    public static ContextBlock FromJson(JsonElement content)
    {
        var key = content.GetProperty("key").GetString() ?? throw new InvalidOperationException("A recorded context item has no key.");
        return new ContextBlock
        {
            Key = key,
            Text = content.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null,
            Tokens = content.TryGetProperty("tokens", out var tokens) ? tokens.GetInt32() : 0,
            Truncated = content.TryGetProperty("truncated", out var truncated) && truncated.GetBoolean(),
            DroppedTools = content.TryGetProperty("dropped_tools", out var tools) ? [.. tools.EnumerateArray().Select(t => t.GetString()!)] : [],
            DroppedContents = content.TryGetProperty("dropped_contents", out var dropped) ? dropped.GetInt32() : 0,
            Failure = content.TryGetProperty("failure", out var failure) && failure.ValueKind == JsonValueKind.String ? failure.GetString() : null,
        };
    }

    // The block's own closing tag cannot be forged by what it holds: an opening or closing context tag, in any case and with any spaces (Prism-RAG's
    // rule for its blocks, WP-9.5), loses its "<".
    private static string Neutralise(string text) => ContextTag().Replace(text, match => "&lt;" + match.Value[1..]);

    [GeneratedRegex(@"<\s*/?\s*context", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ContextTag();

    private static string Attribute(string value) => value.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal);
}
