using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Prism.Studio.Plans;

namespace Prism.Studio.Catalogue.Skills;

/// <summary>A file given to an import, by the path it had in the folder or the archive.</summary>
/// <param name="Path">The path as given.</param>
/// <param name="Content">The bytes.</param>
public sealed record SkillUploadFile(string Path, ReadOnlyMemory<byte> Content);

/// <summary>A file of an imported version, ready to be stored.</summary>
/// <param name="Path">The path under the skill's folder.</param>
/// <param name="Role"><c>skill</c>, <c>resource</c> or <c>script</c>.</param>
/// <param name="BlobHash">The SHA-256 of its content.</param>
/// <param name="MediaType">Its media type, by its extension.</param>
/// <param name="Content">The bytes.</param>
public sealed record ImportedSkillFile(string Path, string Role, string BlobHash, string MediaType, ReadOnlyMemory<byte> Content);

/// <summary>A skill's front matter, as the Agent Skills form has it.</summary>
/// <param name="Name">The name: lower-case letters, digits and single hyphens, at most 64 characters; the skill's slug.</param>
/// <param name="Description">What it does and when to use it, at most 1,024 characters.</param>
public sealed record SkillFrontMatter(string Name, string Description)
{
    /// <summary>The licence it is under.</summary>
    public string? License { get; init; }

    /// <summary>What it needs to run, at most 500 characters.</summary>
    public string? Compatibility { get; init; }

    /// <summary>The tools it expects, as its front matter lists them.</summary>
    public string? AllowedTools { get; init; }

    /// <summary>Further properties, by name.</summary>
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }
}

/// <summary>A version as an import read it: the front matter, the files with their blobs, the list and the version it hashes to.</summary>
public sealed record ImportedSkill(SkillFrontMatter FrontMatter, IReadOnlyList<ImportedSkillFile> Files, string Version, ReadOnlyMemory<byte> List)
{
    /// <summary>Whether a file is a script, which needs a sandbox (<c>CNV-507</c>).</summary>
    public bool HasScripts => Files.Any(f => f.Role == SkillFormat.ScriptRole);

    /// <summary>The bytes of every file.</summary>
    public long SizeBytes => Files.Sum(f => (long)f.Content.Length);
}

/// <summary>Reads a skill from a folder or an archive (T8.4; STU-CAT-6): <c>SKILL.md</c> at the top, its front matter checked against the Agent Skills
/// form; paths with <c>/</c>, none that climbs, none longer than 400 characters; a limit for a file and for the skill. A folder put in an archive
/// whole is read from inside it. The files' order and the separators of the operating system that made the archive do not change the version.</summary>
public static partial class SkillImporter
{
    /// <summary>The most bytes a file may have.</summary>
    public const int MaxFileBytes = 1024 * 1024;

    /// <summary>The most bytes the <c>SKILL.md</c> may have.</summary>
    public const int MaxDocumentBytes = 256 * 1024;

    /// <summary>The most bytes a skill may have, all its files together; also the most an archive may expand to.</summary>
    public const long MaxSkillBytes = 20L * 1024 * 1024;

    /// <summary>The most files a skill may have.</summary>
    public const int MaxFiles = 1000;

    /// <summary>The longest path.</summary>
    public const int MaxPathLength = 400;

    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly HashSet<string> Fields = new(StringComparer.Ordinal) { "name", "description", "license", "compatibility", "allowed-tools", "metadata" };

