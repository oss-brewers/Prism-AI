using System.Text.Json;
using LayoutSpike.Models;

namespace LayoutSpike;

/// <summary>
/// The manifest of a model pack, as design document 05, section 6.3 describes it: four kinds of model, their
/// input sizes, class maps, licences and checksums. This is the form the prototype proposes.
/// </summary>
public sealed record PackManifest
{
    public required string Id { get; init; }

    public required string Description { get; init; }

    public required LayoutSpec Layout { get; init; }

    public required DetectionSpec TextDetection { get; init; }

    public required List<RecognitionSpec> TextRecognition { get; init; }

    public required TableSpec TableStructure { get; init; }

    public IEnumerable<ModelFile> Files()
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

    public static PackManifest Load(string path) =>
        JsonSerializer.Deserialize<PackManifest>(File.ReadAllText(path), Golden.TruthJson.Options) ?? throw new InvalidDataException($"{path} is empty.");
}

/// <summary>A file of the pack: where it is under the models folder, where it came from, and what it must hash to.</summary>
public sealed record ModelFile
{
    public required string File { get; init; }

    public required string Name { get; init; }

    public required string Source { get; init; }

    public required string Licence { get; init; }

    public required string Sha256 { get; init; }
}

public sealed record LayoutSpec
{
    /// <summary>"detr": post-processing inside the graph. "gfl": four scales of scores and distance distributions.</summary>
    public required string Kind { get; init; }

    public required ModelFile Model { get; init; }

    public required int InputHeight { get; init; }

    public required int InputWidth { get; init; }

    /// <summary>Make the paper white before detection. For models trained on rendered pages only, which take the grain of a scan for a picture.</summary>
    public bool FlattenPaper { get; init; }

    /// <summary>The model's own labels, in the order of its class indices.</summary>
    public required List<string> Labels { get; init; }

    /// <summary>From the model's label to the class of the design. A label that is absent is dropped.</summary>
    public required Dictionary<string, string> ClassMap { get; init; }
}

public sealed record DetectionSpec
{
    public required ModelFile Model { get; init; }

    /// <summary>The page is shrunk until its longer side is at most this many pixels.</summary>
    public required int LimitSide { get; init; }

    public required double Threshold { get; init; }

    public required double BoxThreshold { get; init; }

    public required double UnclipRatio { get; init; }
}

public sealed record RecognitionSpec
{
    /// <summary>Language codes this recogniser serves; "*" serves every language no other entry names.</summary>
    public required List<string> Languages { get; init; }

    public required ModelFile Model { get; init; }

    /// <summary>The character dictionary, or nothing when the model file carries it.</summary>
    public ModelFile? Dictionary { get; init; }

    public int BatchSize { get; init; } = 8;
}

public sealed record TableSpec
{
    /// <summary>"objects": rows and columns as detected objects. "sequence": HTML tokens with a box per cell.</summary>
    public required string Kind { get; init; }

    public required ModelFile Model { get; init; }

    public double Threshold { get; init; } = 0.5;

    /// <summary>How far around the table region the image is cut, in points.</summary>
    public double Padding { get; init; } = 6;
}

/// <summary>The loaded models of a pack.</summary>
public sealed class Pack : IDisposable
{
    private readonly Dictionary<string, CtcTextRecognizer> _recognisers = new(StringComparer.Ordinal);
    private readonly string _root;
    private readonly int _threads;

    public Pack(PackManifest manifest, string modelsRoot, int threads)
    {
        Manifest = manifest;
        _root = modelsRoot;
        _threads = threads;
        var layout = manifest.Layout;
        Layout = layout.Kind switch
        {
            "detr" => new DetrLayoutModel(PathOf(layout.Model), threads, layout.InputHeight, layout.Labels.Select((label, index) => (label, index)).ToDictionary(item => item.index, item => item.label)),
            "gfl" => new GflLayoutModel(PathOf(layout.Model), threads, layout.InputHeight, layout.InputWidth, layout.Labels),
            _ => throw new InvalidDataException($"Unknown layout model kind '{layout.Kind}'."),
        };
        var detection = manifest.TextDetection;
        Detector = new DbTextDetector(PathOf(detection.Model), threads, detection.LimitSide, detection.Threshold, detection.BoxThreshold, detection.UnclipRatio);
        var table = manifest.TableStructure;
        Table = table.Kind switch
        {
            "objects" => new ObjectTableModel(PathOf(table.Model), threads, table.Threshold, table.Padding),
            "sequence" => new SequenceTableModel(PathOf(table.Model), threads, table.Padding),
            _ => throw new InvalidDataException($"Unknown table model kind '{table.Kind}'."),
        };
    }

    public PackManifest Manifest { get; }

    public ILayoutModel Layout { get; }

    public DbTextDetector Detector { get; }

    public ITableModel Table { get; }

    /// <summary>The recogniser for a language. Loaded on first use, as the product would.</summary>
    public CtcTextRecognizer Recogniser(string language)
    {
        var spec = Manifest.TextRecognition.FirstOrDefault(candidate => candidate.Languages.Contains(language))
            ?? Manifest.TextRecognition.First(candidate => candidate.Languages.Contains("*"));
        if (!_recognisers.TryGetValue(spec.Model.File, out var recogniser))
        {
            recogniser = new CtcTextRecognizer(PathOf(spec.Model), _threads, spec.Dictionary is null ? null : PathOf(spec.Dictionary), spec.BatchSize);
            _recognisers[spec.Model.File] = recogniser;
        }

        return recogniser;
    }

    private string PathOf(ModelFile file) => Path.Combine(_root, file.File.Replace('/', Path.DirectorySeparatorChar));

    public void Dispose()
    {
        Layout.Dispose();
        Detector.Dispose();
        Table.Dispose();
        foreach (var recogniser in _recognisers.Values)
        {
            recogniser.Dispose();
        }
    }
}
