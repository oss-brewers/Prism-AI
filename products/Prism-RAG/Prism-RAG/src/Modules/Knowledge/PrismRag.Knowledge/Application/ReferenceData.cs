using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Functions;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// The rows of the tenant's table datasets, for the functions that look things up (L06, section 4.4; C4.5): only the rows
/// of each document's active generation, compared after <c>text.normalise</c>. The generation key is the highest active
/// generation and the number of documents, so it changes when the dataset's content does.
/// </summary>
internal sealed class ReferenceData(KnowledgeDbContext context) : IReferenceData
{
    /// <summary>The most rows a lookup reads: a reference table is small.</summary>
    public const int MaximumRows = 50_000;

    private readonly ConcurrentDictionary<string, string> _keys = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<JsonObject>> LookupAsync(string dataset, string column, JsonNode value, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(value);
        if (await DatasetAsync(dataset, cancellationToken).ConfigureAwait(false) is not { } id)
        {
            return [];
        }

        var wanted = Normal(JsonSerializer.SerializeToElement(value));
        var rows = await (from row in context.DatasetRows.AsNoTracking()
                          join document in context.Documents.AsNoTracking() on row.DocumentId equals document.Id
                          where row.DatasetId == id && row.Generation == document.ActiveGeneration
                          orderby row.DocumentId, row.RowIndex
                          select row.Fields).Take(MaximumRows).ToListAsync(cancellationToken).ConfigureAwait(false);
        _keys[dataset] = await KeyAsync(id, cancellationToken).ConfigureAwait(false);
        return [.. rows.Where(fields => fields.TryGetValue(column, out var field) && Normal(field) == wanted).Take(limit)
            .Select(fields => new JsonObject([.. fields.Select(field => KeyValuePair.Create(field.Key, JsonNode.Parse(field.Value.GetRawText())))]))];
    }

    /// <inheritdoc />
    public string GenerationKey(string dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        if (_keys.TryGetValue(dataset, out var known))
        {
            return known;
        }

        // A caller that keys a step before looking anything up reads the key now.
        var id = DatasetAsync(dataset, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        return id is null ? "none" : _keys[dataset] = KeyAsync(id.Value, CancellationToken.None).GetAwaiter().GetResult();
    }

    private async Task<string> KeyAsync(DatasetId dataset, CancellationToken cancellationToken)
    {
        var documents = context.Documents.AsNoTracking().Where(document => document.DatasetId == dataset && document.ActiveGeneration > 0);
        var count = await documents.CountAsync(cancellationToken).ConfigureAwait(false);
        var highest = count == 0 ? 0 : await documents.MaxAsync(document => document.ActiveGeneration, cancellationToken).ConfigureAwait(false);
        var newest = count == 0 ? DateTimeOffset.MinValue : await documents.MaxAsync(document => document.UpdatedAt, cancellationToken).ConfigureAwait(false);
        return string.Create(CultureInfo.InvariantCulture, $"{dataset}:{highest}:{count}:{newest.UtcTicks}");
    }

    private async ValueTask<DatasetId?> DatasetAsync(string nameOrId, CancellationToken cancellationToken)
    {
        var live = context.Datasets.Live().AsNoTracking();
        var found = DatasetId.TryParse(nameOrId, out var id)
            ? await live.Where(candidate => candidate.Id == id).Select(candidate => (DatasetId?)candidate.Id).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : await live.Where(candidate => candidate.NameKey == Dataset.Normalise(nameOrId)).Select(candidate => (DatasetId?)candidate.Id).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return found;
    }

    private static string Normal(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => TextNormalisation.Normalise(value.GetString()!),
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        _ => value.GetRawText(),
    };
}
