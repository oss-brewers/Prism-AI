using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Prism.Studio.Catalogue;

namespace Prism.Studio.Design.Packages;

/// <summary>What a package needs of the deployment and the workspace it is imported into (design 04, section 10): what an import checks, and maps
/// where the target names a thing otherwise.</summary>
public sealed record PackageRequirements
{
    /// <summary>The capabilities its node types and designs need, such as <c>context</c> or <c>sandbox</c>.</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>The model targets its designs name, such as <c>default:chat</c> or <c>route:support</c>, which a mapping may replace.</summary>
    public IReadOnlyList<string> Models { get; init; } = [];

    /// <summary>The kinds of tool source its tools need.</summary>
    public IReadOnlyList<string> ToolSources { get; init; } = [];

    /// <summary>The guardrails its guardrail choices need.</summary>
    public IReadOnlyList<string> Guardrails { get; init; } = [];

    /// <summary>The names of the credentials and secrets its designs and catalogue items read, which a mapping may replace. Never a value.</summary>
    public IReadOnlyList<string> Credentials { get; init; } = [];

    /// <summary>The context bindings its context designs name, which a mapping may replace.</summary>
    public IReadOnlyList<string> ContextBindings { get; init; } = [];
}

/// <summary>A design in a package: its identity, its notes and where its document is.</summary>
/// <param name="Slug">Its slug.</param>
/// <param name="Kind"><c>agent</c>, <c>team</c>, <c>flow</c> or <c>context</c>.</param>
/// <param name="Name">Its name.</param>
/// <param name="Document">The path of its document in the archive.</param>
/// <param name="DocumentHash">The document's hash, as Studio computes it.</param>
public sealed record PackageDesign(string Slug, string Kind, string Name, string Document, string DocumentHash)
{
    /// <summary>Its notes: the description people gave it.</summary>
    public string? Notes { get; init; }
}

/// <summary>A solution in a package.</summary>
/// <param name="Slug">Its slug.</param>
/// <param name="Name">Its name.</param>
/// <param name="Designs">Its designs.</param>
public sealed record PackageSolution(string Slug, string Name, IReadOnlyList<PackageDesign> Designs)
{
    /// <summary>What it is for.</summary>
    public string? Description { get; init; }
}

/// <summary>A catalogue item in a package, and where its definition and files are.</summary>
/// <param name="Kind">Its kind.</param>
/// <param name="Slug">Its slug.</param>
/// <param name="Definition">The path of its definition.</param>
public sealed record PackageCatalogueEntry(string Kind, string Slug, string Definition)
{
    /// <summary>The paths of its files in the archive, by their path under the item.</summary>
    public IReadOnlyDictionary<string, string> Files { get; init; } = new Dictionary<string, string>();

    /// <summary>The credentials and secrets it reads, by name.</summary>
    public IReadOnlyList<string> Credentials { get; init; } = [];

    /// <summary>A tool's source kind.</summary>
    public string? ToolSource { get; init; }

    /// <summary>A guardrail choice's guardrail.</summary>
    public string? Guardrail { get; init; }
}

/// <summary>The manifest of a package, <c>manifest.json</c> at the archive's top.</summary>
public sealed record PackageManifest
{
    /// <summary>The format and its version.</summary>
    public string Format { get; init; } = PackageArchive.Format;

    /// <summary><c>solution</c>, or <c>workspace</c> for a workspace's whole package.</summary>
    public string Kind { get; init; } = "solution";

    /// <summary>The version of Studio that wrote it.</summary>
    public string StudioVersion { get; init; } = PackageArchive.StudioVersion;

    /// <summary>When it was written.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>What it needs.</summary>
    public PackageRequirements Requires { get; init; } = new();

    /// <summary>Its solutions: one for a solution's package.</summary>
    public IReadOnlyList<PackageSolution> Solutions { get; init; } = [];

    /// <summary>The catalogue items its designs use (all of a workspace's, for a workspace's package).</summary>
    public IReadOnlyList<PackageCatalogueEntry> Catalogue { get; init; } = [];

    /// <summary>The path of the workspace's settings, for a workspace's package.</summary>
    public string? Settings { get; init; }

    /// <summary>How the gallery shows the package as a template (T12.2); absent from an export, whose solution's slug and first design serve.</summary>
    public PackageGallery? Gallery { get; init; }
}

/// <summary>How the gallery shows a solution package as a template (T12.2).</summary>
public sealed record PackageGallery
{
    /// <summary>The template's identifier; the solution's slug when absent.</summary>
    public string? Id { get; init; }

