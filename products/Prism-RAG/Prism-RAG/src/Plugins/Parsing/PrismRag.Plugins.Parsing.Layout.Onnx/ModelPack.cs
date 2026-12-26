using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrismRag.Plugins.Parsing.Layout.Onnx;

/// <summary>
/// A file of a model pack: where it lies in the pack's folder, where it is downloaded from, its licence and the SHA-256 it
/// must have.
/// </summary>
public sealed record ModelFileEntry
{
    /// <summary>The path inside the pack's folder, with forward slashes.</summary>
    public required string File { get; init; }

    /// <summary>What the file is, for people.</summary>
    public required string Name { get; init; }

    /// <summary>The URL it is downloaded from, at a fixed revision.</summary>
    public required string Source { get; init; }

    /// <summary>The licence its publisher states.</summary>
    public required string Licence { get; init; }

    /// <summary>The SHA-256 of the file, in hexadecimal.</summary>
    public required string Sha256 { get; init; }
}

/// <summary>The layout detection model of a pack.</summary>
public sealed record LayoutModelSpec
{
    /// <summary>The kind of model, which fixes its input and its decoding: <c>detr</c> or <c>gfl</c>.</summary>
    public required string Kind { get; init; }

    /// <summary>The model file.</summary>
    public required ModelFileEntry Model { get; init; }

    /// <summary>Make the paper white before detection, for a model trained on rendered pages only (finding 5 of WP-0.9).</summary>
    public bool FlattenPaper { get; init; }

    /// <summary>The height of the model's input.</summary>
    public required int InputHeight { get; init; }

    /// <summary>The width of the model's input.</summary>
    public required int InputWidth { get; init; }

    /// <summary>The model's own labels, in the order of its class indices.</summary>
    public required IReadOnlyList<string> Labels { get; init; }

    /// <summary>From a label of the model to a region kind of the design (<c>title</c>, <c>text</c>, …); a label that is absent is dropped.</summary>
    public required IReadOnlyDictionary<string, string> ClassMap { get; init; }
}

/// <summary>The text detection model of a pack.</summary>
public sealed record TextDetectionSpec
{
    /// <summary>The model file.</summary>
    public required ModelFileEntry Model { get; init; }

    /// <summary>The page is shrunk until its longer side has at most this many pixels.</summary>
    public required int LimitSide { get; init; }

    /// <summary>The probability above which a pixel is in the core of a line.</summary>
    public required double Threshold { get; init; }

    /// <summary>The mean probability a core needs to be a line.</summary>
    public required double BoxThreshold { get; init; }

    /// <summary>How far a core is grown back, as a ratio of its area to its perimeter.</summary>
    public required double UnclipRatio { get; init; }
}

/// <summary>A text recognition model of a pack, with the languages it reads.</summary>
public sealed record TextRecognitionSpec
{
    /// <summary>The language codes it serves; <c>*</c> serves every language no other recogniser names.</summary>
    public required IReadOnlyList<string> Languages { get; init; }

    /// <summary>The model file.</summary>
    public required ModelFileEntry Model { get; init; }

    /// <summary>The character dictionary: a list of characters, or the model's configuration that holds it; null when the model carries it.</summary>
    public ModelFileEntry? Dictionary { get; init; }

    /// <summary>The lines recognised in one run.</summary>
    public int BatchSize { get; init; } = 8;
}

/// <summary>The table structure model of a pack.</summary>
public sealed record TableStructureSpec
{
    /// <summary>The kind of model: <c>objects</c> (rows, columns and spans as objects) or <c>sequence</c> (HTML tokens with a box per cell).</summary>
    public required string Kind { get; init; }

    /// <summary>The model file.</summary>
    public required ModelFileEntry Model { get; init; }

    /// <summary>Objects below this score are dropped.</summary>
    public double Threshold { get; init; } = 0.5;

    /// <summary>How far around a table region the image is cut, in points.</summary>
    public double Padding { get; init; } = 6;
}

/// <summary>
/// The manifest of a model pack (design document 05, section 6.3, in the form WP-0.9 proposed): the four kinds of model,
/// their input sizes, class maps, dictionaries, licences and checksums.
/// </summary>
public sealed record ModelPackManifest
{
    /// <summary>The pack the platform loads when none is named.</summary>
    public const string DefaultPack = "c-balanced";

    /// <summary>The file name of the manifest in an installed pack's folder.</summary>
    public const string FileName = "manifest.json";

    /// <summary>The region kinds a class map may name.</summary>
    public static readonly IReadOnlySet<string> RegionKinds = new HashSet<string>(StringComparer.Ordinal)
    {
        "title", "text", "list", "table", "figure", "formula", "caption", "header", "footer", "code",
    };

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The id of the pack, which is also the name of its folder.</summary>
    public required string Id { get; init; }

    /// <summary>What the pack is.</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>The layout detection model.</summary>
    public required LayoutModelSpec Layout { get; init; }

    /// <summary>The text detection model.</summary>
    public required TextDetectionSpec TextDetection { get; init; }

