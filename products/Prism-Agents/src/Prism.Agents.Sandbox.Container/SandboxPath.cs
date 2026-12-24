namespace Prism.Agents.Sandbox.Container;

/// <summary>The checks of a file's name in the work folder (design 10, section 6; SBX-7): a relative path of plain segments, which cannot leave
/// the work folder; no absolute path, no empty, <c>.</c> or <c>..</c> segment, no backslash, no control character.</summary>
internal static class SandboxPath
{
    /// <summary>The longest name accepted.</summary>
    public const int MaxLength = 1024;

    /// <summary>The name, checked.</summary>
    /// <param name="name">The name, relative to the work folder, with <c>/</c> between folders.</param>
    /// <returns>The name.</returns>
    public static string Check(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxLength)
        {
            throw new ArgumentException("A file's name is a relative path in the work folder, of at most 1024 characters.", nameof(name));
        }

        if (name[0] == '/' || name.Contains('\\', StringComparison.Ordinal) || name.Any(char.IsControl))
        {
            throw new ArgumentException($"The name '{Shown(name)}' is not a relative path: it is absolute, or has a backslash or a control character.", nameof(name));
        }

        var segments = name.Split('/');
        if (segments.Any(s => s.Length == 0 || s is "." or ".." || s.Length > 255))
        {
            throw new ArgumentException($"The name '{Shown(name)}' leaves the work folder or has an empty segment.", nameof(name));
        }

        return name;
    }

    /// <summary>The folders above a name, outermost first: <c>a/b/c.txt</c> gives <c>a/</c> and <c>a/b/</c>.</summary>
    /// <param name="name">A checked name.</param>
    /// <returns>The folders.</returns>
    public static IEnumerable<string> Parents(string name)
    {
        for (var i = name.IndexOf('/', StringComparison.Ordinal); i > 0; i = name.IndexOf('/', i + 1))
        {
            yield return name[..(i + 1)];
        }
    }

    private static string Shown(string name) => new([.. name.Take(80).Select(c => char.IsControl(c) ? '?' : c)]);
}
