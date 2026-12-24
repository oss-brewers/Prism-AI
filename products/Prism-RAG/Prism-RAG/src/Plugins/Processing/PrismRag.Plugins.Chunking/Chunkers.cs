using PrismRag.Abstractions.Documents;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Chunking;

/// <summary>The id of a chunk (design document 05, section 8.1, step 8), as <see cref="Chunk.ComputeId"/> computes it.</summary>
public static class ChunkIdFactory
{
    /// <summary>The id of the chunk of the document with this kind, ordinal and text.</summary>
    public static string Create(DocumentId document, ChunkKind kind, int ordinal, string text) => Chunk.ComputeId(document, kind, ordinal, text);
}

/// <summary>What both chunkers share: counting tokens without a tokenizer, and making a chunk from its segments.</summary>
public static class ChunkText
{
    /// <summary>The input limit of the embedding model when the caller does not say.</summary>
    public const int DefaultEmbeddingInputLimit = 8_192;

    /// <summary>
    /// The tokens of a text when the caller gives no counter: one for every three characters, rounded up, which counts
    /// more than real tokenizers do for most scripts. The ingestion stage passes the embedding model's own counter.
    /// </summary>
    public static int Estimate(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return (text.Length + 2) / 3;
    }

    /// <summary>The longest start of the text that holds no more than the tokens.</summary>
    public static string Prefix(string text, int limit, Func<string, int> countTokens)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(countTokens);
        int low = 0, high = text.Length;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (countTokens(text[..middle]) <= limit)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low > 0 && low < text.Length && char.IsLowSurrogate(text[low]) ? text[..(low - 1)] : text[..low];
    }

    /// <summary>A chunk of the given segments, with its id, positions, pages, heading path and block types.</summary>
    public static Chunk Create(DocumentId document, ChunkKind kind, int ordinal, string text, IReadOnlyList<Segment> from, IReadOnlyList<string> headingPath, int tokens, string? indexText = null)
    {
        ArgumentNullException.ThrowIfNull(from);
        var positions = from.Select(segment => segment.Position).OfType<Position>().Distinct().ToList();
        var chunk = new Chunk
        {
            Id = ChunkIdFactory.Create(document, kind, ordinal, text),
            Kind = kind,
            Ordinal = ordinal,
            Text = text,
            IndexText = indexText,
            HeadingPath = headingPath,
            Positions = positions,
            Pages = [.. positions.Select(position => position.PageIndex + 1).Distinct().Order()],
            ImageId = kind == ChunkKind.Figure ? from[0].ImageId : null,
            TokenCount = tokens,
        };
        chunk.Fields["blockTypes"] = from.Select(segment => segment.BlockType).Distinct().ToList();
        if (kind == ChunkKind.Table && from[0].Html is { } html)
        {
            chunk.Fields["html"] = html;
        }

        return chunk;
    }

    /// <summary>Gives a chunk a warning, added to the list of codes in its <c>warnings</c> field.</summary>
    public static void Warn(Chunk chunk, string code)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        if (chunk.Fields.TryGetValue("warnings", out var given) && given is List<string> codes)
        {
            codes.Add(code);
        }
        else
        {
            chunk.Fields["warnings"] = new List<string> { code };
        }
    }
}

/// <summary>
/// The token chunker of the General template (design document 05, section 8.1): segments split at the delimiters, pieces
/// too large for the embedding model cut further, then merged into chunks of about the target size with the overlap,
/// tables and figures alone; with <c>childDelimiters</c>, every text chunk split into child chunks for search (step 7).
/// </summary>
public sealed class TokenChunker : IChunker
{
    /// <inheritdoc />
    public ChunkerDescriptor Descriptor { get; } = new() { Id = "token", DisplayName = "Token chunker", OptionsSchema = TokenChunkerOptions.Schema };

