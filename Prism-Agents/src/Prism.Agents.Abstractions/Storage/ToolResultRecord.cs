using System.Text.Json;

namespace Prism.Agents.Storage;

/// <summary>What a call returned (design 02, section 6, T4; STA-14). A recorded result is reused and the call is not executed again.</summary>
public sealed record ToolResultRecord
{
    /// <summary>Whether the call succeeded.</summary>
    public required bool Succeeded { get; init; }

    /// <summary>The result, as JSON.</summary>
    public JsonElement? Result { get; init; }

    /// <summary>The file the result was stored in, where it overflowed.</summary>
    public FileId? ResultFile { get; init; }

    /// <summary>Whether the result was cut to its limit.</summary>
    public bool Truncated { get; init; }

    /// <summary>The error code of a failure.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>When the call returned.</summary>
    public required DateTimeOffset CompletedAt { get; init; }
}
