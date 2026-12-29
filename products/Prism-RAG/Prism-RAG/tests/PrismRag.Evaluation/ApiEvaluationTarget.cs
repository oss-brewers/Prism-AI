using System.Net.Http.Headers;
using System.Text.Json;
using PrismRag.Client;

namespace PrismRag.Evaluation;

/// <summary>An answer to evaluate: its text without markers, its citations with their passages, and the passages it was given.</summary>
/// <param name="Text">The answer.</param>
/// <param name="Citations">Its cited spans.</param>
/// <param name="Supplied">The passages retrieval supplied for it.</param>
public sealed record EvaluatedAnswer(string Text, IReadOnlyList<Citation> Citations, IReadOnlyList<string> Supplied)
{
    /// <summary>The tokens the answer's model call reported, input and output, for the run's cost.</summary>
    public long Tokens { get; init; }
}

/// <summary>What an evaluation runs against: the corpus prepared once, then retrieval and answers.</summary>
public interface IEvaluationTarget
{
    /// <summary>The assistant's fixed answer when retrieval finds nothing.</summary>
    string EmptyResponse { get; }

    /// <summary>Ingests the corpus, unless it was ingested before with the same hash; true when it ingested now.</summary>
    Task<bool> PrepareAsync(Corpus corpus, CancellationToken cancellationToken);

    /// <summary>The first k passages retrieval returns for the question.</summary>
    Task<IReadOnlyList<RetrievedPassage>> RetrieveAsync(string question, int k, CancellationToken cancellationToken);

    /// <summary>The assistant's answer to the question.</summary>
    Task<EvaluatedAnswer> AnswerAsync(string question, CancellationToken cancellationToken);
}

/// <summary>
/// The platform as a client sees it: the corpus is uploaded to a dataset named by its hash, parsed and indexed; retrieval
/// is the retrieval route and answers the answer route (C5.9), under the strategy or template the run names, if any. A
/// dataset whose name carries the corpus's hash is the corpus ingested before, and is reused.
/// </summary>
/// <param name="client">A signed-in client in the workspace to evaluate in.</param>
/// <param name="timeProvider">The clock of the waits.</param>
/// <param name="strategy">The retrieval strategy the run evaluates; the dataset's default when null.</param>
/// <param name="template">The retrieval template the run evaluates; none when null.</param>
public sealed class ApiEvaluationTarget(PrismRagClient client, TimeProvider timeProvider, string? strategy = null, string? template = null) : IEvaluationTarget
{
    /// <summary>The most files one upload request takes.</summary>
    public const int UploadBatch = 30;

    /// <summary>How long the corpus may take to parse and index.</summary>
    public static TimeSpan IngestionLimit { get; } = TimeSpan.FromMinutes(10);

    private string _dataset = string.Empty;
    private Dictionary<string, string> _names = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string EmptyResponse => ExtractiveChatClient.Decline;

    /// <summary>The name of the dataset a corpus is ingested into.</summary>
    public static string DatasetName(string hash) => $"Evaluation corpus {hash[..12]}";

