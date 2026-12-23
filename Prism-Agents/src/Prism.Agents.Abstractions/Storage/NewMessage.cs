using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Storage;

/// <summary>A message to append to a session (design 02, section 4.3).</summary>
public sealed record NewMessage
{
    /// <summary>The run that produced it.</summary>
    public RunId? Run { get; init; }

    /// <summary>The step that produced it; null for a run's input.</summary>
    public int? Step { get; init; }

    /// <summary>Its place among the messages of the run's step, or of the run's input.</summary>
    public int Ordinal { get; init; }

    /// <summary>The role: <c>user</c>, <c>assistant</c>, <c>tool</c> or <c>system</c>.</summary>
    public required string Role { get; init; }

    /// <summary>The agent that wrote it, for an assistant message.</summary>
    public string? AuthorAgent { get; init; }

    /// <summary>The message, as the framework serialises a <c>ChatMessage</c>.</summary>
    public required JsonElement Content { get; init; }

    /// <summary>Its size in tokens, where counted.</summary>
    public int? Tokens { get; init; }

    /// <summary>When it was written.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>A message of the framework, serialised as the framework does.</summary>
    /// <param name="message">The message.</param>
    /// <param name="createdAt">When it was written.</param>
    /// <param name="run">The run that produced it.</param>
    /// <param name="step">The step that produced it; null for input.</param>
    /// <param name="ordinal">Its place among the messages of the step or the input.</param>
    /// <returns>The message to append.</returns>
    public static NewMessage From(ChatMessage message, DateTimeOffset createdAt, RunId? run = null, int? step = null, int ordinal = 0)
    {
        ArgumentNullException.ThrowIfNull(message);
        return new NewMessage
        {
            Run = run,
            Step = step,
            Ordinal = ordinal,
            Role = message.Role.Value,
            AuthorAgent = message.AuthorName,
            Content = JsonSerializer.SerializeToElement(message, AIJsonUtilities.DefaultOptions.GetTypeInfo<ChatMessage>()),
            CreatedAt = createdAt,
        };
    }
}
