using System.Text.Json;
using System.Text.Json.Serialization;
using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.Nodes;

/// <summary>The node types Studio itself draws (T5.3), from descriptor files embedded in the library: the agent canvas's hub and attachments,
/// the team canvas's members, the context canvas's lanes, and the node pack's descriptor file of the flow nodes, which serves until T7.1
/// registers their executors. Each file is one kind.</summary>
public sealed class BuiltInNodes : INodeDescriptorSource
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    private static readonly Lazy<IReadOnlyList<NodeDescriptor>> All = new(() =>
        [.. Enum.GetValues<CanvasKind>().SelectMany(kind => Load(CanvasSchema.Name(kind)))]);

    /// <summary>The one instance.</summary>
    public static BuiltInNodes Instance { get; } = new();

    /// <summary>The descriptors of one kind's file.</summary>
    public static IReadOnlyList<NodeDescriptor> OfFile(CanvasKind kind) => [.. All.Value.Where(d => d.Kinds.Contains(kind))];

    /// <inheritdoc />
    public IReadOnlyList<NodeDescriptor> Describe() => All.Value;

    private static IReadOnlyList<NodeDescriptor> Load(string kind)
    {
        var resource = $"Prism.Studio.Canvas.Nodes.{kind}.json";
        using var stream = typeof(BuiltInNodes).Assembly.GetManifestResourceStream(resource)
                           ?? throw new InvalidOperationException($"The descriptor file '{resource}' is not embedded.");
        return JsonSerializer.Deserialize<DescriptorFile>(stream, Options)?.Descriptors ?? [];
    }

    private sealed record DescriptorFile([property: JsonPropertyName("descriptors")] IReadOnlyList<NodeDescriptor> Descriptors);
}
