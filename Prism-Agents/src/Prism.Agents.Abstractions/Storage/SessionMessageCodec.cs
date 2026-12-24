using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Storage;

/// <summary>The form of a session's message in the stores (design 02, section 4.3; design 07, section 2): the framework's own serialisation of a
/// <see cref="ChatMessage"/>, with every content type the runtime produces (text, reasoning, function calls and results, data and URI content,
/// usage), and one more property, <c>format_version</c>, which says which release's form it is. A reader that does not know the property
/// ignores it; this codec refuses a message of a later format rather than read it wrongly (STA-5).</summary>
public static class SessionMessageCodec
{
    /// <summary>The format this release writes.</summary>
    public const int CurrentFormatVersion = 1;

    /// <summary>The property that carries the format.</summary>
    public const string FormatVersionProperty = "format_version";

    /// <summary>Serialises a message in the current format.</summary>
    /// <param name="message">The message.</param>
    /// <returns>Its stored form.</returns>
    public static JsonElement Encode(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var node = JsonSerializer.SerializeToNode(message, AIJsonUtilities.DefaultOptions.GetTypeInfo<ChatMessage>()) as JsonObject
            ?? throw new InvalidOperationException("A message serialises to a JSON object.");
        node[FormatVersionProperty] = CurrentFormatVersion;
        using var document = JsonDocument.Parse(node.ToJsonString());
        return document.RootElement.Clone();
    }

    /// <summary>The format a stored message was written in: 1 for a message with no <c>format_version</c>, which the first release wrote.</summary>
    /// <param name="content">The stored form.</param>
    /// <returns>The format.</returns>
    public static int FormatVersionOf(JsonElement content) =>
        content.ValueKind == JsonValueKind.Object && content.TryGetProperty(FormatVersionProperty, out var version) && version.TryGetInt32(out var value)
            ? value
            : 1;

    /// <summary>Reads a stored message.</summary>
    /// <param name="content">The stored form.</param>
    /// <returns>The message.</returns>
    /// <exception cref="AgentException"><c>session.format_unsupported</c>: the message was written in a format later than this release's.</exception>
    public static ChatMessage Decode(JsonElement content)
    {
        var version = FormatVersionOf(content);
        if (version is < 1 or > CurrentFormatVersion)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.SessionFormatUnsupported,
                string.Create(CultureInfo.InvariantCulture, $"The message was written in format {version}; this release reads formats 1 to {CurrentFormatVersion}.")));
        }

        if (content.ValueKind == JsonValueKind.Object && content.TryGetProperty(FormatVersionProperty, out _))
        {
            var node = JsonObject.Create(content)!;
            node.Remove(FormatVersionProperty);
            return JsonSerializer.Deserialize(node, AIJsonUtilities.DefaultOptions.GetTypeInfo<ChatMessage>())
                ?? throw new InvalidOperationException("A stored message is empty.");
        }

        return content.Deserialize(AIJsonUtilities.DefaultOptions.GetTypeInfo<ChatMessage>()) ?? throw new InvalidOperationException("A stored message is empty.");
    }
}