    /// <summary>The text recognition models.</summary>
    public required IReadOnlyList<TextRecognitionSpec> TextRecognition { get; init; }

    /// <summary>The table structure model.</summary>
    public required TableStructureSpec TableStructure { get; init; }

    /// <summary>The ids of the packs whose manifests come with the plugin.</summary>
    public static IReadOnlyList<string> BuiltIn { get; } =
    [
        .. typeof(ModelPackManifest).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
            .Select(name => name[ResourcePrefix.Length..^".json".Length])
            .Order(StringComparer.Ordinal),
    ];

    private static string ResourcePrefix => typeof(ModelPackManifest).Namespace + ".packs.";

    /// <summary>Every file of the pack.</summary>
    public IEnumerable<ModelFileEntry> Files()
    {
        yield return Layout.Model;
        yield return TextDetection.Model;
        foreach (var recognition in TextRecognition)
        {
            yield return recognition.Model;
            if (recognition.Dictionary is not null)
            {
                yield return recognition.Dictionary;
            }
        }

        yield return TableStructure.Model;
    }

    /// <summary>The manifest of a pack that comes with the plugin.</summary>
    /// <exception cref="ModelPackException">No such pack comes with the plugin.</exception>
    public static ModelPackManifest OfBuiltIn(string pack)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pack);
        using var stream = typeof(ModelPackManifest).Assembly.GetManifestResourceStream(ResourcePrefix + pack + ".json")
            ?? throw new ModelPackException($"No pack '{pack}' comes with the plugin; it knows {string.Join(", ", BuiltIn)}.");
        return Read(stream);
    }

    /// <summary>Reads and checks a manifest.</summary>
    /// <exception cref="ModelPackException">It is not a manifest, or breaks one of the rules of <see cref="Problems"/>.</exception>
    public static ModelPackManifest Read(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);
        ModelPackManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ModelPackManifest>(json, _json);
        }
        catch (JsonException exception)
        {
            throw new ModelPackException($"The manifest cannot be read: {exception.Message}", exception);
        }

        if (manifest is null)
        {
            throw new ModelPackException("The manifest is empty.");
        }

        var problems = manifest.Problems();
        return problems.Count == 0 ? manifest : throw new ModelPackException($"The manifest of '{manifest.Id}' is not valid: {string.Join(" ", problems)}");
    }

    /// <summary>Writes the manifest as JSON.</summary>
    public void Write(Stream json) => JsonSerializer.Serialize(json, this, _json);

    /// <summary>
    /// What is wrong with the manifest: every file needs a relative path inside the pack, a source, a licence and a SHA-256
    /// of 64 hexadecimal digits; the kinds must be known; the class map must name region kinds; and one recogniser must
    /// serve <c>*</c>.
    /// </summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(Id) || Id.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.')) || Id.StartsWith('.', StringComparison.Ordinal))
        {
            problems.Add($"The id '{Id}' must be letters, digits, '-', '_' and '.'.");
        }

        foreach (var file in Files())
        {
            if (string.IsNullOrWhiteSpace(file.File) || file.File.StartsWith('/', StringComparison.Ordinal) || file.File.Contains('\\', StringComparison.Ordinal) || file.File.Split('/').Any(part => part is "" or "." or ".."))
            {
                problems.Add($"The file '{file.File}' must be a relative path inside the pack, with forward slashes.");
            }

            if (string.IsNullOrWhiteSpace(file.Licence))
            {
                problems.Add($"The file '{file.File}' names no licence.");
            }

            if (!Uri.TryCreate(file.Source, UriKind.Absolute, out var source) || source.Scheme != Uri.UriSchemeHttps)
            {
                problems.Add($"The file '{file.File}' names no https source.");
            }

            if (file.Sha256 is not { Length: 64 } || !file.Sha256.All(char.IsAsciiHexDigit))
            {
                problems.Add($"The file '{file.File}' has no SHA-256 of 64 hexadecimal digits.");
            }
        }

        if (Layout.Kind is not ("detr" or "gfl"))
        {
            problems.Add($"The layout model's kind '{Layout.Kind}' is not detr or gfl.");
        }

        if (TableStructure.Kind is not ("objects" or "sequence"))
        {
            problems.Add($"The table model's kind '{TableStructure.Kind}' is not objects or sequence.");
        }

        foreach (var (label, kind) in Layout.ClassMap)
        {
            if (!RegionKinds.Contains(kind))
            {
                problems.Add($"The label '{label}' maps to '{kind}', which is not a region kind.");
            }
        }

        if (!TextRecognition.Any(recognition => recognition.Languages.Contains("*")))
        {
            problems.Add("No recogniser serves '*', the languages no other names.");
        }

        return problems;
    }

    /// <summary>The recogniser for a language: the one that names it, or the one that serves <c>*</c>.</summary>
    public TextRecognitionSpec RecognitionFor(string? language)
    {
        var code = language?.Split('-', '_')[0].ToLowerInvariantSafe();
        return TextRecognition.FirstOrDefault(recognition => code is not null && recognition.Languages.Contains(code))
            ?? TextRecognition.First(recognition => recognition.Languages.Contains("*"));
    }
}

