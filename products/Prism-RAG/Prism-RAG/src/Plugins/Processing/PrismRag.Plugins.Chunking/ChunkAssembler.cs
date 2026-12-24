using System.Text;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Chunking;

/// <summary>A piece of a segment: the text between two delimiters, with the delimiter that ends it.</summary>
/// <param name="Text">The text.</param>
/// <param name="Segment">The index of its segment.</param>
/// <param name="StartsSegment">True for the first piece of its segment.</param>
/// <param name="Tokens">Its tokens.</param>
/// <param name="Split">True when it is part of a piece that was too large for the embedding model and was cut.</param>
public sealed record Piece(string Text, int Segment, bool StartsSegment, int Tokens, bool Split = false);

/// <summary>A chunk before it is given its id: its pieces, the first <paramref name="Overlap"/> of which repeat the chunk before.</summary>
/// <param name="Kind">What it is made from.</param>
/// <param name="Pieces">Its pieces, in order.</param>
/// <param name="Overlap">How many of the first pieces repeat the end of the chunk before.</param>
/// <param name="IndexText">What is searched instead of the text, for a table or figure with a context window.</param>
public sealed record AssembledChunk(ChunkKind Kind, IReadOnlyList<Piece> Pieces, int Overlap, string? IndexText = null)
{
    /// <summary>The pieces that do not repeat the chunk before.</summary>
    public IEnumerable<Piece> OwnPieces => Pieces.Skip(Overlap);

    /// <summary>The pieces joined, with a line break where a new segment starts.</summary>
    public string Text => Join(Pieces);

    /// <summary>Pieces joined, with a line break where a new segment starts after the first piece.</summary>
    public static string Join(IEnumerable<Piece> pieces)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        var text = new StringBuilder();
        foreach (var piece in pieces)
        {
            if (text.Length > 0 && piece.StartsSegment)
            {
                text.Append('\n');
            }

            text.Append(piece.Text);
        }

        return text.ToString();
    }
}

/// <summary>
/// Merges pieces into chunks (design document 05, section 8.1, steps 3 to 5). Pieces join the current chunk while its
/// tokens and theirs stay within the target size; a piece larger than the target is a chunk of its own. With an
/// overlap, a chunk starts with the trailing whole pieces of the one before that total no more than the overlap's
/// tokens, and with at least one when the overlap is not zero and that piece is no larger than half the target; the
/// repeat is left out when the next piece would not fit beside it. A table or figure ends the current chunk and is a
/// chunk of its own, with no overlap on either side; with a context window, up to that many tokens of the text before
/// it and after it are added to what is searched for it, never to what is shown. Headings that would end a chunk start
/// the next one instead, beside the text they head, when they and the next piece fit together.
/// </summary>
public sealed class ChunkAssembler(TokenChunkerOptions options, Func<string, int> countTokens)
{
    /// <summary>The chunks of the pieces of the segments.</summary>
    public IReadOnlyList<AssembledChunk> Assemble(IReadOnlyList<Segment> segments, IReadOnlyList<Piece> pieces)
    {
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(pieces);
        var chunks = new List<AssembledChunk>();
        var current = new List<Piece>();
        var overlap = 0;
        var tokens = 0;

        void Flush(bool carry)
        {
            if (current.Count > overlap)
            {
                chunks.Add(new AssembledChunk(ChunkKind.Text, [.. current], overlap));
            }

            var repeat = carry ? Repeat(current.Skip(overlap).ToList()) : [];
            current = [.. repeat];
            overlap = repeat.Count;
            tokens = repeat.Sum(piece => piece.Tokens);
        }

        foreach (var piece in pieces)
        {
            var segment = segments[piece.Segment];
            if (segment.Kind is SegmentKind.Table or SegmentKind.Figure)
            {
                Flush(carry: false);
                var window = segment.Kind == SegmentKind.Table ? options.TableContextWindow : options.ImageContextWindow;
                chunks.Add(new AssembledChunk(segment.Kind == SegmentKind.Table ? ChunkKind.Table : ChunkKind.Figure, [piece], 0, Context(segments, piece.Segment, window)));
                continue;
            }

            if (tokens + piece.Tokens > options.ChunkSize)
            {
                var held = TrailingHeadings(segments, current, overlap, piece.Tokens);
                var heldTokens = held.Sum(heading => heading.Tokens);
                current.RemoveRange(current.Count - held.Count, held.Count);
                tokens -= heldTokens;
                if (current.Count > overlap)
                {
                    Flush(carry: true);
                }

                if (tokens + heldTokens + piece.Tokens > options.ChunkSize)
                {
                    current.Clear();
                    overlap = 0;
                    tokens = 0;
                }

                current.AddRange(held);
                tokens += heldTokens;
            }

            current.Add(piece);
            tokens += piece.Tokens;
        }

        Flush(carry: false);
        return chunks;
    }

    // The headings at the end of a chunk's own pieces that move to the next chunk: none when they are all it holds, or
    // when they would not fit beside the piece that follows.
    private List<Piece> TrailingHeadings(IReadOnlyList<Segment> segments, List<Piece> current, int overlap, int next)
    {
        var start = current.Count;
        while (start > overlap && segments[current[start - 1].Segment].BlockType == "heading")
        {
            start--;
        }

        var held = current.GetRange(start, current.Count - start);
        return start == overlap || held.Sum(heading => heading.Tokens) + next > options.ChunkSize ? [] : held;
    }

    // The trailing whole pieces of a chunk that start the next one.
    private List<Piece> Repeat(List<Piece> own)
    {
        var repeat = new List<Piece>();
        if (options.OverlapPercent == 0 || own.Count == 0)
        {
            return repeat;
        }

        var budget = options.OverlapTokens;
        var total = 0;
        for (var index = own.Count - 1; index >= 0 && total + own[index].Tokens <= budget; index--)
        {
            repeat.Insert(0, own[index]);
            total += own[index].Tokens;
        }

        if (repeat.Count == 0 && own[^1].Tokens <= options.ChunkSize / 2)
        {
            repeat.Add(own[^1]);
        }

        return repeat;
    }

    // Up to the window's tokens of the text before the segment and after it, around its own text; null without a window.
    private string? Context(IReadOnlyList<Segment> segments, int index, int window)
    {
        if (window == 0)
        {
            return null;
        }

        var before = Words(segments.Take(index).Where(segment => segment.Kind is SegmentKind.Splittable or SegmentKind.Atomic).Reverse(), window, fromEnd: true);
        var after = Words(segments.Skip(index + 1).Where(segment => segment.Kind is SegmentKind.Splittable or SegmentKind.Atomic), window, fromEnd: false);
        return string.Join('\n', new[] { before, segments[index].Text, after }.Where(part => part.Length > 0));
    }

    // Whole words of the segments, nearest first, while they stay within the tokens; in reading order.
    private string Words(IEnumerable<Segment> nearestFirst, int window, bool fromEnd)
    {
        var words = new List<string>();
        var total = 0;
        foreach (var segment in nearestFirst)
        {
            var own = segment.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            foreach (var word in fromEnd ? own.Reverse() : own)
            {
                var cost = countTokens(word);
                if (total + cost > window)
                {
                    return Joined(words, fromEnd);
                }

                words.Add(word);
                total += cost;
            }
        }

        return Joined(words, fromEnd);
    }

    private static string Joined(List<string> words, bool fromEnd)
    {
        if (fromEnd)
        {
            words.Reverse();
        }

        return string.Join(' ', words);
    }
}
