using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PrismRag.SharedKernel;
using PrismRag.Templates.Contracts;
using YamlDotNet.RepresentationModel;

namespace PrismRag.Templates.Skills;

/// <summary>A file of a skill, as uploaded or shipped.</summary>
/// <param name="Path">Its normalised path.</param>
/// <param name="Content">Its bytes.</param>
internal sealed record SkillFileContent(string Path, byte[] Content)
{
    public ContentHash Hash { get; } = ContentHash.OfBytes(Content);
}

/// <summary>A file of a skill version, with what the library records of it.</summary>
/// <param name="Path">Its path.</param>
/// <param name="Role"><c>skill</c>, <c>script</c> or <c>resource</c>.</param>
/// <param name="Hash">The SHA-256 of its content.</param>
/// <param name="SizeBytes">Its size.</param>
/// <param name="MediaType">Its media type, by its extension.</param>
/// <param name="Tokens">Its tokens, for a text file.</param>
internal sealed record SkillFileEntry(string Path, string Role, ContentHash Hash, long SizeBytes, string MediaType, int? Tokens);

/// <summary>
/// A skill version as read from its files (L06, section 5.1): the path rules, <c>SKILL.md</c> and its front matter, each
/// file's role, and the version as a hash over the paths and the content hashes, so the same folder is the same version.
/// </summary>
internal sealed partial class SkillPackage
{
    public const string SkillFile = "SKILL.md";

    public const int MaximumFiles = 200;

    public const long MaximumBytes = 20L * 1024 * 1024;

    public const long MaximumSkillFileBytes = 1024 * 1024;

    public const int MaximumPathLength = 400;

    private SkillPackage(string name, string version, IReadOnlyDictionary<string, string> frontMatter, string instructions, IReadOnlyList<SkillFileEntry> files, IReadOnlyDictionary<string, byte[]> contents)
    {
        Name = name;
        Version = version;
        FrontMatter = frontMatter;
        Instructions = instructions;
        Files = files;
        Contents = contents;
    }

    public string Name { get; }

    /// <summary>The version: the SHA-256 over each file's path and content hash, in path order, lower-case hexadecimal.</summary>
    public string Version { get; }

    public IReadOnlyDictionary<string, string> FrontMatter { get; }

    /// <summary><c>SKILL.md</c> without its front matter.</summary>
    public string Instructions { get; }

    public IReadOnlyList<SkillFileEntry> Files { get; }

    public IReadOnlyDictionary<string, byte[]> Contents { get; }

    public string Description => FrontMatter.GetValueOrDefault("description") ?? string.Empty;

    public bool HasScripts => Files.Any(file => file.Role == "script");

    public int InstructionsTokens => Tokens(Instructions);

