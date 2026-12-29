using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Domain;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Application;

/// <summary>
/// Access to compiled knowledge (L07, section 4; C5.4), decided when it is read from the documents it rests on: a
/// document-scope artifact is visible to who may read its document; an entity to who may read at least one of its source
/// documents, and then rebuilt from the parts of the documents they may read (description, source chunks, aliases kept).
/// A caller who may read every source document sees the artifact as it is stored.
/// </summary>
internal sealed class CompiledAccess(IDocumentAccessDirectory? access)
{
    /// <summary>Whether an artifact is an entity of a dataset's graph.</summary>
    public static bool IsEntity(Artifact row) => row.Kind == ArtifactKinds.Graph && row.Slug.StartsWith("entity/", StringComparison.Ordinal);

    /// <summary>The documents an artifact rests on: its document, or an entity's source documents.</summary>
    public static IReadOnlyList<DocumentId> SourcesOf(Artifact row, CompiledArtifact compiled)
    {
        if (row.DocumentId is { } document)
        {
            return [document];
        }

        return compiled.Fields.GetValueOrDefault(CompiledRecords.SourceDocuments) is { Length: > 0 } listed
            ? [.. listed.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(id => DocumentId.TryParse(id, out var parsed) ? parsed : (DocumentId?)null).OfType<DocumentId>()]
            : [];
    }

    /// <summary>
    /// The artifacts as the caller may see them, in their order: each rebuilt for them, or left out when they may read none
    /// of what it rests on.
    /// </summary>
    public async Task<IReadOnlyList<(Artifact Row, CompiledArtifact Compiled)>> VisibleAsync(IEnumerable<Artifact> rows, CancellationToken cancellationToken)
    {
        var entries = rows.Select(row => (Row: row, Compiled: ArtifactStore.ToCompiled(row))).ToList();
        if (access is null || entries.Count == 0)
        {
            return entries;
        }

        var unreadable = await access.UnreadableAsync([.. entries.SelectMany(entry => SourcesOf(entry.Row, entry.Compiled)).Distinct()], cancellationToken).ConfigureAwait(false);
        if (unreadable.Count == 0)
        {
            return entries;
        }

        var visible = new List<(Artifact, CompiledArtifact)>(entries.Count);
        foreach (var (row, compiled) in entries)
        {
            var sources = SourcesOf(row, compiled);
            if (sources.Count == 0 || sources.All(source => !unreadable.Contains(source)))
            {
                visible.Add((row, compiled));
            }
            else if (IsEntity(row) && sources.Any(source => !unreadable.Contains(source)))
            {
                visible.Add((row, Rebuild(compiled, unreadable)));
            }
        }

        return visible;
    }

    /// <summary>An entity as a caller who may not read some of its source documents sees it: only the other documents' parts.</summary>
    public static CompiledArtifact Rebuild(CompiledArtifact entity, IReadOnlySet<DocumentId> unreadable)
    {
        ArgumentNullException.ThrowIfNull(entity);
        bool Readable(string document) => DocumentId.TryParse(document, out var id) && !unreadable.Contains(id);
        var descriptions = Parse<Dictionary<string, string>>(entity.Fields.GetValueOrDefault(CompiledRecords.Descriptions)) ?? [];
        var sources = Parse<Dictionary<string, List<string>>>(entity.Fields.GetValueOrDefault(CompiledRecords.SourcesByDocument)) ?? [];
        var keptDescriptions = descriptions.Where(entry => Readable(entry.Key)).OrderBy(entry => entry.Key, StringComparer.Ordinal).ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        var keptSources = sources.Where(entry => Readable(entry.Key)).ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        var fields = new Dictionary<string, string>(entity.Fields, StringComparer.Ordinal)
        {
            [CompiledRecords.SourceDocuments] = string.Join(',', keptSources.Keys.Order(StringComparer.Ordinal)),
            [CompiledRecords.Descriptions] = JsonSerializer.Serialize(keptDescriptions),
            [CompiledRecords.SourcesByDocument] = JsonSerializer.Serialize(keptSources),
        };
        return entity with
        {
            Body = keptDescriptions.Count > 0 ? string.Join(" ", keptDescriptions.Values) : entity.Title,
            SourceChunkIds = [.. keptSources.Values.SelectMany(chunks => chunks).Distinct(StringComparer.Ordinal)],
            Fields = fields,
        };
    }

    private static T? Parse<T>(string? json)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