    private static readonly Dictionary<string, string> MediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".md"] = "text/markdown",
        [".txt"] = "text/plain",
        [".py"] = "text/x-python",
        [".js"] = "text/javascript",
        [".mjs"] = "text/javascript",
        [".json"] = "application/json",
        [".yaml"] = "application/yaml",
        [".yml"] = "application/yaml",
        [".csv"] = "text/csv",
        [".html"] = "text/html",
        [".xml"] = "application/xml",
        [".sh"] = "text/x-shellscript",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".svg"] = "image/svg+xml",
        [".pdf"] = "application/pdf",
    };

    /// <summary>The files of an archive: a zip, a tar, or a tar compressed with gzip.</summary>
    public static Result<IReadOnlyList<SkillUploadFile>> ReadArchive(string fileName, Stream content)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(content);
        try
        {
            var lower = fileName.ToLowerInvariant();
            if (lower.EndsWith(".zip", StringComparison.Ordinal))
            {
                return Result.Success<IReadOnlyList<SkillUploadFile>>(Zip(content));
            }

            if (lower.EndsWith(".tar", StringComparison.Ordinal))
            {
                return Result.Success<IReadOnlyList<SkillUploadFile>>(Tar(content));
            }

            if (lower.EndsWith(".tar.gz", StringComparison.Ordinal) || lower.EndsWith(".tgz", StringComparison.Ordinal) || lower.EndsWith(".gz", StringComparison.Ordinal))
            {
                using var gzip = new GZipStream(content, CompressionMode.Decompress, leaveOpen: true);
                return Result.Success<IReadOnlyList<SkillUploadFile>>(Tar(gzip));
            }
        }
        catch (Exception failure) when (failure is InvalidDataException or FormatException or EndOfStreamException)
        {
            return Invalid("file", "unreadable", "The archive cannot be read: " + failure.Message);
        }
        catch (TooLargeException failure)
        {
            return TooLarge("file", failure.Message);
        }

        return Invalid("file", "unsupported", "An archive is a .zip, a .tar or a .tar.gz.");
    }

    /// <summary>Reads a version from its files.</summary>
    public static Result<ImportedSkill> Read(IReadOnlyList<SkillUploadFile> uploaded)
    {
        ArgumentNullException.ThrowIfNull(uploaded);
        var files = new List<(string Path, ReadOnlyMemory<byte> Content)>();
        foreach (var file in uploaded)
        {
            var path = file.Path.Replace('\\', '/');
            while (path.StartsWith("./", StringComparison.Ordinal))
            {
                path = path[2..];
            }

            if (path.Length == 0 || path.EndsWith('/') || Ignored(path))
            {
                continue;
            }

            if (Problem(path) is { } problem)
            {
                return Invalid("files", problem.Code, $"The path '{file.Path}' {problem.Message}.");
            }

            files.Add((path, file.Content));
        }

        // A folder archived whole: its files are read from inside it.
        if (!files.Any(f => f.Path == SkillFormat.FileName) && files.Count > 0 && files[0].Path.IndexOf('/') is > 0 and var slash)
        {
            var root = files[0].Path[..(slash + 1)];
            if (files.All(f => f.Path.StartsWith(root, StringComparison.Ordinal)) && files.Any(f => f.Path == root + SkillFormat.FileName))
            {
                files = [.. files.Select(f => (f.Path[root.Length..], f.Content))];
            }
        }

        if (files.GroupBy(f => f.Path, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            return Invalid("files", "duplicate", $"Two files have the path '{twice.Key}'.");
        }

        if (files.Count > MaxFiles)
        {
            return TooLarge("files", $"A skill has at most {MaxFiles} files.");
        }

        if (files.FirstOrDefault(f => f.Content.Length > MaxFileBytes) is { Path: not null } big)
        {
            return TooLarge("files", $"The file '{big.Path}' has more than {MaxFileBytes / 1024 / 1024} MiB.");
        }

        if (files.Sum(f => (long)f.Content.Length) > MaxSkillBytes)
        {
            return TooLarge("files", $"A skill has at most {MaxSkillBytes / 1024 / 1024} MiB.");
        }

        if (files.FirstOrDefault(f => f.Path == SkillFormat.FileName) is not { Path: not null } document)
        {
            return Invalid("files", "skill_missing", $"A skill has a {SkillFormat.FileName} at the top of its folder.");
        }

        if (document.Content.Length > MaxDocumentBytes)
        {
            return TooLarge("files", $"A {SkillFormat.FileName} has at most {MaxDocumentBytes / 1024} KiB.");
        }

        string text;
        try
        {
            text = Strict.GetString(document.Content.Span);
        }
        catch (DecoderFallbackException)
        {
            return Invalid("files", "not_text", $"The {SkillFormat.FileName} is not UTF-8 text.");
        }

        var front = ReadFrontMatter(text);
        if (front.IsFailure)
        {
            return front.Error;
        }

        var imported = files.Select(f => new ImportedSkillFile(f.Path, SkillFormat.RoleOf(f.Path), Convert.ToHexStringLower(SHA256.HashData(f.Content.Span)), MediaTypeOf(f.Path), f.Content))
            .OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
        var list = SkillFormat.VersionList(imported.Select(f => new SkillFileEntry(f.Path, f.BlobHash)));
        return new ImportedSkill(front.Value, imported, SkillFormat.VersionOf(list), list);
    }

    /// <summary>The front matter of a <c>SKILL.md</c>, checked against the Agent Skills form: a refusal names the field.</summary>
    public static Result<SkillFrontMatter> ReadFrontMatter(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length < 2 || lines[0].TrimEnd() != "---")
        {
            return Invalid("frontMatter", "missing", $"A {SkillFormat.FileName} starts with front matter between two lines of ---.");
        }

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        string? key = null;
        var literal = false;
        var closed = false;
        for (var index = 1; index < lines.Length; index++)
        {
            var line = lines[index];
            if (line.TrimEnd() == "---")
            {
                closed = true;
                break;
            }

            if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (!char.IsWhiteSpace(line[0]))
            {
                if (colon <= 0)
                {
                    return Invalid("frontMatter", "unreadable", $"The line {index + 1} of the front matter is not a field.");
                }

                key = line[..colon].Trim();
                if (!Fields.Contains(key))
                {
                    return Invalid("frontMatter." + key, "unknown", $"'{key}' is not a field of a skill's front matter: name, description, license, compatibility, allowed-tools or metadata.");
                }

                if (fields.ContainsKey(key))
                {
                    return Invalid("frontMatter." + key, "duplicate", $"The front matter has '{key}' twice.");
                }

                var value = line[(colon + 1)..].Trim();
                var block = value is "|" or ">" or "|-" or ">-";
                literal = value is "|" or "|-";
                fields[key] = block ? string.Empty : Unquote(value);
            }
            else if (key == "metadata")
            {
                if (colon <= 0)
                {
                    return Invalid("frontMatter.metadata", "unreadable", "The metadata is a map of names to values.");
                }

                metadata[line[..colon].Trim()] = Unquote(line[(colon + 1)..].Trim());
            }
            else if (key is not null)
            {
                // A value folded onto the lines after its key.
                fields[key] = fields[key].Length == 0 ? Unquote(line.Trim()) : fields[key] + (literal ? "\n" : " ") + line.Trim();
            }
        }

        if (!closed)
        {
            return Invalid("frontMatter", "unclosed", "The front matter has no closing line of ---.");
        }

        var name = fields.GetValueOrDefault("name", string.Empty);
        if (name.Length == 0)
        {
            return Invalid("frontMatter.name", "required", "The front matter names the skill.");
        }

        if (name.Length > 64 || !Name().IsMatch(name))
        {
            return Invalid("frontMatter.name", "invalid", "A skill's name has at most 64 lower-case letters, digits and single hyphens, and neither starts nor ends with a hyphen.");
        }

        var description = fields.GetValueOrDefault("description", string.Empty);
        if (description.Length == 0)
        {
            return Invalid("frontMatter.description", "required", "The front matter says what the skill does and when to use it.");
        }

        if (description.Length > 1024)
        {
            return Invalid("frontMatter.description", "invalid", "A skill's description has at most 1,024 characters.");
        }

        var compatibility = fields.GetValueOrDefault("compatibility");
        if (compatibility is { Length: > 500 })
        {
            return Invalid("frontMatter.compatibility", "invalid", "A skill's compatibility has at most 500 characters.");
        }

        if (fields.TryGetValue("metadata", out var inline) && inline.Length > 0)
        {
            return Invalid("frontMatter.metadata", "invalid", "The metadata is a map of names to values.");
        }

        return new SkillFrontMatter(name, description)
        {
            License = fields.GetValueOrDefault("license") is { Length: > 0 } license ? license : null,
            Compatibility = compatibility is { Length: > 0 } ? compatibility : null,
            AllowedTools = fields.GetValueOrDefault("allowed-tools") is { Length: > 0 } tools ? tools : null,
            Metadata = metadata.Count > 0 ? metadata : null,
        };
    }

    /// <summary>The media type of a file by its extension.</summary>
    public static string MediaTypeOf(string path) =>
        Path.GetExtension(path) is { Length: > 0 } extension && MediaTypes.TryGetValue(extension, out var type) ? type : "application/octet-stream";

    /// <summary>What is wrong with a path, or null: one that climbs out of the folder, starts at a root, has an empty segment or is too long.</summary>
    public static (string Code, string Message)? Problem(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Length > MaxPathLength)
        {
            return ("path_too_long", $"has more than {MaxPathLength} characters");
        }

        if (path.StartsWith('/') || (path.Length > 1 && path[1] == ':'))
        {
            return ("path_absolute", "starts at a root");
        }

        var segments = path.Split('/');
        if (segments.Any(s => s == ".."))
        {
            return ("path_climbs", "climbs out of the skill's folder");
        }

        if (segments.Any(s => s.Length == 0 || s == "."))
        {
            return ("path_invalid", "has an empty segment");
        }

        return path.Any(c => char.IsControl(c)) ? ("path_invalid", "holds a control character") : null;
    }

    // What operating systems add to an archive of their own accord.
    private static bool Ignored(string path) =>
        path.StartsWith("__MACOSX/", StringComparison.Ordinal) || path.Split('/')[^1] is ".DS_Store" or "Thumbs.db" or "desktop.ini";

    private static List<SkillUploadFile> Zip(Stream content)
    {
        using var archive = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
        var files = new List<SkillUploadFile>();
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                continue;
            }

            using var stream = entry.Open();
            var bytes = Bounded(stream, ref total);
            files.Add(new SkillUploadFile(entry.FullName, bytes));
        }

        return files;
    }

    private static List<SkillUploadFile> Tar(Stream content)
    {
        using var reader = new TarReader(content, leaveOpen: true);
        var files = new List<SkillUploadFile>();
        long total = 0;
        while (reader.GetNextEntry() is { } entry)
        {
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.DataStream is null)
            {
                continue;
            }

            files.Add(new SkillUploadFile(entry.Name, Bounded(entry.DataStream, ref total)));
        }

        return files;
    }

    // Reads a file of an archive no further than the limits, so that an archive that expands without end is refused without being expanded.
    private static byte[] Bounded(Stream stream, ref long total)
    {
        using var copy = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (copy.Length + read > MaxFileBytes || total > MaxSkillBytes)
            {
                throw new TooLargeException(copy.Length + read > MaxFileBytes ? $"A file of a skill has at most {MaxFileBytes / 1024 / 1024} MiB." : $"A skill has at most {MaxSkillBytes / 1024 / 1024} MiB.");
            }

            copy.Write(buffer, 0, read);
        }

        return copy.ToArray();
    }

    private static string Unquote(string value) =>
        value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')) ? value[1..^1] : value;

    private static Error Invalid(string field, string code, string message) =>
        new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, code, message)] };

    private static Error TooLarge(string field, string message) =>
        new("studio.validation", message, ErrorKind.TooLarge) { Fields = [new FieldError(field, "too_large", message)] };

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex Name();

    private sealed class TooLargeException(string message) : Exception(message);
}
