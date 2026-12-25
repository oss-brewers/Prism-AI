using System.Collections.Frozen;

namespace Prism.Studio.Canvas.Validation;

/// <summary>How serious a finding is.</summary>
public enum FindingSeverity
{
    /// <summary>Stops a publication.</summary>
    Error,

    /// <summary>Shown; does not stop a publication.</summary>
    Warning,

    /// <summary>For information.</summary>
    Info,
}

/// <summary>A problem of a draft (L01, section 4): keys and arguments, not text, so that the server and the client render the same words.</summary>
public sealed record Finding(string Code, FindingSeverity Severity, string? NodeId, string Pointer, string MessageKey)
{
    /// <summary>The message's arguments.</summary>
    public IReadOnlyDictionary<string, string> Arguments { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>The key of how to fix it.</summary>
    public string? FixKey { get; init; }

    /// <summary>Another node it concerns.</summary>
    public string? RelatedNodeId { get; init; }
}
