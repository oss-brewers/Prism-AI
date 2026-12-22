using Microsoft.Extensions.VectorData;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.VectorData;

/// <summary>
/// A record as the connector keeps it: a key, the scope the plugin asks the connector to select by, whether the record is
/// available, the record's fields as one JSON payload, and its vector. Every connector can store and select these.
/// </summary>
internal sealed class BridgeRecord
{
    /// <summary>The workspace and the record's id: an id is unique within a workspace.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>The workspace.</summary>
    public string Workspace { get; set; } = string.Empty;

    /// <summary>The workspace and the dataset, which a scope selects by.</summary>
    public string Scope { get; set; } = string.Empty;

    /// <summary>False when the record or its document is switched off.</summary>
    public bool Available { get; set; }

    /// <summary>True when the record has a vector: a dense search selects only those, as a connector cannot measure the distance to nothing.</summary>
    public bool HasVector { get; set; }

    /// <summary>The record's id, scope and fields (see <see cref="PayloadCodec"/>).</summary>
    public string Payload { get; set; } = string.Empty;

    /// <summary>The embedding, or null for a record without one.</summary>
    public ReadOnlyMemory<float>? Vector { get; set; }

    /// <summary>The key of a record.</summary>
    public static string KeyOf(string workspace, string id) => $"{workspace}/{id}";

    /// <summary>The scope value of a workspace and a dataset.</summary>
    public static string ScopeOf(string workspace, string dataset) => $"{workspace}/{dataset}";

    /// <summary>The definition of a collection whose vectors have the given width and metric.</summary>
    public static VectorStoreCollectionDefinition Definition(int dimensions, VectorMetric metric, VectorDataIndexKind indexKind) => new()
    {
        Properties =
        [
            new VectorStoreKeyProperty(nameof(Key), typeof(string)) { StorageName = "key" },
            new VectorStoreDataProperty(nameof(Workspace), typeof(string)) { StorageName = "workspace", IsIndexed = true },
            new VectorStoreDataProperty(nameof(Scope), typeof(string)) { StorageName = "scope", IsIndexed = true },
            new VectorStoreDataProperty(nameof(Available), typeof(bool)) { StorageName = "available", IsIndexed = true },
            new VectorStoreDataProperty(nameof(HasVector), typeof(bool)) { StorageName = "has_vector", IsIndexed = true },
            new VectorStoreDataProperty(nameof(Payload), typeof(string)) { StorageName = "payload" },
            new VectorStoreVectorProperty(nameof(Vector), typeof(ReadOnlyMemory<float>?), dimensions)
            {
                StorageName = "vector",
                DistanceFunction = metric switch
                {
                    VectorMetric.DotProduct => DistanceFunction.DotProductSimilarity,
                    VectorMetric.Euclidean => DistanceFunction.EuclideanDistance,
                    _ => DistanceFunction.CosineDistance,
                },
                IndexKind = indexKind == VectorDataIndexKind.Hnsw ? IndexKind.Hnsw : IndexKind.Flat,
            },
        ],
    };
}