    /// <summary>The gallery's group for it.</summary>
    public string? Category { get; init; }

    /// <summary>The slug of the design the gallery shows, whose kind and document a card and an empty design's start take; the first when absent.</summary>
    public string? Entry { get; init; }
}

/// <summary>A package read back: its manifest, the designs' documents and the catalogue items, by the paths the manifest names.</summary>
/// <param name="Manifest">The manifest.</param>
/// <param name="Entries">Every file of the archive by its path.</param>
public sealed record PackageContent(PackageManifest Manifest, IReadOnlyDictionary<string, byte[]> Entries)
{
    /// <summary>A JSON file of the archive.</summary>
    public JsonElement Json(string path) => Entries.TryGetValue(path, out var bytes) ? JsonElement.Parse(bytes) : throw new InvalidDataException($"The package has no file '{path}'.");

    /// <summary>The catalogue items, as the catalogue reads them back.</summary>
    public IReadOnlyList<CataloguePackageItem> CatalogueItems() =>
        [.. Manifest.Catalogue.Select(e => new CataloguePackageItem(e.Kind, e.Slug, Json(e.Definition))
        {
            Files = [.. e.Files.Select(f => new CataloguePackageFile(f.Key, Entries.TryGetValue(f.Value, out var content) ? content : throw new InvalidDataException($"The package has no file '{f.Value}'.")))],
            Credentials = e.Credentials,
            ToolSource = e.ToolSource,
            Guardrail = e.Guardrail,
        })];
}

/// <summary>The archive of a solution package (T12.1; design 04, section 10): a ZIP file with <c>manifest.json</c>, each design's document under
/// <c>solutions/&lt;solution&gt;/designs/&lt;design&gt;.json</c>, each catalogue item's definition under <c>catalogue/&lt;kind&gt;/&lt;slug&gt;.json</c> and its
/// files beside it, and a workspace's settings in <c>settings.json</c>. It never holds a secret's value, a credential or a key: the definitions name
/// them. Entries are written in a fixed order with a fixed time, so that the same content gives the same bytes.</summary>
public static class PackageArchive
{
    /// <summary>The format's name and version.</summary>
    public const string Format = "prism.studio/solution-package/1";

    /// <summary>The largest package an import reads.</summary>
    public const int MaxBytes = 32 * 1024 * 1024;

    /// <summary>The media type of a package.</summary>
    public const string MediaType = "application/zip";

    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The version of Studio, as its assemblies carry it.</summary>
    public static string StudioVersion { get; } =
        typeof(PackageArchive).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    /// <summary>Writes an archive: the manifest and the files.</summary>
    public static byte[] Write(PackageManifest manifest, IReadOnlyDictionary<string, byte[]> files)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(files);
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(archive, "manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
            foreach (var (path, content) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                Add(archive, path, content);
            }
        }

        return memory.ToArray();
    }

    /// <summary>Reads an archive; null with the reason when it is not a package of this format.</summary>
    public static (PackageContent? Content, string? Problem) Read(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length > MaxBytes)
        {
            return (null, $"A package is at most {MaxBytes / 1024 / 1024} MB.");
        }

        try
        {
            using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            long total = 0;
            foreach (var entry in archive.Entries.Where(e => !e.FullName.EndsWith('/')))
            {
                if (entry.FullName.Contains("..", StringComparison.Ordinal) || entry.FullName.StartsWith('/') || entry.FullName.Contains('\\', StringComparison.Ordinal))
                {
                    return (null, $"The package has a path that climbs out of it: '{entry.FullName}'.");
                }

                total += entry.Length;
                if (total > MaxBytes * 4L)
                {
                    return (null, "The package unpacks to more than Studio reads.");
                }

                using var stream = entry.Open();
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                entries[entry.FullName] = copy.ToArray();
            }

            if (!entries.TryGetValue("manifest.json", out var manifestBytes))
            {
                return (null, "The file is not a solution package: it has no manifest.json.");
            }

            var manifest = JsonSerializer.Deserialize<PackageManifest>(manifestBytes, Json);
            if (manifest is null || manifest.Format != Format)
            {
                return (null, $"The package's format is '{manifest?.Format}'; this Studio reads '{Format}'.");
            }

            return (new PackageContent(manifest, entries), null);
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException or IOException)
        {
            return (null, $"The file is not a solution package: {exception.Message}");
        }
    }

    private static void Add(ZipArchive archive, string path, byte[] content)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        entry.LastWriteTime = Epoch;
        using var stream = entry.Open();
        stream.Write(content);
    }

    /// <summary>The UTF-8 bytes of a text.</summary>
    internal static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
}
