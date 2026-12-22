using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Models;

namespace PrismRag.Models.Contracts;

/// <summary>
/// Counts the tokens of text as a model's tokenizer does (FR-MOD-016), so that a prompt is fitted to the model's context
/// window before it is sent. A counter that only estimates says so, and its caller keeps a wider margin.
/// </summary>
public interface ITokenCounter
{
    /// <summary>The tokenizer's name, such as <c>cl100k_base</c>, or <c>fallback</c> for the estimate.</summary>
    string Name { get; }

    /// <summary>True when the counts are an estimate rather than the model's own.</summary>
    bool IsApproximate { get; }

    /// <summary>The tokens of a text.</summary>
    int Count(string text);

    /// <summary>The tokens of a request's messages: their text, a few tokens for each message's framing, and the reply's priming.</summary>
    int Count(IEnumerable<ChatMessage> messages);

    /// <summary>The longest start of the text that holds no more than the given tokens. It never splits a character.</summary>
    string Truncate(string text, int maxTokens);

    /// <summary>
    /// The text cut into consecutive ranges of at most the given tokens each, which together cover it exactly. A single
    /// character that is itself more tokens than the limit makes a range of its own.
    /// </summary>
    IReadOnlyList<Range> Split(string text, int maxTokens);
}

/// <summary>Chooses the token counter for a model, by its <see cref="ModelDescriptor.TokenizerId"/>.</summary>
public interface ITokenCounterProvider
{
    /// <summary>The model's counter, or the approximate fallback counter when its tokenizer is not known.</summary>
    ITokenCounter For(ModelDescriptor model);
}
