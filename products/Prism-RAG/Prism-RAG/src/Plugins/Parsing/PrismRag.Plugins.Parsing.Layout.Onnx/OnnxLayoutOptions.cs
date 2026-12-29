using System.ComponentModel.DataAnnotations;

namespace PrismRag.Plugins.Parsing.Layout.Onnx;

/// <summary>
/// The settings of <c>layout.onnx</c>, read from <c>Prism:Rag:Plugins:Catalogue:layout.onnx</c>. The thresholds are those of
/// design document 05, section 6.2, with the values WP-0.9 measured.
/// </summary>
public sealed class OnnxLayoutOptions
{
    /// <summary>The folder the packs are installed in, one sub-folder per pack. A relative path is taken from the host's folder.</summary>
    [Required]
    public string ModelsDirectory { get; set; } = "models";

    /// <summary>The pack to load.</summary>
    [Required]
    public string Pack { get; set; } = ModelPackManifest.DefaultPack;

    /// <summary>The processor threads the models may use together; 0 for every processor.</summary>
    [Range(0, 1024)]
    public int CpuBudget { get; set; }

    /// <summary>The inference sessions of each model; each runs one page at a time, and the CPU budget is divided between them.</summary>
    [Range(1, 64)]
    public int SessionsPerModel { get; set; } = 1;

    /// <summary>How long a model stays loaded without use before its sessions are released.</summary>
    public TimeSpan IdleUnload { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Whether ONNX Runtime keeps freed memory for the next run: faster on some machines, larger on all (finding 7 of WP-0.9).</summary>
    public bool UseMemoryArena { get; set; } = true;

    /// <summary>Regions below this confidence are dropped.</summary>
    [Range(0.0, 1.0)]
    public double RegionConfidence { get; set; } = 0.4;

    /// <summary>Of two regions that overlap by this intersection over union or more, one stays.</summary>
    [Range(0.0, 1.0)]
    public double SuppressionOverlap { get; set; } = 0.5;

    /// <summary>A region that lies this share or more inside a kept region is dropped.</summary>
    [Range(0.0, 1.0)]
    public double ContainedShare { get; set; } = 0.9;

    /// <summary>How much more the score of a class other than text counts when two regions compete.</summary>
    [Range(0.0, 1.0)]
    public double SpecificityBonus { get; set; } = 0.05;

    /// <summary>List items this many points apart or closer, sharing half their width, become one list.</summary>
    [Range(0.0, 200.0)]
    public double ListItemGap { get; set; } = 14;

    /// <summary>Recognised lines below this confidence are dropped.</summary>
    [Range(0.0, 1.0)]
    public double LineConfidence { get; set; } = 0.5;

    /// <summary>A line belongs to the region that holds this share of it or more.</summary>
    [Range(0.0, 1.0)]
    public double LineInRegion { get; set; } = 0.5;
}