    /// <inheritdoc />
    public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        var settings = TokenChunkerOptions.From(options.Settings);
        var children = ChildSplitter.From(options.Settings);
        return Chunks(document, options, settings, children, cancellationToken).ToAsyncEnumerable();
    }

    /// <summary>The pieces of the segments: text split at the delimiters, every piece cut further when it is larger than the limit.</summary>
    public static IReadOnlyList<Piece> Pieces(IReadOnlyList<Segment> segments, DelimiterSplitter splitter, int limit, Func<string, int> countTokens)
    {
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(splitter);
        ArgumentNullException.ThrowIfNull(countTokens);
        var pieces = new List<Piece>();
        for (var index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];
            IEnumerable<string> parts = segment.Kind switch
            {
                SegmentKind.Splittable => splitter.Split(segment.Text),
                SegmentKind.Atomic => [segment.Text],
                _ => [],
            };
            if (segment.Kind is SegmentKind.Table or SegmentKind.Figure)
            {
                pieces.Add(new Piece(segment.Text, index, StartsSegment: true, countTokens(segment.Text)));
                continue;
            }

            var first = true;
            foreach (var part in parts)
            {
                var cut = OversizeSplitter.Split(part, limit, countTokens);
                foreach (var text in cut)
                {
                    pieces.Add(new Piece(text, index, first, countTokens(text), Split: cut.Count > 1));
                    first = false;
                }
            }
        }

        return pieces;
    }

    private static IEnumerable<Chunk> Chunks(ParsedDocument document, ChunkerOptions options, TokenChunkerOptions settings, ChildSplitter? children, CancellationToken cancellationToken)
    {
        var count = options.CountTokens ?? ChunkText.Estimate;
        var limit = options.EmbeddingInputLimit ?? ChunkText.DefaultEmbeddingInputLimit;
        var segments = SegmentLinearizer.Linearize(document);
        var pieces = Pieces(segments, DelimiterSplitter.Parse(settings.Delimiters), limit, count);

        // A chunk is never larger than the embedding model takes, whatever the target size says.
        var assembler = new ChunkAssembler(settings with { ChunkSize = Math.Min(settings.ChunkSize, limit) }, count);
        var ordinal = 0;
        foreach (var assembled in assembler.Assemble(segments, pieces))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = assembled.Text.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            var from = assembled.Pieces.Select(piece => piece.Segment).Distinct().Select(index => segments[index]).ToList();
            var headingPath = segments[assembled.OwnPieces.First().Segment].HeadingPath;
            var chunk = ChunkText.Create(options.Document, assembled.Kind, ordinal++, text, from, headingPath, count(text), assembled.IndexText);
            if (assembled.Pieces.Any(piece => piece.Split))
            {
                ChunkText.Warn(chunk, OversizeSplitter.Warning);
            }

            yield return chunk;
            if (children is not null && chunk.Kind == ChunkKind.Text)
            {
                foreach (var child in children.Split(chunk, options.Document, () => ordinal++, count))
                {
                    yield return child;
                }
            }
        }
    }
}

/// <summary>
/// The chunker of the One template (design document 05, section 8.3): the whole document as one chunk. When it is
/// larger than the embedding model takes, what is searched is the longest start of it that fits, and the chunk carries
/// the warning <see cref="Truncated"/>.
/// </summary>
public sealed class OneChunker : IChunker
{
    /// <summary>The code of the warning on a chunk larger than the embedding model takes.</summary>
    public const string Truncated = "chunk.truncated";

    /// <inheritdoc />
    public ChunkerDescriptor Descriptor { get; } = new() { Id = "one", DisplayName = "One chunk per document" };

    /// <inheritdoc />
    public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        return Chunks(document, options, cancellationToken).ToAsyncEnumerable();
    }

    private static IEnumerable<Chunk> Chunks(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var count = options.CountTokens ?? ChunkText.Estimate;
        var limit = options.EmbeddingInputLimit ?? ChunkText.DefaultEmbeddingInputLimit;
        var segments = SegmentLinearizer.Linearize(document);
        var text = string.Join('\n', segments.Select(segment => segment.Text.Trim())).Trim();
        if (text.Length == 0)
        {
            yield break;
        }

        var tokens = count(text);
        var chunk = ChunkText.Create(options.Document, ChunkKind.Whole, 0, text, segments, [], tokens, tokens > limit ? ChunkText.Prefix(text, limit, count) : null);
        if (tokens > limit)
        {
            ChunkText.Warn(chunk, Truncated);
        }

        yield return chunk;
    }
}
