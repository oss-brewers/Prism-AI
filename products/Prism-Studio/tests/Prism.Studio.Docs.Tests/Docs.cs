using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Prism.Studio.Docs.Tests;

/// <summary>Where the documents and the product are, and what the documents hold: their files, their links and their code samples.</summary>
internal static partial class Docs
{
    /// <summary>The variable that makes <see cref="DocsBuildTests"/> write the generated parts instead of comparing them: <c>./build.ps1 docs -Fix</c> sets it.</summary>
    public const string UpdateVariable = "PRISM_STUDIO_UPDATE_DOCS";

    /// <summary>The product's folder, <c>products/Prism-Studio</c>.</summary>
    public static string ProductRoot { get; } = FindProductRoot();

    /// <summary>The documents' folder.</summary>
    public static string Root => Path.Combine(ProductRoot, "docs");

    /// <summary>The repository's root, where <c>design/</c> is.</summary>
    public static string RepositoryRoot => Path.GetFullPath(Path.Combine(ProductRoot, "..", ".."));

    /// <summary>Every Markdown file of the documents, by its path relative to <see cref="Root"/> with forward slashes.</summary>
    public static IReadOnlyList<string> Files() =>
        [.. Directory.EnumerateFiles(Root, "*.md", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Root, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    /// <summary>A document's text with LF line ends.</summary>
    public static string Read(string relative) => File.ReadAllText(Path.Combine(Root, relative)).ReplaceLineEndings("\n");

    /// <summary>The links of a Markdown text that are not inside a code block: inline links and images.</summary>
    public static IEnumerable<string> Links(string text) => LinkPattern().Matches(WithoutCode(text)).Select(m => m.Groups["target"].Value);

    /// <summary>The anchors a Markdown text offers: each heading's slug as GitHub makes it, and each explicit <c>&lt;a id&gt;</c>.</summary>
    public static IReadOnlySet<string> Anchors(string text)
    {
        var anchors = new HashSet<string>(StringComparer.Ordinal);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in WithoutCode(text).Split('\n'))
        {
            var heading = HeadingPattern().Match(line);
            if (heading.Success)
            {
                var slug = Slug(heading.Groups["text"].Value);
                var count = seen.GetValueOrDefault(slug);
                anchors.Add(count == 0 ? slug : $"{slug}-{count}");
                seen[slug] = count + 1;
            }

            foreach (Match id in IdPattern().Matches(line))
            {
                anchors.Add(id.Groups["id"].Value);
            }
        }

        return anchors;
    }

    /// <summary>A heading's anchor as GitHub writes it: lower case, punctuation but hyphens and underscores dropped, spaces as hyphens.</summary>
    public static string Slug(string heading)
    {
        var builder = new StringBuilder();
        foreach (var c in heading.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_')
            {
                builder.Append(c);
            }
            else if (c == ' ')
            {
                builder.Append('-');
            }
        }

        return builder.ToString();
    }

    /// <summary>The fenced code blocks of a text, with their language and the comment line just above the fence, if any.</summary>
    public static IEnumerable<CodeSample> Samples(string relative)
    {
        var lines = Read(relative).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var open = FencePattern().Match(lines[i]);
            if (!open.Success)
            {
                continue;
            }

            var language = open.Groups["language"].Value;
            var marker = i > 0 ? lines[i - 1].Trim() : string.Empty;
            var body = new List<string>();
            var start = i + 1;
            for (i++; i < lines.Length && lines[i].Trim() != "```"; i++)
            {
                body.Add(lines[i]);
            }

            yield return new CodeSample(relative, start, language, marker, string.Join('\n', body));
        }
    }

    /// <summary>The text without its fenced code blocks and inline code, so that a link or heading inside them is not read.</summary>
    public static string WithoutCode(string text)
    {
        var builder = new StringBuilder();
        var inFence = false;
        foreach (var line in text.Split('\n'))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inFence = !inFence;
                builder.Append('\n');
                continue;
            }

            builder.Append(inFence ? string.Empty : InlineCodePattern().Replace(line, "``")).Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>Studio's own assemblies in the test's folder, loaded: every module, plane, plug-in and host the test references.</summary>
    public static IReadOnlyList<Assembly> StudioAssemblies() =>
        [.. Directory.EnumerateFiles(AppContext.BaseDirectory, "Prism.Studio.*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .OfType<string>()
            .Where(name => !name.EndsWith(".Tests", StringComparison.Ordinal) && !name.Contains("TestSupport", StringComparison.Ordinal)
                           && !name.Contains(".Samples.", StringComparison.Ordinal) && !name.EndsWith(".Testing", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(name => Assembly.Load(new AssemblyName(name)))];

    /// <summary>The types of an assembly that load.</summary>
    public static IEnumerable<Type> TypesOf(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.OfType<Type>();
        }
    }

    private static string FindProductRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Prism.Studio.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The product's root (Prism.Studio.slnx) is not above the test's folder.");
    }

    [GeneratedRegex(@"!?\[[^\]]*\]\((?<target>[^)\s]+)(\s+""[^""]*"")?\)")]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"^#{1,6}\s+(?<text>.+?)\s*#*\s*$")]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(@"<a\s+id=""(?<id>[^""]+)""")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^\s*```(?<language>[a-z0-9+-]*)\s*$")]
    private static partial Regex FencePattern();

    [GeneratedRegex(@"`[^`]+`")]
    private static partial Regex InlineCodePattern();
}

/// <summary>A fenced code block of a document.</summary>
/// <param name="File">The document, relative to the documents' folder.</param>
/// <param name="Line">The line of its first line of code, counted from 0.</param>
/// <param name="Language">The fence's language, such as <c>csharp</c>, <c>json</c>, <c>http</c> or <c>shell</c>.</param>
/// <param name="Marker">The line above the fence: <c>&lt;!-- snippet: path --&gt;</c> ties a block to a source file it must be part of.</param>
/// <param name="Code">The code.</param>
internal sealed record CodeSample(string File, int Line, string Language, string Marker, string Code)
{
    /// <summary>Where it is, for a message.</summary>
    public override string ToString() => $"{File}:{Line}";
}
