namespace Prism.Studio.Planes;

/// <summary>Studio's way to a component (L01, section 7; L06): one interface, an in-process and an HTTP binding.</summary>
public interface IPlane
{
    /// <summary>The component: <c>prism-gateway</c>, <c>prism-agents</c>, <c>prism-workflow</c> or <c>prism-rag</c>.</summary>
    string Component { get; }

    /// <summary>Whether the plane is there at all: false for the context plane of a deployment without Prism-RAG.</summary>
    bool IsAvailable { get; }

    /// <summary>Whether the component answers, at which version, and whether this Studio supports it (L06, section 8).</summary>
    ValueTask<PlaneHealth> CheckAsync(CancellationToken ct);
}

/// <summary>A plane's health.</summary>
public sealed record PlaneHealth(bool Reachable, string? Version, bool Supported)
{
    /// <summary>What a person reads on the health page; never a connection string or an exception's message.</summary>
    public string? Detail { get; init; }
}

/// <summary>A document and its version, for settings written whole with an expected version.</summary>
public sealed record Versioned<T>(T Value, int Version);
