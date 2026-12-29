using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Prism.Studio.Canvas;
using Prism.Studio.Design.Packages;
using Prism.Studio.Extensions;

namespace Prism.Studio.Design.Gallery;

/// <summary>The gallery's settings (T12.2): the files of templates an operator adds, <c>Prism:Studio:Gallery:Files</c>, each a solution package or a
/// folder of them (<c>*.zip</c>).</summary>
public sealed class GalleryOptions
{
    /// <summary>The configuration's section.</summary>
    public const string Section = "Prism:Studio:Gallery";

    /// <summary>The paths of packages, or of folders of packages.</summary>
    public IList<string> Files { get; } = [];
}

/// <summary>Templates made from solution packages: what a template is to the gallery, read from its archive.</summary>
public static class TemplatePackages
{
    /// <summary>The longest identifier of a template.</summary>
    public const int MaxId = 48;

    /// <summary>A template of a package's bytes: its identifier is the manifest's gallery identifier, or the solution's slug; its name and description
    /// are the solution's; it requires the capabilities the manifest names. Null with the reason when the bytes are not a solution's package.</summary>
    public static (SolutionTemplate? Template, string? Problem) From(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var (content, problem) = PackageArchive.Read(bytes);
        if (content is null)
        {
            return (null, problem);
        }

        var manifest = content.Manifest;
        if (manifest.Kind != "solution" || manifest.Solutions is not [var solution] || solution.Designs.Count == 0)
        {
            return (null, "A template is the package of one solution with at least one design.");
        }

        var id = manifest.Gallery?.Id ?? solution.Slug;
        if (!Designs.Slugs.IsValid(id, MaxId))
        {
            return (null, $"A template's identifier is lower case words joined by single hyphens, at most {MaxId} characters: '{id}' is not.");
        }

        return (new SolutionTemplate(id, solution.Name, solution.Description ?? string.Empty)
        {
            Requires = manifest.Requires.Capabilities,
            Category = manifest.Gallery?.Category ?? "general",
            OpenPackage = () => new MemoryStream(bytes, writable: false),
        }, null);
    }

    /// <summary>The bytes of a template's package.</summary>
    public static byte[] Bytes(SolutionTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        using var stream = template.OpenPackage();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}

/// <summary>Studio's own templates (STU-SOL-2): six solution packages embedded in this library, each a folder under <c>Gallery/Templates</c> with its
/// manifest and its designs' documents, written into an archive once. The designs' hashes are computed here, so that a document is changed in one
/// place. An agent with tools and no knowledge; a team under a supervisor; a question-answering assistant over documents; a GraphRAG research
/// assistant; a corrective RAG assistant; a document-extraction context layer. The last four require the capability <c>context</c>.</summary>
public sealed class BuiltInTemplates : ISolutionTemplateSource
{
    private const string Prefix = "gallery/";

    private static readonly Lazy<IReadOnlyList<SolutionTemplate>> All = new(Load);

    /// <summary>The one instance.</summary>
    public static BuiltInTemplates Instance { get; } = new();

    /// <inheritdoc />
    public IReadOnlyList<SolutionTemplate> Templates => All.Value;

    private static List<SolutionTemplate> Load()
    {
        var assembly = typeof(BuiltInTemplates).Assembly;
        var folders = assembly.GetManifestResourceNames()
            .Select(name => (Resource: name, Path: name.Replace('\\', '/')))
            .Where(r => r.Path.StartsWith(Prefix, StringComparison.Ordinal))
            .GroupBy(r => r.Path[Prefix.Length..].Split('/')[0], StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal);
        var templates = new List<SolutionTemplate>();
        foreach (var folder in folders)
        {
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var (resource, path) in folder)
            {
                using var stream = assembly.GetManifestResourceStream(resource)!;
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                files[path[(Prefix.Length + folder.Key.Length + 1)..]] = copy.ToArray();
            }

            var manifest = JsonSerializer.Deserialize<PackageManifest>(files["manifest.json"], PackageArchive.Json)
                           ?? throw new InvalidOperationException($"The built-in template '{folder.Key}' has no manifest.");
            files.Remove("manifest.json");
            manifest = manifest with
            {
                CreatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
                Solutions = [.. manifest.Solutions.Select(s => s with
                {
                    Designs = [.. s.Designs.Select(d => d with { DocumentHash = CanvasWriter.Hash(JsonNode.Parse(files[d.Document])!) })],
                })],
            };
            var (template, problem) = TemplatePackages.From(PackageArchive.Write(manifest, files));
            templates.Add(template ?? throw new InvalidOperationException($"The built-in template '{folder.Key}' is not a package: {problem}"));
        }

        return templates;
    }
}

/// <summary>The templates an operator adds as files (STU-EXT-3), read once at first use from <see cref="GalleryOptions.Files"/>. A file that is not a
/// solution's package is left out and logged.</summary>
public sealed partial class FileTemplates(GalleryOptions options, ILogger<FileTemplates> logger) : ISolutionTemplateSource
{
    private readonly Lazy<IReadOnlyList<SolutionTemplate>> _templates = new(() => Load(options, logger));

    /// <inheritdoc />
    public IReadOnlyList<SolutionTemplate> Templates => _templates.Value;

    private static List<SolutionTemplate> Load(GalleryOptions options, ILogger logger)
    {
        var templates = new List<SolutionTemplate>();
        foreach (var path in options.Files)
        {
            IEnumerable<string> files = Directory.Exists(path) ? Directory.EnumerateFiles(path, "*.zip").Order(StringComparer.Ordinal) : [path];
            foreach (var file in files)
            {
                if (!File.Exists(file))
                {
                    Unreadable(logger, file, "there is no such file");
                    continue;
                }

                var (template, problem) = TemplatePackages.From(File.ReadAllBytes(file));
                if (template is null)
                {
                    Unreadable(logger, file, problem!);
                    continue;
                }

                templates.Add(template);
            }
        }

        return templates;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The gallery leaves out the template file {File}: {Problem}.")]
    private static partial void Unreadable(ILogger logger, string file, string problem);
}
