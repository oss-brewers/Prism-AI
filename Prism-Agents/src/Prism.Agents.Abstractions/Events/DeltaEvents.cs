namespace Prism.Agents.Events;

/// <summary><c>content.delta</c>: text of the model's answer, as it arrives (design 04, section 7.2). Transient: delivered live, never stored,
/// and not emitted again for a replayed response.</summary>
public sealed record ContentDeltaEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "content.delta";

    /// <summary>The text.</summary>
    public required string Text { get; init; }

    /// <inheritdoc />
    public override bool IsTransient => true;
}

/// <summary><c>reasoning.delta</c>: text of the model's reasoning, as it arrives. Transient, as <see cref="ContentDeltaEvent"/>.</summary>
public sealed record ReasoningDeltaEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "reasoning.delta";

    /// <summary>The text.</summary>
    public required string Text { get; init; }

    /// <inheritdoc />
    public override bool IsTransient => true;
}

/// <summary><c>events.dropped</c>: a reader asked for events that the host's bounded log no longer holds (design 08, section 2); the events of
/// the sequences given are lost to it. Transient.</summary>
public sealed record EventsDroppedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "events.dropped";

    /// <summary>The first sequence that is no longer held.</summary>
    public required long FirstDropped { get; init; }

    /// <summary>The last sequence that is no longer held.</summary>
    public required long LastDropped { get; init; }

    /// <inheritdoc />
    public override bool IsTransient => true;
}
