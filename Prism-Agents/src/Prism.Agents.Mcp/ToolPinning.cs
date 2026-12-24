using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace Prism.Agents.Mcp;

/// <summary>The pin of an MCP server's tool list (design 06, section 7): a hash of each tool's name, description and input schema, in the order of
/// the names. An operator reviews what a server offers and sets the hash as <see cref="McpServerRegistration.PinnedToolsHash"/>; when the server
/// later lists anything else, a description that now carries instructions included, its tools are withheld until the pin is renewed.</summary>
public static class ToolPinning
{
    /// <summary>The hash of a tool list: <c>sha256:</c> and 64 hexadecimal digits. An operator reads it from <see cref="McpToolProvider.ToolsHash"/>.</summary>
    internal static string Hash(IEnumerable<Tool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        var text = new StringBuilder();
        foreach (var tool in tools.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            text.Append(tool.Name).Append('\u001f').Append(tool.Description ?? string.Empty).Append('\u001f').Append(Canonical(tool.InputSchema)).Append('\u001e');
        }

        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>Whether a tool list matches a registration's pin: always, when the registration has none.</summary>
    /// <param name="server">The registration.</param>
    /// <param name="hash">The hash of the list the server gives now.</param>
    /// <returns>Whether the list may be used.</returns>
    public static bool Accepts(McpServerRegistration server, string hash)
    {
        ArgumentNullException.ThrowIfNull(server);
        return server.PinnedToolsHash is null || string.Equals(server.PinnedToolsHash, hash, StringComparison.OrdinalIgnoreCase);
    }

    // The schema with its properties in name order and no white space, so that a server that reorders an object's members keeps its pin.
    private static string Canonical(JsonElement schema)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            Write(writer, schema);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void Write(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    Write(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    Write(writer, item);
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.Undefined:
                writer.WriteNullValue();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }
}
