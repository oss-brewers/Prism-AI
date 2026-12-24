namespace PrismRag.Models.Contracts;

/// <summary>A test prompt to a model of the workspace (FR-MOD-018), whose answer is streamed back.</summary>
/// <param name="Model">The model, <c>model@instance@provider</c>.</param>
/// <param name="Prompt">What to ask.</param>
/// <param name="System">Instructions that come before the prompt, if any.</param>
/// <param name="MaxOutputTokens">The most tokens the answer may have; the model's own limit when not given.</param>
/// <param name="Temperature">The sampling temperature; the model's default when not given.</param>
public sealed record PlaygroundChatRequest(string Model, string Prompt, string? System = null, int? MaxOutputTokens = null, float? Temperature = null);

/// <summary>What a test call used, as the provider reported it.</summary>
/// <param name="InputTokens">Tokens of the request.</param>
/// <param name="OutputTokens">Tokens of the answer.</param>
/// <param name="DurationMilliseconds">From the request to the end of the answer.</param>
public sealed record PlaygroundUsage(long InputTokens, long OutputTokens, double DurationMilliseconds);

/// <summary>
/// The data of one event of a streamed test answer, with the names of the chat events (product document 05, section
/// 4.1): <c>content.delta</c> and <c>reasoning.delta</c> carry text, <c>usage</c> what the call used,
/// <c>message.completed</c> why the answer stopped, and <c>error</c> the code and detail of a failure after the answer
/// began. A failure before it begins is a problem document instead.
/// </summary>
/// <param name="SchemaVersion">The version of the event's schema.</param>
/// <param name="Text">The text of a delta.</param>
/// <param name="FinishReason">Why the answer stopped, such as <c>stop</c> or <c>length</c>.</param>
/// <param name="Usage">What the call used.</param>
/// <param name="Code">The error code, such as <c>model.unavailable</c>.</param>
/// <param name="Detail">What went wrong, for a person.</param>
public sealed record PlaygroundChatEvent(int SchemaVersion = 1, string? Text = null, string? FinishReason = null, PlaygroundUsage? Usage = null, string? Code = null, string? Detail = null);

/// <summary>The names of the events of a streamed test answer.</summary>
public static class PlaygroundEvents
{
    /// <summary>Text of the answer.</summary>
    public const string Delta = "content.delta";

    /// <summary>Text of the model's reasoning, kept apart from the answer.</summary>
    public const string Reasoning = "reasoning.delta";

    /// <summary>What the call used.</summary>
    public const string Usage = "usage";

    /// <summary>The answer is complete.</summary>
    public const string Completed = "message.completed";

    /// <summary>The answer failed after it began.</summary>
    public const string Error = "error";
}

/// <summary>Texts to embed with a model of the workspace (FR-MOD-018).</summary>
/// <param name="Model">The model, <c>model@instance@provider</c>.</param>
/// <param name="Inputs">The texts, one to sixteen.</param>
/// <param name="Dimensions">The dimensions to ask for, where the model can shorten its vectors.</param>
public sealed record PlaygroundEmbedRequest(string Model, IReadOnlyList<string> Inputs, int? Dimensions = null);

/// <summary>The vectors of a test embedding, in the order of the inputs.</summary>
/// <param name="Model">The model that made them.</param>
/// <param name="Dimensions">The length of each vector.</param>
/// <param name="Vectors">One vector for each input.</param>
/// <param name="Usage">What the call used; embeddings have no output tokens.</param>
public sealed record PlaygroundEmbedResponse(string Model, int Dimensions, IReadOnlyList<IReadOnlyList<float>> Vectors, PlaygroundUsage Usage);