    /// <inheritdoc />
    public async Task<bool> PrepareAsync(Corpus corpus, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(corpus);
        var name = DatasetName(corpus.Hash());
        var datasets = await GetAsync("api/v1/datasets?limit=200", cancellationToken).ConfigureAwait(false);
        var existing = datasets.GetProperty("items").EnumerateArray().FirstOrDefault(item => item.GetProperty("name").GetString() == name);
        var ingested = existing.ValueKind == JsonValueKind.Undefined;
        if (ingested)
        {
            var created = await SendAsync(HttpMethod.Post, "api/v1/datasets", new { name, language = corpus.Language }, cancellationToken).ConfigureAwait(false);
            _dataset = created.GetProperty("id").GetString()!;
            foreach (var batch in corpus.Documents.Chunk(UploadBatch))
            {
                await UploadAsync(batch, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            _dataset = existing.GetProperty("id").GetString()!;
        }

        _names = await SettledAsync(corpus.Documents.Count, cancellationToken).ConfigureAwait(false);
        return ingested;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RetrievedPassage>> RetrieveAsync(string question, int k, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Post, "api/v1/retrieval", new { question, datasets = new[] { _dataset }, strategy, template, settings = new { topN = k, rerankCandidates = Math.Max(64, k) } }, cancellationToken).ConfigureAwait(false);
        return [.. response.GetProperty("chunks").EnumerateArray().Select(chunk => new RetrievedPassage(_names.GetValueOrDefault(chunk.GetProperty("document").GetString()!, string.Empty), chunk.GetProperty("text").GetString() ?? string.Empty))];
    }

    /// <inheritdoc />
    public async Task<EvaluatedAnswer> AnswerAsync(string question, CancellationToken cancellationToken)
    {
        var answer = await SendAsync(HttpMethod.Post, "api/v1/answers", new { question, datasets = new[] { _dataset }, strategy, template, stream = false, answer = new { emptyResponse = EmptyResponse } }, cancellationToken).ConfigureAwait(false);
        var passages = answer.GetProperty("sources").EnumerateArray().ToDictionary(source => source.GetProperty("id").GetInt32(), source => source.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString()! : string.Empty);
        var citations = answer.GetProperty("citations").EnumerateArray()
            .Select(citation => new Citation(citation.GetProperty("start").GetInt32(), citation.GetProperty("end").GetInt32(), [.. citation.GetProperty("sources").EnumerateArray().Select(source => passages.GetValueOrDefault(source.GetInt32(), string.Empty))]))
            .ToList();

        // The passages the model was given are those retrieval returns for the question under the run's strategy.
        var supplied = await RetrieveAsync(question, 8, cancellationToken).ConfigureAwait(false);
        var tokens = answer.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object ? usage.GetProperty("inputTokens").GetInt64() + usage.GetProperty("outputTokens").GetInt64() : 0;
        return new EvaluatedAnswer(answer.GetProperty("text").GetString() ?? string.Empty, citations, [.. supplied.Select(passage => passage.Text)]) { Tokens = tokens };
    }

    private async Task UploadAsync(IEnumerable<string> files, CancellationToken cancellationToken)
    {
        using var body = new MultipartFormDataContent();
        foreach (var file in files)
        {
            var content = new ByteArrayContent(await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            body.Add(content, "files", Path.GetFileName(file));
        }

        using var response = await client.Http.PostAsync(new Uri($"api/v1/datasets/{_dataset}/documents?autoParse=true", UriKind.Relative), body, cancellationToken).ConfigureAwait(false);
        await EnsureAsync(response, cancellationToken).ConfigureAwait(false);
    }

    // Waits until every document has parsed, and answers their file names by id; a document that failed fails the run.
    private async Task<Dictionary<string, string>> SettledAsync(int count, CancellationToken cancellationToken)
    {
        var until = timeProvider.GetUtcNow() + IngestionLimit;
        while (true)
        {
            var documents = (await GetAsync($"api/v1/datasets/{_dataset}/documents?limit=200", cancellationToken).ConfigureAwait(false)).GetProperty("items").EnumerateArray().ToList();
            var statuses = documents.Select(document => document.GetProperty("status").GetString()).ToList();
            if (statuses.Contains("failed"))
            {
                var failed = documents.Where(document => document.GetProperty("status").GetString() == "failed").Select(document => document.GetProperty("name").GetString());
                throw new InvalidOperationException($"The corpus did not ingest: {string.Join(", ", failed)} failed.");
            }

            if (documents.Count >= count && statuses.All(status => status == "succeeded"))
            {
                return documents.ToDictionary(document => document.GetProperty("id").GetString()!, document => document.GetProperty("name").GetString()!, StringComparer.Ordinal);
            }

            if (timeProvider.GetUtcNow() > until)
            {
                throw new TimeoutException($"The corpus did not ingest within {IngestionLimit}: {string.Join(", ", statuses.GroupBy(status => status).Select(group => $"{group.Count()} {group.Key}"))}.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }


    private async Task<JsonElement> GetAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await client.Http.GetAsync(new Uri(path, UriKind.Relative), cancellationToken).ConfigureAwait(false);
        return await EnsureAsync(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = JsonContent.Create(body) };
        using var response = await client.Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return await EnsureAsync(response, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<JsonElement> EnsureAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{(int)response.StatusCode} from {response.RequestMessage?.RequestUri}: {text}", null, response.StatusCode);
        }

        return text.Length == 0 ? default : JsonElement.Parse(text).Clone();
    }
}
