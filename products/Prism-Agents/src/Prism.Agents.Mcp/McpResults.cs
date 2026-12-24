using System.Text;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Prism.Agents.Mcp;

/// <summary>What an MCP server's answer to a call becomes (design 06, sections 5 and 7): the structured content where the server gives it, the
/// text where every block is text, and the blocks as JSON otherwise. The tool pipeline then bounds, masks and delimits it like any result.</summary>
internal static class McpResults
{
    /// <summary>The longest part of a server's error message that the model is told.</summary>
    public const int MaxErrorLength = 2048;

    /// <summary>The call's result.</summary>
    public static object Of(CallToolResult result)
    {
        if (result.StructuredContent is { } structured && structured.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            return structured.Clone();
        }

        if (result.Content.All(c => c is TextContentBlock))
        {
            return string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        }

        return JsonSerializer.SerializeToElement(result.Content, McpJsonUtilities.DefaultOptions.GetTypeInfo<IList<ContentBlock>>());
    }

    /// <summary>The text of a result the server marked as an error, cut to <see cref="MaxErrorLength"/>. It is the server's, and reaches the model
    /// inside the call's data block.</summary>
    public static string ErrorText(CallToolResult result)
    {
        var text = new StringBuilder();
        foreach (var block in result.Content.OfType<TextContentBlock>())
        {
            text.Append(block.Text).Append('\n');
        }

        return Cut(text.Length == 0 ? "(no message)" : text.ToString().Trim());
    }

    /// <summary>A server's text cut to <see cref="MaxErrorLength"/>.</summary>
    public static string Cut(string text) => text.Length > MaxErrorLength ? text[..MaxErrorLength] + " [cut]" : text;
}
