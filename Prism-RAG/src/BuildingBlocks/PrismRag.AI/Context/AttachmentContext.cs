using System.Text;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Models;
using PrismRag.SharedKernel;

namespace PrismRag.AI.Context;

/// <summary>The parsed text of a file attached to a conversation.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="Text">Its text.</param>
public sealed record AttachedText(string Name, string Text);

/// <summary>An image attached to a conversation.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="MediaType">Its media type, <c>image/…</c>.</param>
/// <param name="Content">Its bytes.</param>
public sealed record AttachedImage(string Name, string MediaType, ReadOnlyMemory<byte> Content);

/// <summary>
/// The files attached to a conversation, as the model reads them (FR-CHAT-013): the parsed text of each document, within a
/// token budget, in the instructions; and each image as image content of the question, for a model that reads images.
/// Nothing of them is added to a dataset.
/// </summary>
public sealed class AttachmentContextProvider : AIContextProvider
{
    /// <summary>The error of an image attached for a model that does not read images.</summary>
    public const string VisionRequiredCode = "chat.attachment_needs_vision";

    /// <summary>What ends a text that was cut.</summary>
    public const string Cut = " […]";

    /// <summary>What the attached text is introduced by.</summary>
    public const string Heading = "The user attached these files to the conversation. Answer from them where they help.";

    /// <summary>Supplies the attached texts within the budget.</summary>
    /// <param name="texts">The attached texts, in the order they were attached.</param>
    /// <param name="budget">The most tokens they may take.</param>
    /// <param name="count">Counts the tokens of a text.</param>
    public AttachmentContextProvider(IReadOnlyList<AttachedText> texts, int budget, Func<string, int> count)
    {
        Text = Fit(texts, budget, count);
    }

    /// <summary>What the instructions get: the texts that fit, or null when there are none.</summary>
    public string? Text { get; }

    /// <summary>
    /// The attached texts within a budget: each under its name, in order; a text that does not fit whole is cut at the
    /// budget, and the texts after it are left out.
    /// </summary>
    public static string? Fit(IReadOnlyList<AttachedText> texts, int budget, Func<string, int> count)
    {
        ArgumentNullException.ThrowIfNull(texts);
        ArgumentNullException.ThrowIfNull(count);
        if (texts.Count == 0 || budget <= 0)
        {
            return null;
        }

        var block = new StringBuilder(Heading);
        foreach (var attached in texts)
        {
            var section = $"\n\n## {attached.Name}\n\n";
            var room = budget - count(block.ToString()) - count(section);
            if (room <= 0)
            {
                break;
            }

            var text = attached.Text;
            if (count(text) > room)
            {
                // The mark of a cut takes its own room.
                room -= count(Cut);
                if (room <= 0)
                {
                    break;
                }

                // Cut in proportion, then shorten until it fits: a token counter is not linear in characters.
                text = text[..Math.Min(text.Length, (int)((long)text.Length * room / Math.Max(count(text), 1)))];
                while (text.Length > 0 && count(text) > room)
                {
                    text = text[..(text.Length * 9 / 10)];
                }

                block.Append(section).Append(text).Append(Cut);
                break;
            }

            block.Append(section).Append(text);
        }

        return block.Length == Heading.Length ? null : block.ToString();
    }

    /// <summary>The images as content of the question, or the error that refuses them for a model that does not read images.</summary>
    public static Result<IReadOnlyList<AIContent>> Images(IReadOnlyList<AttachedImage> images, ModelCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(images);
        if (images.Count == 0)
        {
            return Result.Success<IReadOnlyList<AIContent>>([]);
        }

        if (!capabilities.HasFlag(ModelCapabilities.Vision))
        {
            return Error.Unprocessable(VisionRequiredCode, $"The assistant's model does not read images, and {string.Join(", ", images.Select(image => image.Name))} {(images.Count == 1 ? "is an image" : "are images")}. Choose a model with vision for the assistant, or attach documents only.");
        }

        return Result.Success<IReadOnlyList<AIContent>>([.. images.Select(image => (AIContent)new DataContent(image.Content, image.MediaType) { Name = image.Name })]);
    }

    /// <inheritdoc />
    protected override ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default) =>
        new(Text is null ? new AIContext() : new AIContext { Instructions = Text });
}
