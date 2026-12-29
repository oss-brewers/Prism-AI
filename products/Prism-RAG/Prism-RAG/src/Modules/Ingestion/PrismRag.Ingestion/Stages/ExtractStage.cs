using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Contracts;

namespace PrismRag.Ingestion.Stages;

/// <summary>Where an extraction's items go in the chunks of a document (L06, section 2; C4.7).</summary>
internal static class ExtractionTargets
{
    public const string ClaimDroppedWarning = "extract.claim_not_found";

    /// <summary>
    /// Writes an extraction's items into a document's chunks: <c>metadata</c> into every chunk's metadata field, as the
    /// metadata enricher did; <c>record</c> as records of kind <c>x_&lt;kind&gt;</c>; <c>claims</c> as claim records whose
    /// quote is found, after whitespace normalisation, in the chunk it names (others are dropped with a warning). The
    /// targets <c>graph</c>, <c>memory</c> and <c>artifact:&lt;kind&gt;</c> are their consumers' (C4.8), and are returned.
    /// </summary>
    public static (List<Chunk> Chunks, List<StageWarning> Warnings, List<ExtractionOutcome> Kept) Apply(IReadOnlyList<ExtractionOutcome> outcomes, IReadOnlyList<Chunk> chunks, DocumentId document)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        ArgumentNullException.ThrowIfNull(chunks);
        var result = chunks.ToList();
        var warnings = new List<StageWarning>();
        var kept = new List<ExtractionOutcome>();
        var ordinal = result.Count == 0 ? 0 : result.Max(chunk => chunk.Ordinal) + 1;
        foreach (var outcome in outcomes)
        {
            switch (outcome.Target)
            {
                case "metadata":
                    foreach (var item in outcome.Items.Where(item => item.Value is JsonObject))
                    {
                        foreach (var chunk in result.Where(chunk => chunk.Kind != ChunkKind.Child))
                        {
                            var merged = chunk.Fields.GetValueOrDefault("metadata") is Dictionary<string, object?> existing
                                ? new Dictionary<string, object?>(existing, StringComparer.Ordinal)
                                : chunk.Fields.GetValueOrDefault("metadata") is JsonElement { ValueKind: JsonValueKind.Object } element
                                    ? element.EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value.Clone(), StringComparer.Ordinal)
                                    : new Dictionary<string, object?>(StringComparer.Ordinal);
                            foreach (var (name, value) in (JsonObject)item.Value)
                            {
                                if (value is not null)
                                {
                                    merged[name] = JsonSerializer.SerializeToElement(value);
                                }
                            }

                            chunk.Fields["metadata"] = merged;
                        }
                    }

                    break;
                case "record":
                    foreach (var item in outcome.Items)
                    {
                        var text = item.Value["text"]?.GetValue<string>() ?? item.Value.ToJsonString();
                        result.Add(Record(document, ChunkKind.Record, ordinal++, text, Pages(result, item.Sources), new Dictionary<string, object?>
                        {
                            ["recordKind"] = "x_" + (outcome.Kind ?? "item"),
                            ["metadata"] = JsonSerializer.SerializeToElement(item.Value),
                            ["template"] = outcome.Template,
                        }));
                    }

                    break;
                case "claims":
                    foreach (var item in outcome.Items)
                    {
                        var statement = item.Value["statement"]?.GetValue<string>() ?? string.Empty;
                        var quote = item.Value["quote"]?.GetValue<string>() ?? string.Empty;
                        var source = result.FirstOrDefault(chunk => item.Sources.Contains(chunk.Id) && Contains(chunk.Text, quote));
                        if (source is null || quote.Length == 0)
                        {
                            warnings.Add(new StageWarning(ClaimDroppedWarning, $"A claim of '{outcome.Template}' was dropped: its quote is not in the source it names."));
                            continue;
                        }

                        result.Add(Record(document, ChunkKind.Claim, ordinal++, statement, source.Pages, new Dictionary<string, object?>
                        {
                            ["quote"] = quote,
                            ["source"] = source.Id,
                            ["template"] = outcome.Template,
                        }));
                    }

                    break;
                default:
                    kept.Add(outcome);
                    break;
            }

            warnings.AddRange(outcome.Warnings.Select(warning => new StageWarning(warning.Code, warning.Message)));
        }

        return (result, warnings, kept);
    }

    /// <summary>Whether a text holds a quote, compared with whitespace collapsed.</summary>
    public static bool Contains(string text, string quote) =>
        quote.Length > 0 && TextNormalisation.Normalise(text).Contains(TextNormalisation.Normalise(quote), StringComparison.Ordinal);

    private static Chunk Record(DocumentId document, ChunkKind kind, int ordinal, string text, IReadOnlyList<int> pages, Dictionary<string, object?> fields) => new()
    {
        Id = Chunk.ComputeId(document, kind, ordinal, text),
        Kind = kind,
        Ordinal = ordinal,
        Text = text,
        Pages = pages,
        Fields = fields,
    };

    private static IReadOnlyList<int> Pages(IReadOnlyList<Chunk> chunks, IReadOnlyList<string> sources) =>
        [.. chunks.Where(chunk => sources.Contains(chunk.Id)).SelectMany(chunk => chunk.Pages).Distinct().Order()];
}