/// <summary>A pack that cannot be used: its manifest is wrong, or a file is missing or not what the manifest says.</summary>
public sealed class ModelPackException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ModelPackException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public ModelPackException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public ModelPackException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The state of a file of an installed pack.</summary>
public enum ModelFileState
{
    /// <summary>It is there and has the checksum of the manifest.</summary>
    Verified = 0,

    /// <summary>It is not there.</summary>
    Missing = 1,

    /// <summary>It is there with another checksum.</summary>
    ChecksumMismatch = 2,
}

/// <summary>What a check of an installed pack found.</summary>
/// <param name="Manifest">The manifest.</param>
/// <param name="Directory">The pack's folder.</param>
/// <param name="Files">Each file with its state.</param>
public sealed record ModelPackVerification(ModelPackManifest Manifest, string Directory, IReadOnlyList<(ModelFileEntry File, ModelFileState State)> Files)
{
    /// <summary>True when every file is there with its checksum.</summary>
    public bool IsComplete => Files.All(file => file.State == ModelFileState.Verified);
}

/// <summary>
/// Reads installed packs (design document 05, section 6.3): a pack lies in <c>{models}/{pack}/</c>, with its manifest as
/// <c>manifest.json</c> beside its files; a pack that comes with the plugin may lack the manifest. Loading checks every
/// file's checksum, so that a damaged or replaced model is never run.
/// </summary>
public static class ModelPackLoader
{
    /// <summary>The folder of a pack under a models folder.</summary>
    public static string DirectoryOf(string modelsDirectory, string pack) => Path.Combine(modelsDirectory, pack);

    /// <summary>The manifest of a pack in a models folder: its own, or the built-in one of that id.</summary>
    /// <exception cref="ModelPackException">The pack has no manifest and none comes with the plugin, or its manifest is not valid.</exception>
    public static ModelPackManifest ManifestOf(string modelsDirectory, string pack)
    {
        var path = Path.Combine(DirectoryOf(modelsDirectory, pack), ModelPackManifest.FileName);
        if (!File.Exists(path))
        {
            return ModelPackManifest.OfBuiltIn(pack);
        }

        using var stream = File.OpenRead(path);
        var manifest = ModelPackManifest.Read(stream);
        return manifest.Id == pack ? manifest : throw new ModelPackException($"The manifest in the folder '{pack}' is that of '{manifest.Id}'.");
    }

    /// <summary>Checks every file of a pack against its manifest.</summary>
    public static async Task<ModelPackVerification> VerifyAsync(string modelsDirectory, string pack, CancellationToken cancellationToken)
    {
        var manifest = ManifestOf(modelsDirectory, pack);
        var directory = DirectoryOf(modelsDirectory, pack);
        var files = new List<(ModelFileEntry, ModelFileState)>();
        foreach (var file in manifest.Files())
        {
            files.Add((file, await StateOfAsync(PathOf(directory, file), file.Sha256, cancellationToken).ConfigureAwait(false)));
        }

        return new ModelPackVerification(manifest, directory, files);
    }

    /// <summary>Loads a pack for use: its manifest, with every file there and verified.</summary>
    /// <exception cref="ModelPackException">A file is missing or has another checksum; the message names it and how to install the pack.</exception>
    public static async Task<(ModelPackManifest Manifest, string Directory)> LoadAsync(string modelsDirectory, string pack, CancellationToken cancellationToken)
    {
        var verification = await VerifyAsync(modelsDirectory, pack, cancellationToken).ConfigureAwait(false);
        if (verification.Files.FirstOrDefault(file => file.State != ModelFileState.Verified) is { File: { } failing, State: var state })
        {
            var problem = state == ModelFileState.Missing ? "is missing" : "does not have the checksum of the manifest";
            throw new ModelPackException($"The model pack '{pack}' in '{verification.Directory}' cannot be used: the file '{failing.File}' {problem}. Install the pack with 'prism-rag admin models install {pack}'.");
        }

        return (verification.Manifest, verification.Directory);
    }

    /// <summary>The full path of a file of a pack.</summary>
    public static string PathOf(string packDirectory, ModelFileEntry file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return Path.Combine(packDirectory, file.File.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>Whether a file is there with the checksum.</summary>
    public static async Task<ModelFileState> StateOfAsync(string path, string sha256, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return ModelFileState.Missing;
        }

        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        await using (stream.ConfigureAwait(false))
        {
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
            return string.Equals(hash, sha256, StringComparison.OrdinalIgnoreCase) ? ModelFileState.Verified : ModelFileState.ChecksumMismatch;
        }
    }
}

internal static class StringExtensions
{
    // Language codes are compared in lower case, as the manifests write them.
#pragma warning disable CA1308 // Language codes are lower case by convention.
    public static string ToLowerInvariantSafe(this string value) => value.ToLowerInvariant();
#pragma warning restore CA1308
}
