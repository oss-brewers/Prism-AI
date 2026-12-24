using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Prism.Agents.Mcp;

/// <summary>The names an MCP server's tools are offered under (design 06, section 7): <c>&lt;server&gt;__&lt;tool&gt;</c>, lower case, letters,
/// digits and underscores, at most 64 characters, so that two servers cannot collide and every name is one a model can call.</summary>
internal static partial class McpToolNames
{
    private const int MaxLength = 64;

    /// <summary>Whether a server's name may be used: a lower-case letter, then up to 31 lower-case letters, digits and single underscores.</summary>
    public static bool IsServerName(string? name) => name is not null && ServerName().IsMatch(name) && !name.Contains("__", StringComparison.Ordinal) && !name.EndsWith('_');

    /// <summary>The name a server's tool is offered under.</summary>
    public static string Offered(string server, string tool)
    {
        var part = new StringBuilder(tool.Length);
        foreach (var c in tool.ToLowerInvariant())
        {
            part.Append(c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' ? c : '_');
        }

        var name = server + "__" + part;
        if (name.Length <= MaxLength && string.Equals(part.ToString(), tool, StringComparison.Ordinal))
        {
            return name;
        }

        // A name that had to change, or is too long, carries a short hash of the server's own, so that two such names do not collide.
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(tool)))[..8];
        var room = MaxLength - server.Length - 2 - 9;
        return server + "__" + (part.Length > room ? part.ToString(0, room) : part.ToString()) + "_" + hash;
    }

    [GeneratedRegex("^[a-z][a-z0-9_]{0,31}$", RegexOptions.CultureInvariant)]
    private static partial Regex ServerName();
}
