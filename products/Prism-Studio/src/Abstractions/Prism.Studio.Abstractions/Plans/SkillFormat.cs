using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Prism.Studio.Plans;

/// <summary>A file of a skill's version: its path under the skill's folder and the hash of its blob.</summary>
/// <param name="Path">The path, with <c>/</c> between folders.</param>
/// <param name="BlobHash">The SHA-256 of its content, in lower-case hexadecimal.</param>
public sealed record SkillFileEntry(string Path, string BlobHash);

/// <summary>What the catalogue and the runtime agree on about a skill's version (T8.4; L02, section 5; L05, section 8). A version is the SHA-256 of
/// its list: one line <c>&lt;blob hash&gt;  &lt;path&gt;</c> for each file, sorted by path in ordinal order. The list is itself stored as a blob,
/// whose hash is therefore the version, so that the runtime reads a pinned version through the artefact reader's blob interface alone. A file's
/// role follows from its path: <see cref="FileName"/> at the top is the skill, a file in a language a sandbox runs is a script, anything else a
/// resource.</summary>
public static class SkillFormat
{
    /// <summary>The file that holds a skill's front matter and instructions.</summary>
    public const string FileName = "SKILL.md";

    /// <summary>The role of the skill's <see cref="FileName"/>.</summary>
    public const string SkillRole = "skill";

    /// <summary>The role of a file the agent may read.</summary>
    public const string ResourceRole = "resource";

    /// <summary>The role of a file the agent may run in its sandbox.</summary>
    public const string ScriptRole = "script";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly Dictionary<string, string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        [".py"] = "python",
        [".js"] = "javascript",
        [".mjs"] = "javascript",
    };

    /// <summary>The extensions of scripts, each with the language a sandbox runs it in.</summary>
    public static IReadOnlyDictionary<string, string> ScriptLanguages => Languages;

    /// <summary>The language of a script by its extension, or null when the file is not a script.</summary>
    public static string? ScriptLanguageOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var dot = path.LastIndexOf('.');
        return dot > path.LastIndexOf('/') && Languages.TryGetValue(path[dot..], out var language) ? language : null;
    }

    /// <summary>The role of a file by its path: <c>skill</c>, <c>script</c> or <c>resource</c>.</summary>
    public static string RoleOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return string.Equals(path, FileName, StringComparison.Ordinal) ? SkillRole : ScriptLanguageOf(path) is not null ? ScriptRole : ResourceRole;
    }

    /// <summary>The list of a version, as UTF-8: the files sorted by path, one line each.</summary>
    /// <exception cref="ArgumentException">Two files have one path, or a path holds a line break.</exception>
    public static byte[] VersionList(IEnumerable<SkillFileEntry> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var text = new StringBuilder();
        string? previous = null;
        foreach (var file in files.OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            if (file.Path == previous)
            {
                throw new ArgumentException($"Two files have the path '{file.Path}'.", nameof(files));
            }

            if (file.Path.Contains('\n', StringComparison.Ordinal) || file.Path.Contains('\r', StringComparison.Ordinal))
            {
                throw new ArgumentException("A path holds no line break.", nameof(files));
            }

            text.Append(file.BlobHash).Append("  ").Append(file.Path).Append('\n');
            previous = file.Path;
        }

        return Utf8.GetBytes(text.ToString());
    }

    /// <summary>The version of a list: the SHA-256 of its bytes.</summary>
    public static string VersionOf(ReadOnlySpan<byte> list) => Convert.ToHexStringLower(SHA256.HashData(list));

    /// <summary>The version of a set of files.</summary>
    public static string VersionOf(IEnumerable<SkillFileEntry> files) => VersionOf(VersionList(files));

    /// <summary>Reads a version's list.</summary>
    /// <exception cref="FormatException">A line is not a hash and a path.</exception>
    public static IReadOnlyList<SkillFileEntry> ReadVersionList(ReadOnlySpan<byte> list)
    {
        var files = new List<SkillFileEntry>();
        foreach (var line in Utf8.GetString(list).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length < 67 || line[64] != ' ' || line[65] != ' ' || !line.AsSpan(0, 64).ContainsOnlyHex())
            {
                throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"The line {files.Count + 1} of a skill's list is not a hash and a path."));
            }

            files.Add(new SkillFileEntry(line[66..], line[..64]));
        }

        return files;
    }

    /// <summary>The instructions of a <see cref="FileName"/>: the text after its front matter, or all of it when it has none.</summary>
    public static string Body(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var normalised = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!normalised.StartsWith("---\n", StringComparison.Ordinal))
        {
            return normalised;
        }

        var end = normalised.IndexOf("\n---", 3, StringComparison.Ordinal);
        if (end < 0)
        {
            return normalised;
        }

        var after = normalised.IndexOf('\n', end + 4);
        return after < 0 ? string.Empty : normalised[(after + 1)..];
    }
}

/// <summary>Helpers of <see cref="SkillFormat"/>.</summary>
internal static class SkillFormatSpans
{
    public static bool ContainsOnlyHex(this ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }
}
