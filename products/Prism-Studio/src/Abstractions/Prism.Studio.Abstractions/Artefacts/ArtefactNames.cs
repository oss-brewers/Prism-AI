using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Prism.Studio.Artefacts;

/// <summary>The names of artefacts (L04, section 2). A name is at most 64 characters, lower-case letters, digits and hyphens, starting with a
/// letter: what Prism-Agents allows for an agent's name and Prism AI Workflow for a workflow's. A solution's slug is at most 24 characters and a
/// design's at most 36, and a slug holds no two hyphens in a row, so a name reads back to its parts.</summary>
public static partial class ArtefactNames
{
    /// <summary>The longest name.</summary>
    public const int MaxLength = 64;

    /// <summary>The longest solution slug.</summary>
    public const int MaxSolutionSlug = 24;

    /// <summary>The longest design slug.</summary>
    public const int MaxDesignSlug = 36;

    [GeneratedRegex("^[a-z][a-z0-9]*(-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();

    [GeneratedRegex("^[a-z][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    // A pinned name ends with "-p" and 12 hexadecimal digits of the target's version. No slug may end with a segment of that form, so that a
    // name made by For or Inline is never taken for a pinned one; an inline name ends with "-" and 8 hexadecimal digits.
    [GeneratedRegex("-p[0-9a-f]{12}$", RegexOptions.CultureInvariant)]
    private static partial Regex PinnedSuffix();

    [GeneratedRegex("(^|-)p[0-9a-f]{12}$", RegexOptions.CultureInvariant)]
    private static partial Regex ReservedSegment();

    /// <summary>Whether a text is a valid slug of a solution or a design: the slug pattern, within the length, and not ending with a
    /// segment of the pinned form.</summary>
    public static bool IsValidSlug(string? slug, int maxLength) =>
        slug is { Length: > 0 } && slug.Length <= maxLength && SlugPattern().IsMatch(slug) && !ReservedSegment().IsMatch(slug);

    /// <summary>Whether a text is a valid artefact name.</summary>
    public static bool IsValidName(string? name) => name is { Length: > 0 and <= MaxLength } && NamePattern().IsMatch(name);

    /// <summary>The name of a design's artefact: <c>&lt;solution&gt;--&lt;design&gt;</c>, at most 62 characters.</summary>
    public static string For(string solution, string design)
    {
        Require(solution, MaxSolutionSlug, nameof(solution));
        Require(design, MaxDesignSlug, nameof(design));
        return $"{solution}--{design}";
    }

    /// <summary>The name of an artefact made from a node of a design (an inline agent, a team's member): the design's name and 8
    /// hexadecimal digits of the hash of the node's identifier, at most 63 characters.</summary>
    public static string Inline(string solution, string design, string nodeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        var head = For(solution, design);
        var tail = HashOfJsonString(nodeId)[..8];
        return head.Length <= 54 ? $"{head}-{tail}" : $"{head[..54]}-{tail}";
    }

    /// <summary>The name under which a delegate's or a handoff target's plan is stored again with its parent's version: the target's name,
    /// cut to 50 characters, then <c>-p</c> and 12 characters of its version, at most 64 characters.</summary>
    public static string Pinned(string name, string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        if (version.Length < 12 || !version.All(Uri.IsHexDigit) || version.Any(char.IsUpper))
        {
            throw new ArgumentException("A pinned name takes an agent's version: at least 12 lower-case hexadecimal digits.", nameof(version));
        }

        return $"{(name.Length <= 50 ? name : name[..50])}-p{version[..12]}";
    }

    /// <summary>Whether a name is a pinned one.</summary>
    public static bool IsPinned(string? name) => name is not null && PinnedSuffix().IsMatch(name);

    private static void Require(string slug, int maxLength, string parameter)
    {
        if (!IsValidSlug(slug, maxLength))
        {
            throw new ArgumentException($"'{slug}' is not a valid slug: at most {maxLength} lower-case letters, digits and single hyphens, starting with a letter.", parameter);
        }
    }

    // The SHA-256 of the identifier's canonical JSON form (L03, section 1): a JSON string with minimal escaping.
    private static string HashOfJsonString(string value)
    {
        var json = new StringBuilder("\"");
        foreach (var c in value)
        {
            json.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                _ when c < 0x20 => $"\\u{(int)c:x4}",
                _ => c.ToString(),
            });
        }

        json.Append('"');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json.ToString())));
    }
}
