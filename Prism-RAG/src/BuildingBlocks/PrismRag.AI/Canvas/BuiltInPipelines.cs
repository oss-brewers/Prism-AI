namespace PrismRag.AI.Canvas;

/// <summary>
/// The pipelines the platform ships (FR-ING-020): <c>general</c> parses, chunks by tokens and indexes; <c>one</c> does the same with one chunk per document; <c>enriched</c>
/// chunks by titles, enriches the chunks, compiles knowledge artifacts and indexes. A custom pipeline starts as a copy
/// of one of them.
/// </summary>
public static class BuiltInPipelines
{
    /// <summary>The names of the pipelines.</summary>
    public static IReadOnlyList<string> Names { get; } = ["enriched", "general", "one"];

    /// <summary>The document of a pipeline.</summary>
    /// <exception cref="ArgumentException">There is no pipeline of the name.</exception>
    public static CanvasDocument Get(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!Names.Contains(name, StringComparer.Ordinal))
        {
            throw new ArgumentException($"There is no built-in pipeline '{name}'. There are: {string.Join(", ", Names)}.", nameof(name));
        }

        using var stream = typeof(BuiltInPipelines).Assembly.GetManifestResourceStream($"PrismRag.AI.Canvas.Pipelines.{name}.json")
            ?? throw new InvalidOperationException($"The pipeline '{name}' is not embedded.");
        using var reader = new StreamReader(stream);
        return CanvasSerializer.Deserialize(reader.ReadToEnd());
    }
}
