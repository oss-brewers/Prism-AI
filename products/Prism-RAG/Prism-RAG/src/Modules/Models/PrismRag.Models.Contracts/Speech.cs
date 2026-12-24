namespace PrismRag.Models.Contracts;

/// <summary>What a recording said (FR-CHAT-016).</summary>
/// <param name="Text">The text.</param>
/// <param name="Language">The language the model heard, when it says.</param>
/// <param name="DurationSeconds">How long the recording was, when the model says.</param>
public sealed record TranscriptionResponse(string Text, string? Language, double? DurationSeconds);

/// <summary>Text to read aloud (FR-CHAT-016).</summary>
/// <param name="Text">The text, 1 to 4,096 characters.</param>
public sealed record SpeechSynthesisRequest(string Text)
{
    /// <summary>The text-to-speech model, <c>model@instance@provider</c>; the workspace's default when not given.</summary>
    public string? Model { get; init; }

    /// <summary>The voice, as the model names its voices.</summary>
    public string? Voice { get; init; }

    /// <summary>The language of the text.</summary>
    public string? Language { get; init; }

    /// <summary>The audio format to stream, such as <c>audio/mpeg</c>; the model's own when not given.</summary>
    public string? MediaType { get; init; }
}