    /// <summary>Reads a skill from its files, or says what is wrong with them.</summary>
    /// <param name="name">The skill's name; its last segment must be the front matter's name.</param>
    /// <param name="files">The files, with their paths relative to the skill's folder.</param>
    public static Result<SkillPackage> Read(string name, IReadOnlyList<SkillFileContent> files)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0 || files.Count > MaximumFiles)
        {
            return Invalid($"A skill has from 1 to {MaximumFiles} files.");
        }

        var normalised = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (Normalise(file.Path) is not { } path)
            {
                return Invalid($"'{file.Path}' is not a path a skill may have: relative, without '..', at most {MaximumPathLength} characters.");
            }

            if (!normalised.TryAdd(path, file.Content))
            {
                return Invalid($"The path '{path}' is given twice.");
            }
        }

        if (normalised.Values.Sum(content => (long)content.Length) > MaximumBytes)
        {
            return Invalid($"A skill is at most {MaximumBytes / (1024 * 1024)} MB.");
        }

        if (!normalised.TryGetValue(SkillFile, out var skill))
        {
            return Invalid("A skill has a SKILL.md at its root.");
        }

        if (skill.Length > MaximumSkillFileBytes)
        {
            return Invalid("SKILL.md is at most 1 MB.");
        }

        var (frontMatter, instructions, problem) = Parse(Encoding.UTF8.GetString(skill));
        if (problem is not null)
        {
            return Invalid(problem);
        }

        var last = name[(name.AsSpan().LastIndexOf('/') + 1)..];
        if (!frontMatter.TryGetValue("name", out var declared) || declared != last)
        {
            return Invalid($"SKILL.md names the skill '{declared}', not '{last}'.");
        }

        if (!frontMatter.TryGetValue("description", out var description) || string.IsNullOrWhiteSpace(description) || description.Length > 1024)
        {
            return Invalid("SKILL.md's front matter has a description of at most 1,024 characters.");
        }

        var entries = normalised.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair =>
        {
            var media = MediaTypeOf(pair.Key);
            int? tokens = IsText(media) ? Tokens(Encoding.UTF8.GetString(pair.Value)) : null;
            var role = pair.Key == SkillFile ? "skill" : pair.Key.StartsWith("scripts/", StringComparison.Ordinal) ? "script" : "resource";
            return new SkillFileEntry(pair.Key, role, ContentHash.OfBytes(pair.Value), pair.Value.Length, media, tokens);
        }).ToList();
        var version = new StringBuilder();
        foreach (var entry in entries)
        {
            version.Append(entry.Path).Append('\0').Append(entry.Hash.ToHex()).Append('\n');
        }

        return new SkillPackage(name, ContentHash.OfString(version.ToString()).ToHex(), frontMatter, instructions, entries, normalised);
    }

    /// <summary>
    /// The prompt within a budget (L06, section 5.3): the instructions, then each text resource they name, in order of first
    /// mention, while it fits; a resource that does not fit is named as left out. Binary files are never included.
    /// </summary>
    public SkillPrompt Prompt(int tokenBudget)
    {
        var prompt = new StringBuilder(Instructions);
        var used = InstructionsTokens;
        var included = new List<string>();
        var omitted = new List<string>();
        var mentioned = Files.Where(file => file.Role == "resource")
            .Select(file => (File: file, At: Instructions.IndexOf(file.Path, StringComparison.Ordinal)))
            .Where(entry => entry.At >= 0)
            .OrderBy(entry => entry.At).ThenBy(entry => entry.File.Path, StringComparer.Ordinal)
            .Select(entry => entry.File);
        foreach (var file in mentioned)
        {
            if (file.Tokens is not { } tokens)
            {
                omitted.Add($"resource {file.Path} was not included: it is not text");
                continue;
            }

            if (used + tokens > tokenBudget)
            {
                omitted.Add($"resource {file.Path} was not included: it did not fit");
                continue;
            }

            prompt.Append(CultureInfo.InvariantCulture, $"\n\n<resource path=\"{file.Path}\">\n{Encoding.UTF8.GetString(Contents[file.Path])}\n</resource>");
            used += tokens;
            included.Add(file.Path);
        }

        return new SkillPrompt(prompt.ToString(), Name, Version, included, omitted, InstructionsTokens > tokenBudget);
    }

    /// <summary>A path in normal form, or null when it is not one a skill may have.</summary>
    public static string? Normalise(string path)
    {
        var forward = path.Replace('\\', '/');
        if (forward.Length is 0 or > MaximumPathLength || forward[0] == '/' || forward.Split('/').Any(part => part is ".." or "." or ""))
        {
            return null;
        }

        return forward;
    }

    /// <summary>An approximate count of tokens, as the fallback tokenizer counts: a token for every four characters.</summary>
    public static int Tokens(string text) => (text.Length + 3) / 4;

    private static Error Invalid(string message) => Error.Unprocessable(SkillErrorCodes.Invalid, message);

    private static (Dictionary<string, string> FrontMatter, string Instructions, string? Problem) Parse(string text)
    {
        var front = new Dictionary<string, string>(StringComparer.Ordinal);
        var match = FrontMatterPattern().Match(text);
        if (!match.Success)
        {
            return (front, text, "SKILL.md starts with front matter between lines of three hyphens, with a name and a description.");
        }

        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(match.Groups["yaml"].Value));
            if (stream.Documents.Count > 0 && stream.Documents[0].RootNode is YamlMappingNode mapping)
            {
                foreach (var (key, value) in mapping.Children)
                {
                    if (key is YamlScalarNode { Value: { } name } && value is YamlScalarNode { Value: { } scalar })
                    {
                        front[name] = scalar;
                    }
                }
            }
        }
        catch (YamlDotNet.Core.YamlException exception)
        {
            return (front, text, $"SKILL.md's front matter is not valid YAML: {exception.Message}");
        }

        return (front, text[match.Length..], null);
    }

    private static string MediaTypeOf(string path) => Path.GetExtension(path).ToUpperInvariant() switch
    {
        ".MD" => "text/markdown",
        ".TXT" => "text/plain",
        ".JSON" => "application/json",
        ".YAML" or ".YML" => "application/yaml",
        ".CSV" => "text/csv",
        ".PY" => "text/x-python",
        ".JS" => "text/javascript",
        ".SH" => "text/x-shellscript",
        ".HTML" or ".HTM" => "text/html",
        ".XML" => "application/xml",
        ".PNG" => "image/png",
        ".JPG" or ".JPEG" => "image/jpeg",
        ".PDF" => "application/pdf",
        _ => "application/octet-stream",
    };

    private static bool IsText(string mediaType) =>
        mediaType.StartsWith("text/", StringComparison.Ordinal) || mediaType is "application/json" or "application/yaml" or "application/xml";

    [GeneratedRegex(@"\A---\r?\n(?<yaml>.*?)\r?\n---\r?\n", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex FrontMatterPattern();
}
