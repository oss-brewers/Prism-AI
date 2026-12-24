using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>A message of a session's history, in the order the model saw it (design 02, section 4.3).</summary>
public sealed record StoredMessage
{
    /// <summary>The session's tenant.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The session.</summary>
    public required SessionId Session { get; init; }

    /// <summary>The message's sequence in the session, from 0, with no gap.</summary>
    public required long Seq { get; init; }

    /// <summary>The run that produced it.</summary>
    public RunId? Run { get; init; }

    /// <summary>The step that produced it; null for a run's input.</summary>
    public int? Step { get; init; }

    /// <summary>Its place among the messages of the step or the input.</summary>
    public int Ordinal { get; init; }

    /// <summary>The role.</summary>
    public required string Role { get; init; }

    /// <summary>The agent that wrote it.</summary>
    public string? AuthorAgent { get; init; }

    /// <summary>The message, as the framework serialises a <c>ChatMessage</c>.</summary>
    public required JsonElement Content { get; init; }

    /// <summary>The SHA-256 of the content, in lower-case hexadecimal.</summary>
    public required string ContentSha256 { get; init; }

    /// <summary>Its size in tokens, where counted.</summary>
    public int? Tokens { get; init; }

    /// <summary>When it was written.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>The message as the framework's type.</summary>
    /// <returns>The message.</returns>
    /// <exception cref="AgentException"><c>session.format_unsupported</c>: the message was written in a later format (<see cref="SessionMessageCodec"/>).</exception>
    public ChatMessage ToChatMessage() => SessionMessageCodec.Decode(Content);
}
