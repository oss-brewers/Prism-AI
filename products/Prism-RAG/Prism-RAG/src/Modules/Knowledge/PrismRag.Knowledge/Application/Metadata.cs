using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// The metadata of a dataset's documents (FR-DS-011, 012): the union of the fields its enrichment generates and its
/// documents hold, with their values counted; values set or taken away per document or in bulk; and fields added,
/// renamed, changed and deleted. Every change reaches the records of the documents' active generations, which metadata
/// filters read (design document 06, section 4).
/// </summary>
internal sealed class MetadataCatalog(KnowledgeDbContext context, ISearchIndexProvider search, TimeProvider timeProvider)
{
    /// <summary>The most documents one change may name.</summary>
    public const int MaximumDocuments = 500;

    /// <summary>The most values of a field the summary counts.</summary>
    public const int MaximumValues = 50;

    /// <summary>The union of the dataset's metadata fields, with the documents that hold each and its most frequent values.</summary>
    public async Task<Result<MetadataSummary>> SummaryAsync(DatasetId datasetId, CancellationToken cancellationToken)
    {
        if (await Datasets.FindAsync(context, datasetId, cancellationToken).ConfigureAwait(false) is not { } dataset)
        {
            return Datasets.NotFound;
        }

        var held = await context.Documents.AsNoTracking().Where(document => document.DatasetId == datasetId).Select(document => document.Metadata).ToListAsync(cancellationToken).ConfigureAwait(false);
        var configured = (dataset.Settings.MetadataFields ?? []).ToDictionary(field => field.Name, StringComparer.Ordinal);
        var builtIn = dataset.Settings.BuiltInMetadata ?? [];
        var names = configured.Keys.Concat(builtIn).Concat(held.SelectMany(metadata => metadata.Keys)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var fields = new List<MetadataFieldSummary>();
        foreach (var name in names)
        {
            var values = held.Where(metadata => metadata.TryGetValue(name, out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)).Select(metadata => metadata[name]).ToList();
            var counts = values.SelectMany(Items).GroupBy(text => text, StringComparer.Ordinal)
                .Select(group => new MetadataValueCount(group.Key, group.Count()))
                .OrderByDescending(count => count.Count).ThenBy(count => count.Value, StringComparer.Ordinal).Take(MaximumValues).ToList();
            var type = configured.TryGetValue(name, out var definition) ? definition.Type : builtIn.Contains(name, StringComparer.Ordinal) ? (name == "update_time" ? "date" : "text") : TypeOf(values);
            fields.Add(new MetadataFieldSummary(name, type, definition?.Description, definition is not null || builtIn.Contains(name, StringComparer.Ordinal), values.Count, counts));
        }

        return new MetadataSummary(held.Count, fields);
    }

    /// <summary>Gives documents of the dataset the values given and takes the fields named from them, and their records likewise.</summary>
    public async Task<Result<MetadataUpdateResponse>> UpdateAsync(DatasetId datasetId, MetadataUpdateRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var set = request.Set ?? new Dictionary<string, JsonElement>();
        var remove = request.Remove ?? [];
        var problems = new List<KeyValuePair<string, string>>();
        if (request.DocumentIds is not { Count: > 0 and <= MaximumDocuments })
        {
            problems.Add(new("documentIds", $"Name one to {MaximumDocuments} documents."));
        }

        if (set.Count == 0 && remove.Count == 0)
        {
            problems.Add(new("set", "Give values to set, or fields to remove."));
        }

        if (set.Keys.Concat(remove).Any(name => !IsName(name)) || set.Keys.Intersect(remove, StringComparer.Ordinal).Any())
        {
            problems.Add(new("set", "Name each field with letters, digits and underscores, and do not both set and remove one."));
        }

        if (problems.Count > 0)
        {
            return new ValidationError(problems, KnowledgeErrors.MetadataInvalid);
        }

        if (await Datasets.FindAsync(context, datasetId, cancellationToken).ConfigureAwait(false) is not { } dataset)
        {
            return Datasets.NotFound;
        }

        var wanted = request.DocumentIds.Distinct().ToList();
        var documents = await context.Documents.Where(document => document.DatasetId == datasetId && wanted.Contains(document.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        var changed = documents.Where(document => document.ChangeMetadata(set, remove, now)).ToList();
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var document in changed)
        {
            await PropagateAsync(dataset, document, metadata => Changed(metadata, set, remove), cancellationToken).ConfigureAwait(false);
        }

        return new MetadataUpdateResponse(documents.Count, [.. wanted.Except(documents.Select(document => document.Id))]);
    }

    /// <summary>Adds a field the dataset's enrichment generates (FR-DS-012).</summary>
    public async Task<Result<MetadataFieldSummary>> AddFieldAsync(DatasetId datasetId, MetadataFieldDefinition field, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (await Datasets.FindAsync(context, datasetId, cancellationToken).ConfigureAwait(false) is not { } dataset)
        {
            return Datasets.NotFound;
        }

        var enrichment = EnrichmentOf(dataset.Settings);
        if ((enrichment.MetadataFields ?? []).Any(existing => existing.Name == field.Name))
        {
            return new ValidationError([new("name", $"The dataset has a field {field.Name} already.")], KnowledgeErrors.MetadataInvalid);
        }

        var saved = await SaveFieldsAsync(dataset, enrichment with { MetadataFields = [.. enrichment.MetadataFields ?? [], field] }, cancellationToken).ConfigureAwait(false);
        return saved.IsFailure ? saved.Error : new MetadataFieldSummary(field.Name, field.Type, field.Description, true, 0, []);
    }

    /// <summary>
    /// Changes a field: a new name moves every document's value, and its records', to it; a new type, description or set of
    /// values changes what the enrichment generates, which only a configured field has.
    /// </summary>
    public async Task<Result<MetadataSummary>> UpdateFieldAsync(DatasetId datasetId, string name, MetadataFieldUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (await Datasets.FindAsync(context, datasetId, cancellationToken).ConfigureAwait(false) is not { } dataset)
        {
            return Datasets.NotFound;
        }

        var enrichment = EnrichmentOf(dataset.Settings);
        var fields = (enrichment.MetadataFields ?? []).ToList();
        var definition = fields.FirstOrDefault(field => field.Name == name);
        var builtIn = EnrichmentRules.BuiltIn.Contains(name, StringComparer.Ordinal);
        var documents = await context.Documents.Where(document => document.DatasetId == datasetId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var holders = documents.Where(document => document.Metadata.ContainsKey(name)).ToList();
        if (definition is null && holders.Count == 0 && !(builtIn && (enrichment.BuiltInMetadata ?? []).Contains(name, StringComparer.Ordinal)))
        {
            return FieldNotFound(name);
        }

        if (update.Name is { } renamed && renamed != name)
        {
            if (builtIn || !IsName(renamed) || EnrichmentRules.BuiltIn.Contains(renamed, StringComparer.Ordinal))
            {
                return new ValidationError([new("name", "A built-in field keeps its name; another takes a name of letters, digits and underscores that is not built in.")], KnowledgeErrors.MetadataInvalid);
            }

            if (fields.Any(field => field.Name == renamed) || documents.Any(document => document.Metadata.ContainsKey(renamed)))
            {
                return new ValidationError([new("name", $"The dataset has a field {renamed} already.")], KnowledgeErrors.MetadataInvalid);
            }
        }

        if ((update.Type ?? update.Description ?? (object?)update.Values) is not null && definition is null)
        {
            return new ValidationError([new("type", "Only a field the dataset's enrichment generates has a type, a description and values to change; add it first.")], KnowledgeErrors.MetadataInvalid);
        }

        var target = update.Name ?? name;
        if (definition is not null)
        {
            fields[fields.IndexOf(definition)] = new MetadataFieldDefinition(target, update.Type ?? definition.Type, update.Description ?? definition.Description, update.Values ?? definition.Values);
            var saved = await SaveFieldsAsync(dataset, enrichment with { MetadataFields = fields }, cancellationToken).ConfigureAwait(false);
            if (saved.IsFailure)
            {
                return saved.Error;
            }
        }

        if (target != name)
        {
            await MoveAsync(dataset, holders, metadata => Renamed(metadata, name, target), cancellationToken).ConfigureAwait(false);
        }

        return await SummaryAsync(datasetId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes a field: the enrichment no longer generates it, and every document and record loses its value.</summary>
    public async Task<Result> DeleteFieldAsync(DatasetId datasetId, string name, CancellationToken cancellationToken)
    {
        if (await Datasets.FindAsync(context, datasetId, cancellationToken).ConfigureAwait(false) is not { } dataset)
        {
            return Datasets.NotFound;
        }

        var enrichment = EnrichmentOf(dataset.Settings);
        var configured = (enrichment.MetadataFields ?? []).Any(field => field.Name == name);
        var builtIn = (enrichment.BuiltInMetadata ?? []).Contains(name, StringComparer.Ordinal);
        var holders = await context.Documents.Where(document => document.DatasetId == datasetId).ToListAsync(cancellationToken).ConfigureAwait(false);
        holders = [.. holders.Where(document => document.Metadata.ContainsKey(name))];
        if (!configured && !builtIn && holders.Count == 0)
        {
            return FieldNotFound(name);
        }

        if (configured || builtIn)
        {
            var saved = await SaveFieldsAsync(dataset, enrichment with
            {
                MetadataFields = [.. (enrichment.MetadataFields ?? []).Where(field => field.Name != name)],
                BuiltInMetadata = [.. (enrichment.BuiltInMetadata ?? []).Where(field => field != name)],
            }, cancellationToken).ConfigureAwait(false);
            if (saved.IsFailure)
            {
                return saved.Error;
            }
        }

        await MoveAsync(dataset, holders, metadata => Changed(metadata, new Dictionary<string, JsonElement>(), [name]), cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    private static Error FieldNotFound(string name) => Error.NotFound(KnowledgeErrors.MetadataFieldNotFound, $"The dataset has no metadata field {name}.");

    private static bool IsName(string name) => name.Length is > 0 and <= 64 && (char.IsAsciiLetter(name[0]) || name[0] == '_') && name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');

    // The values of a field as the summary counts them: each item of a list on its own.
    private static IEnumerable<string> Items(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => value.EnumerateArray().SelectMany(Items),
        JsonValueKind.String => [value.GetString()!],
        JsonValueKind.Null or JsonValueKind.Undefined => [],
        _ => [value.GetRawText()],
    };

    // The type the values of a field not configured have: one kind of value throughout, or text.
    private static string TypeOf(List<JsonElement> values)
    {
        var kinds = values.Select(value => value.ValueKind switch
        {
            JsonValueKind.Number => "number",
            JsonValueKind.True or JsonValueKind.False => "boolean",
            JsonValueKind.Array => "list",
            JsonValueKind.String when DateTime.TryParseExact(value.GetString(), ["yyyy-MM-dd", "O"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _) => "date",
            _ => "text",
        }).Distinct(StringComparer.Ordinal).ToList();
        return kinds.Count == 1 ? kinds[0] : "text";
    }

    private static Dictionary<string, JsonElement> Changed(IReadOnlyDictionary<string, JsonElement> metadata, IReadOnlyDictionary<string, JsonElement> set, IReadOnlyList<string> remove)
    {
        var changed = new Dictionary<string, JsonElement>(metadata, StringComparer.Ordinal);
        foreach (var name in remove)
        {
            changed.Remove(name);
        }

        foreach (var (name, value) in set)
        {
            changed[name] = value;
        }

        return changed;
    }

    private static Dictionary<string, JsonElement> Renamed(IReadOnlyDictionary<string, JsonElement> metadata, string from, string to)
    {
        var changed = new Dictionary<string, JsonElement>(metadata, StringComparer.Ordinal);
        if (changed.Remove(from, out var value))
        {
            changed[to] = value;
        }

        return changed;
    }

    // A dataset's settings as the enrichment rules read them, which hold for the fields wherever they are kept.
    private static EnrichmentSettings EnrichmentOf(DatasetSettings settings) =>
        new(MetadataFields: settings.MetadataFields, BuiltInMetadata: settings.BuiltInMetadata, AutoTags: settings.AutoTags);

    private async Task<Result> SaveFieldsAsync(Dataset dataset, EnrichmentSettings enrichment, CancellationToken cancellationToken)
    {
        var problems = EnrichmentRules.Check(enrichment).ToList();
        if (problems.Count > 0)
        {
            return new ValidationError(problems, KnowledgeErrors.MetadataInvalid);
        }

        var updated = dataset.Update(null, null, null, null, null, new DatasetSettings(enrichment.MetadataFields, enrichment.BuiltInMetadata, enrichment.AutoTags), timeProvider.GetUtcNow());
        if (updated.IsFailure)
        {
            return updated.Error;
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException conflict)
        {
            return PrismRag.Infrastructure.Persistence.PersistenceErrors.From(conflict);
        }
    }

    // Changes the metadata of documents and of their records.
    private async Task MoveAsync(Dataset dataset, List<Document> documents, Func<IReadOnlyDictionary<string, JsonElement>, Dictionary<string, JsonElement>> change, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        foreach (var document in documents)
        {
            var target = change(document.Metadata);
            document.ChangeMetadata(target, [.. document.Metadata.Keys.Where(key => !target.ContainsKey(key))], now);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var document in documents)
        {
            await PropagateAsync(dataset, document, change, cancellationToken).ConfigureAwait(false);
        }
    }

    // The change made to each record of the document's active generation, its own values kept: records that end with the
    // same metadata are patched together, as most of a document's do.
    private async Task PropagateAsync(Dataset dataset, Document document, Func<IReadOnlyDictionary<string, JsonElement>, Dictionary<string, JsonElement>> change, CancellationToken cancellationToken)
    {
        if (document.ActiveGeneration == 0)
        {
            return;
        }

        var scope = new IndexScope(document.TenantId, dataset.Id);
        var index = search.GetIndex(CollectionName.Chunks(dataset.EmbeddingDimensions));
        var groups = new Dictionary<string, (Dictionary<string, JsonElement> Metadata, List<FilterValue> Ids)>(StringComparer.Ordinal);
        try
        {
            await foreach (var record in index.ScanAsync(new ScanRequest(scope) { Filter = ChunkStore.Of(document.Id, document.ActiveGeneration), IncludeUnavailable = true }, cancellationToken).ConfigureAwait(false))
            {
                var metadata = change(MetadataOf(record));
                var key = JsonSerializer.Serialize(metadata.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToDictionary(entry => entry.Key, entry => entry.Value));
                if (!groups.TryGetValue(key, out var group))
                {
                    group = (metadata, []);
                    groups[key] = group;
                }

                group.Ids.Add(record.Id);
            }
        }
        catch (PermanentPortException)
        {
            // No collection of the dataset's width: nothing was indexed in it.
            return;
        }

        foreach (var (metadata, ids) in groups.Values)
        {
            foreach (var batch in ids.Chunk(MaximumDocuments))
            {
                var patch = metadata.Count > 0
                    ? new RecordPatch(new Dictionary<string, object?> { [IndexFields.Metadata] = JsonSerializer.SerializeToElement(metadata) })
                    : new RecordPatch(remove: [IndexFields.Metadata]);
                await index.PatchAsync(scope, Filter.And(ChunkStore.Of(document.Id, document.ActiveGeneration), Filter.In(IndexFields.Id, batch)), patch, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static Dictionary<string, JsonElement> MetadataOf(IndexRecord record)
    {
        var found = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var value = record.Fields.GetValueOrDefault(IndexFields.Metadata) switch
        {
            null => (JsonElement?)null,
            JsonElement element => element,
            var other => JsonSerializer.SerializeToElement(other),
        };
        if (value is { ValueKind: JsonValueKind.Object } metadata)
        {
            foreach (var property in metadata.EnumerateObject())
            {
                found[property.Name] = property.Value.Clone();
            }
        }

        return found;
    }
}
