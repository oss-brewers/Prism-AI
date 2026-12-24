using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Internal;

namespace Prism.Agents.Hooks;

/// <summary>A before-run hook's change: the run's input, in place of the request's (design 04, section 8).</summary>
public sealed record RunEdit
{
    private readonly IReadOnlyList<ChatMessage> _input = [];

    /// <summary>The input messages the run starts with.</summary>
    public required IReadOnlyList<ChatMessage> Input { get => _input; init => _input = Frozen.List(value); }
}

/// <summary>An after-run hook's change: the run's output, in place of the final answer (design 04, section 8). The output guardrails judge what
/// the hook returned.</summary>
public sealed record RunOutputEdit
{
    /// <summary>The output's text.</summary>
    public string? Output { get; init; }

    /// <summary>The structured output, for an agent that declares one; the final answer's when null.</summary>
    public JsonElement? StructuredOutput { get; init; }
}

/// <summary>A before-model-call hook's change: the messages or the options the model is sent (design 04, section 8). The step's request manifest
/// records the change.</summary>
public sealed record ModelRequestEdit
{
    private readonly IReadOnlyList<ChatMessage>? _messages;

    /// <summary>The messages in place of the request's; the request's when null.</summary>
    public IReadOnlyList<ChatMessage>? Messages { get => _messages; init => _messages = value is null ? null : Frozen.List(value); }

    /// <summary>The options in place of the request's; the request's when null.</summary>
    public ChatOptions? Options { get; init; }
}

/// <summary>An after-model-call hook's change: the response, in place of the model's (design 04, section 8). The journal holds what the hook
/// returned, and the step acts on it.</summary>
public sealed record ModelResponseEdit
{
    /// <summary>The response.</summary>
    public required ChatResponse Response { get; init; }
}

/// <summary>A before-tool-call hook's change: the call's arguments (design 04, section 8). The policy, the guardrails and an approver see the
/// changed arguments, and they are validated against the tool's schema again.</summary>
public sealed record ToolCallEdit
{
    /// <summary>The arguments, a JSON object.</summary>
    public required JsonElement Arguments { get; init; }
}

/// <summary>An after-tool-call hook's change: the result the model reads and the journal records (design 04, section 8).</summary>
public sealed record ToolResultEdit
{
    /// <summary>The result.</summary>
    public required JsonElement Result { get; init; }
}
