using System.Runtime.CompilerServices;
using System.Text;
using PrismRag.Abstractions.Models;

namespace PrismRag.Testing.Models;

/// <summary>
/// A reranker without a model. Unless a test scripts the scores, a document scores the share of the query's
/// tokens it holds, so a document about the query outranks one that is not, the same way on every run.
/// </summary>
public sealed class ScriptedReranker : IReranker
{
    private readonly Queue<IReadOnlyList<double>> _scripted = new();

    /// <summary>The requests the reranker received: the query and the documents.</summary>
    public IList<(string Query, IReadOnlyList<string> Documents)> Requests { get; } = [];

    /// <summary>Scripts the scores of the next request, one for every document in order.</summary>
    public ScriptedReranker Score(params double[] scores)
    {
        ArgumentNullException.ThrowIfNull(scores);
        _scripted.Enqueue([.. scores]);
        return this;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<RerankScore>> RerankAsync(
        string query,
        IReadOnlyList<string> documents,
        RerankOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(documents);
        cancellationToken.ThrowIfCancellationRequested();

        Requests.Add((query, [.. documents]));

        IReadOnlyList<double> scores;
        if (_scripted.TryDequeue(out var scripted))
        {
            scores = scripted.Count == documents.Count
                ? scripted
                : throw new ScriptedModelException($"The script holds {scripted.Count} score(s) for a request with {documents.Count} document(s).");
        }
        else
        {
            var queryTokens = HashEmbeddingGenerator.Tokens(query).ToHashSet(StringComparer.Ordinal);
            scores = [.. documents.Select(document => Overlap(queryTokens, document))];
        }

        IEnumerable<RerankScore> ranked = scores.Select((score, index) => new RerankScore(index, score));
        if (options?.TopN is { } topN)
        {
            ranked = ranked.OrderByDescending(score => score.Score).ThenBy(score => score.Index).Take(topN);
        }

        return Task.FromResult<IReadOnlyList<RerankScore>>([.. ranked]);
    }

    private static double Overlap(HashSet<string> queryTokens, string document)
    {
        if (queryTokens.Count == 0)
        {
            return 0;
        }

        var documentTokens = HashEmbeddingGenerator.Tokens(document).ToHashSet(StringComparer.Ordinal);
        return (double)queryTokens.Count(documentTokens.Contains) / queryTokens.Count;
    }
}

/// <summary>
/// A transcriber without a model. Unless a test scripts the transcripts, the audio is read as UTF-8 text,
/// so a test "records" speech by writing the words into the stream.
/// </summary>
public sealed class ScriptedSpeechToText : ISpeechToText
{
    private readonly Queue<Transcript> _scripted = new();

    /// <summary>The number of recordings that were transcribed.</summary>
    public int RequestCount { get; private set; }

    /// <summary>Scripts the transcript of the next recording.</summary>
    public ScriptedSpeechToText Reply(Transcript transcript)
    {
        ArgumentNullException.ThrowIfNull(transcript);
        _scripted.Enqueue(transcript);
        return this;
    }

    /// <summary>Scripts the text of the next recording.</summary>
    public ScriptedSpeechToText Reply(string text) => Reply(new Transcript(text));

    /// <inheritdoc />
    public async Task<Transcript> TranscribeAsync(Stream audio, TranscriptionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audio);
        RequestCount++;

        if (_scripted.TryDequeue(out var scripted))
        {
            return scripted;
        }

        using var reader = new StreamReader(audio, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        return new Transcript(text, options?.Language);
    }
}

/// <summary>A synthesiser without a model: the "audio" is the UTF-8 bytes of the text, in chunks of a fixed size.</summary>
public sealed class ScriptedTextToSpeech(int chunkSize = 16) : ITextToSpeech
{
    private readonly int _chunkSize = chunkSize > 0 ? chunkSize : throw new ArgumentOutOfRangeException(nameof(chunkSize));

    /// <summary>The texts that were synthesised, in order.</summary>
    public IList<string> Requests { get; } = [];

    /// <inheritdoc />
    public async IAsyncEnumerable<AudioChunk> SynthesizeAsync(
        string text,
        SpeechOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        Requests.Add(text);

        var bytes = Encoding.UTF8.GetBytes(text);
        var mediaType = options?.MediaType ?? "audio/x-scripted";
        for (var offset = 0; offset < bytes.Length; offset += _chunkSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return new AudioChunk(bytes.AsMemory(offset, Math.Min(_chunkSize, bytes.Length - offset)), mediaType);
        }
    }
}