/// <summary>
/// The extract stage (L05, section 4.4; L06, section 1; C4.7), between <c>enrich</c> and <c>index</c>: each extraction
/// template the document's ingestion template names runs over its chunks through <see cref="IExtractionService"/>, and its
/// items are written through their target. A failure of a template marked <c>required</c>, or with <c>onInvalid: fail</c>,
/// fails the stage; any other failure is a warning, and the chunks go on without that template's items.
/// </summary>
internal sealed class ExtractStage : IIngestionStage
{
    public const string ResultName = "chunks.jsonl";

    public const string FailedWarning = "extract.failed";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public string NodeType => IngestionStageTypes.Extractor;

    public async ValueTask<StageOutcome> RunAsync(StageExecution execution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        var handoff = execution.RequiredHandoff;
        var references = execution.Config.ValueKind == JsonValueKind.Object && execution.Config.TryGetProperty("templates", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(reference => reference.GetString()).OfType<string>().ToList()
            : [];
        if (handoff.Chunks is null || references.Count == 0)
        {
            return new StageOutcome(handoff);
        }

        var workspace = WorkspaceScope.CurrentWorkspace ?? throw new InvalidOperationException("A pipeline runs in a workspace scope.");
        var services = execution.Services;
        var store = new StageResultStore(services.GetRequiredService<IBlobStore>());
        var key = StageResultStore.Key(handoff.ChunksHash ?? string.Empty, "extractor", typeof(ExtractStage).Assembly.GetName().Version?.ToString(), execution.Config.GetRawText());
        var location = StageResultStore.Location(workspace, handoff.Document, "extract", key, ResultName);
        var warnings = new List<StageWarning>();
        var reused = await store.ExistsAsync(location, cancellationToken).ConfigureAwait(false);
        string hash;
        if (reused)
        {
            hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(await store.ReadAsync(location, null, cancellationToken).ConfigureAwait(false)));
        }
        else
        {
            var chunks = ChunkStage.ReadChunks(await store.ReadAsync(BlobKey.Parse(handoff.Chunks), handoff.ChunksHash, cancellationToken).ConfigureAwait(false)).ToList();
            var extraction = services.GetRequiredService<IExtractionService>();
            // A test run keeps nothing: its sample is no document, and its results go with it.
            IExtractionCache? cache = handoff.Test ? null : new StageExtractionCache(services.GetRequiredService<IEnrichmentCache>());
            var schema = execution.Config.TryGetProperty("metadataSchema", out var metadata) && metadata.ValueKind == JsonValueKind.Object ? JsonNode.Parse(metadata.GetRawText()) as JsonObject : null;
            var sources = chunks.Where(chunk => chunk.Kind != ChunkKind.Child && (chunk.IndexText ?? chunk.Text).Trim().Length > 0)
                .Select(chunk => new ExtractionSource(chunk.Id, chunk.IndexText ?? chunk.Text) { Pages = chunk.Pages, HeadingPath = chunk.HeadingPath, Kind = KindOf(chunk.Kind) })
                .ToList();
            var outcomes = new List<ExtractionOutcome>();
            foreach (var reference in references)
            {
                var request = new ExtractionRequest(reference, sources)
                {
                    DocumentName = handoff.FileName,
                    ResourceId = handoff.Document.ToString(),
                    Cache = cache,
                    Now = handoff.StartedAt ?? DateTimeOffset.UnixEpoch,
                    Schema = reference.StartsWith("builtin/metadata-fields", StringComparison.Ordinal) ? schema : null,
                };
                var outcome = await extraction.ExtractAsync(request, cancellationToken).ConfigureAwait(false);
                if (outcome.IsFailure)
                {
                    if (outcome.Error.Code == ExtractionErrorCodes.Failed)
                    {
                        throw new PermanentPortException(outcome.Error.Message);
                    }

                    warnings.Add(new StageWarning(FailedWarning, $"The extraction '{reference}' did not run: {outcome.Error.Message}"));
                    continue;
                }

                outcomes.Add(outcome.Value);
            }

            var (written, targetWarnings, _) = ExtractionTargets.Apply(outcomes, chunks, handoff.Document);
            warnings.AddRange(targetWarnings);
            using var lines = new MemoryStream();
            foreach (var chunk in written)
            {
                await JsonSerializer.SerializeAsync(lines, chunk, _json, cancellationToken).ConfigureAwait(false);
                lines.WriteByte((byte)'\n');
            }

            hash = await store.WriteAsync(location, lines.ToArray(), cancellationToken).ConfigureAwait(false);
        }

        return new StageOutcome(handoff with
        {
            Chunks = location.ToString(),
            ChunksHash = hash,
            Warnings = [.. handoff.Warnings, .. warnings],
        })
        { Reused = reused, Key = key };
    }

    private static string KindOf(ChunkKind kind) => kind switch
    {
        ChunkKind.Table => "table",
        ChunkKind.QuestionAnswer => "qa",
        ChunkKind.Whole => "whole",
        ChunkKind.Record => "record",
        _ => "text",
    };

    /// <summary>The enrichment cache, under the <c>x:</c> keys the extraction runner makes.</summary>
    private sealed class StageExtractionCache(IEnrichmentCache cache) : IExtractionCache
    {
        public Task<string?> GetAsync(string key, CancellationToken cancellationToken) => cache.GetAsync(key, cancellationToken);

        public Task PutAsync(string key, string value, CancellationToken cancellationToken) => cache.PutAsync(key, value, null, cancellationToken);
    }
}
