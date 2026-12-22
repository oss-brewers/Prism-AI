using System.Text;
using Microsoft.Extensions.AI;

namespace PrismRag.Plugins.Sdk;

/// <summary>
/// For a provider whose models write their reasoning inline, between tags such as <c>&lt;think&gt;</c> and
/// <c>&lt;/think&gt;</c>: splits the text into <see cref="TextReasoningContent"/> and <see cref="TextContent"/>, so that
/// reasoning is kept apart from the answer (design document 04, section 2.1). A stream is pushed chunk by chunk, and a
/// tag cut across two chunks is still found; what is held back at the end, including reasoning whose closing tag never
/// came, is given by <see cref="Flush"/>.
/// </summary>
public sealed class ReasoningNormalizer
{
    private readonly string _open;
    private readonly string _close;
    private readonly StringBuilder _pending = new();
    private bool _reasoning;

    /// <summary>A normaliser for the given tags, <c>&lt;think&gt;</c> and <c>&lt;/think&gt;</c> unless told otherwise.</summary>
    public ReasoningNormalizer(string openTag = "<think>", string closeTag = "</think>")
    {
        ArgumentException.ThrowIfNullOrEmpty(openTag);
        ArgumentException.ThrowIfNullOrEmpty(closeTag);
        _open = openTag;
        _close = closeTag;
    }

    /// <summary>Splits a whole text at once.</summary>
    public static IReadOnlyList<AIContent> Normalize(string text, string openTag = "<think>", string closeTag = "</think>")
    {
        var normalizer = new ReasoningNormalizer(openTag, closeTag);
        return [.. normalizer.Push(text), .. normalizer.Flush()];
    }

    /// <summary>The contents of a chunk that are certain; text that may be the start of a tag is held for the next chunk.</summary>
    public IReadOnlyList<AIContent> Push(string chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        _pending.Append(chunk);
        var contents = new List<AIContent>();
        while (true)
        {
            var text = _pending.ToString();
            var tag = _reasoning ? _close : _open;
            var at = text.IndexOf(tag, StringComparison.Ordinal);
            if (at >= 0)
            {
                Emit(contents, text[..at]);
                _pending.Remove(0, at + tag.Length);
                _reasoning = !_reasoning;
                continue;
            }

            // Hold back the longest end of the text that could begin the tag.
            var held = PartialTagLength(text, tag);
            Emit(contents, text[..^held]);
            _pending.Remove(0, text.Length - held);
            return contents;
        }
    }

    /// <summary>Everything still held, at the end of the stream.</summary>
    public IReadOnlyList<AIContent> Flush()
    {
        var contents = new List<AIContent>();
        Emit(contents, _pending.ToString());
        _pending.Clear();
        return contents;
    }

    private static int PartialTagLength(string text, string tag)
    {
        for (var length = Math.Min(tag.Length - 1, text.Length); length > 0; length--)
        {
            if (text.EndsWith(tag[..length], StringComparison.Ordinal))
            {
                return length;
            }
        }

        return 0;
    }

    private void Emit(List<AIContent> contents, string text)
    {
        if (text.Length > 0)
        {
            contents.Add(_reasoning ? new TextReasoningContent(text) : new TextContent(text));
        }
    }
}
