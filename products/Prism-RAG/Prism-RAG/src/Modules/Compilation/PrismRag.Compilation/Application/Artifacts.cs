using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Documents;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Domain;
using PrismRag.Compilation.Infrastructure;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Application;

/// <summary>
/// The browsing and editing of a dataset's artifacts (FR-KC-022, FR-KC-023): listed by kind and document, read with their
/// content, edited by a person (the edit kept by compilations until a regeneration), deleted; the graph, the skills
/// directory and a document's outline and claims. The permission filter has checked the dataset before any of these runs.
/// </summary>
internal sealed class Artifacts(CompilationDbContext context, INavigationService navigation, TimeProvider clock, CompiledAccess access)
{
    /// <summary>The longest body a person may write.</summary>
    public const int MaximumBody = 200_000;

    private static readonly Error _notFound = Error.NotFound("artifact.not_found", "The artifact does not exist in this dataset.");

    public async Task<Result<Page<ArtifactDto>>> ListAsync(DatasetId dataset, string? kind, DocumentId? document, PageRequest page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (kind is not null && !ArtifactKinds.All.Contains(kind, StringComparer.Ordinal))
        {
            return new ValidationError("kind", $"The kind is one of {string.Join(", ", ArtifactKinds.All)}.");
        }

        var offset = page.Cursor is { } cursor && Cursors.Decode(cursor) is { } decoded && int.TryParse(decoded, NumberStyles.None, CultureInfo.InvariantCulture, out var at) ? at : 0;
        var rows = await context.Artifacts.AsNoTracking()
            .Where(artifact => artifact.DatasetId == dataset && (kind == null || artifact.Kind == kind) && (document == null || artifact.DocumentId == document))
            .OrderBy(artifact => artifact.Kind).ThenBy(artifact => artifact.Slug)
            .Skip(offset).Take(page.Limit + 1)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        // What rests only on documents the caller may not read is left out; an entity is shown as they may see it (C5.4).
        var visible = await access.VisibleAsync(rows.Take(page.Limit), cancellationToken).ConfigureAwait(false);
        return new Page<ArtifactDto>(
            [.. visible.Select(entry => Dto(Shown(entry.Row, entry.Compiled)))],
            rows.Count > page.Limit ? Cursors.Encode((offset + page.Limit).ToString(CultureInfo.InvariantCulture)) : null,
            null);
    }

    public async Task<Result<ArtifactDetailDto>> GetAsync(DatasetId dataset, Guid id, CancellationToken cancellationToken) =>
        await context.Artifacts.AsNoTracking().FirstOrDefaultAsync(artifact => artifact.DatasetId == dataset && artifact.Id == id, cancellationToken).ConfigureAwait(false) is { } row
            && (await access.VisibleAsync([row], cancellationToken).ConfigureAwait(false)) is [var shown]
            ? Detail(Shown(shown.Row, shown.Compiled))
            : _notFound;

    // An artifact's row with the content the caller may see in place of what is stored.
    private static Artifact Shown(Artifact row, CompiledArtifact compiled) =>
        compiled == ArtifactStore.ToCompiled(row) ? row : new Artifact
        {
            Id = row.Id,
            WorkspaceId = row.WorkspaceId,
            DatasetId = row.DatasetId,
            DocumentId = row.DocumentId,
            Kind = row.Kind,
            Slug = row.Slug,
            Title = row.Title,
            ParentId = row.ParentId,
            Body = JsonSerializer.Serialize(new { body = compiled.Body, fields = compiled.Fields }),
            Summary = row.Summary,
            Sources = JsonSerializer.Serialize(compiled.SourceChunkIds),
            ContentHash = row.ContentHash,
            IsManual = row.IsManual,
            Generation = row.Generation,
            UpdatedReason = row.UpdatedReason,
            UpdatedAt = row.UpdatedAt,
        };

    /// <summary>A person's edit: the artifact is marked manual, which compilations keep until a regeneration.</summary>
    public async Task<Result<ArtifactDetailDto>> UpdateAsync(DatasetId dataset, Guid id, UpdateArtifactRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Title is { } title && (title.Trim().Length is 0 or > 1024))
        {
            return new ValidationError("title", "A title has 1 to 1,024 characters.");
        }

        if (request.Body is { Length: > MaximumBody })
        {
            return new ValidationError("body", $"A body has at most {MaximumBody:N0} characters.");
        }

        if (await context.Artifacts.FirstOrDefaultAsync(artifact => artifact.DatasetId == dataset && artifact.Id == id, cancellationToken).ConfigureAwait(false) is not { } row)
        {
            return _notFound;
        }

        var current = ArtifactStore.ToCompiled(row);
        row.Title = request.Title?.Trim() ?? row.Title;
        row.Body = JsonSerializer.Serialize(new { body = request.Body ?? current.Body, fields = current.Fields });
        row.IsManual = true;
        row.UpdatedReason = "edited";
        row.UpdatedAt = clock.GetUtcNow();
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Detail(row);
    }

    public async Task<Result> DeleteAsync(DatasetId dataset, Guid id, CancellationToken cancellationToken)
    {
        if (await context.Artifacts.FirstOrDefaultAsync(artifact => artifact.DatasetId == dataset && artifact.Id == id, cancellationToken).ConfigureAwait(false) is not { } row)
        {
            return _notFound;
        }

        context.Edges.RemoveRange(await context.Edges.Where(edge => edge.FromId == id || edge.ToId == id).ToListAsync(cancellationToken).ConfigureAwait(false));
        context.Artifacts.Remove(row);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<Result<ArtifactGraphDto>> GraphAsync(DatasetId dataset, CancellationToken cancellationToken)
    {
        var entities = await access.VisibleAsync(await context.Artifacts.AsNoTracking().Where(artifact => artifact.DatasetId == dataset && artifact.Kind == ArtifactKinds.Graph && artifact.Slug.StartsWith("entity/"))
            .OrderBy(artifact => artifact.Title).ToListAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        var ids = entities.Select(entity => entity.Row.Id).ToHashSet();
        var edges = (await context.Edges.AsNoTracking().Where(edge => edge.DatasetId == dataset)
            .OrderBy(edge => edge.FromId).ThenBy(edge => edge.ToId).ToListAsync(cancellationToken).ConfigureAwait(false))
            .Where(edge => ids.Contains(edge.FromId) && ids.Contains(edge.ToId)).ToList();
        return new ArtifactGraphDto(
            [.. entities.Select(entity => new GraphNodeDto(entity.Row.Id, entity.Row.Title, entity.Compiled.Fields.GetValueOrDefault("type") ?? string.Empty, entity.Compiled.Body, entity.Compiled.SourceChunkIds.Count))],
            [.. edges.Select(edge => new GraphEdgeDto(edge.FromId, edge.ToId, edge.Relation, edge.Weight))]);
    }

    /// <summary>The root of the skills directory with what it holds, or the children of one of its nodes.</summary>
    public async Task<Result<IReadOnlyList<NavigationNodeDto>>> NavigationAsync(DatasetId dataset, Guid? node, CancellationToken cancellationToken)
    {
        var nodes = (await context.Artifacts.AsNoTracking().Where(artifact => artifact.DatasetId == dataset && artifact.Kind == ArtifactKinds.Skills)
            .ToListAsync(cancellationToken).ConfigureAwait(false)).Select(row => (Row: row, Compiled: ArtifactStore.ToCompiled(row))).ToList();
        var byKey = nodes.ToDictionary(entry => entry.Row.Slug, StringComparer.Ordinal);
        var parent = node is { } id ? nodes.Find(entry => entry.Row.Id == id) : nodes.Find(entry => entry.Row.Slug == "skills/root");
        if (parent.Row is null)
        {
            return node is null ? Result.Success<IReadOnlyList<NavigationNodeDto>>([]) : _notFound;
        }

        IEnumerable<(Artifact Row, CompiledArtifact Compiled)> listed = node is null
            ? [parent, .. Children(parent.Compiled).Where(byKey.ContainsKey).Select(key => byKey[key])]
            : Children(parent.Compiled).Where(byKey.ContainsKey).Select(key => byKey[key]);
        return listed.Select(entry => new NavigationNodeDto(
            entry.Row.Id,
            entry.Row.Title,
            entry.Compiled.Body,
            entry.Compiled.Fields.GetValueOrDefault("document_id") is { } document && DocumentId.TryParse(document, out var parsed) ? parsed : null,
            Children(entry.Compiled).Length)).ToList();
    }

    public async Task<Result<IReadOnlyList<NavigationNodeDto>>> SkillsAsync(DatasetId dataset, CancellationToken cancellationToken)
    {
        var rows = await context.Artifacts.AsNoTracking().Where(artifact => artifact.DatasetId == dataset && artifact.Kind == ArtifactKinds.Skills)
            .OrderBy(artifact => artifact.Slug).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(row => (Row: row, Compiled: ArtifactStore.ToCompiled(row)))
            .Select(entry => new NavigationNodeDto(entry.Row.Id, entry.Row.Title, entry.Compiled.Body, entry.Row.DocumentId ?? (entry.Compiled.Fields.GetValueOrDefault("document_id") is { } document && DocumentId.TryParse(document, out var parsed) ? parsed : null), Children(entry.Compiled).Length))
            .ToList();
    }

    public async Task<Result<DocumentStructureDto>> StructureAsync(DatasetId dataset, DocumentId document, CancellationToken cancellationToken) =>
        await navigation.StructureAsync([dataset], document, null, cancellationToken).ConfigureAwait(false) is { } structure
            ? new DocumentStructureDto(document, [.. structure.Outline.Select(section => new StructureSectionDto(section.Title, section.Level, section.Pages, section.ChunkIds.Count))])
            : Error.NotFound("artifact.not_found", "The document has no compiled outline.");

    public async Task<Result<IReadOnlyList<ClaimDto>>> ClaimsAsync(DatasetId dataset, DocumentId document, string? query, CancellationToken cancellationToken) =>
        await navigation.StructureAsync([dataset], document, query, cancellationToken).ConfigureAwait(false) is { } structure
            ? structure.Claims.Select(claim => new ClaimDto(claim.Statement, claim.Quote, claim.ChunkId)).ToList()
            : Result.Success<IReadOnlyList<ClaimDto>>([]);

    private static string[] Children(CompiledArtifact node) => (node.Fields.GetValueOrDefault("children") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries);

    private static ArtifactDto Dto(Artifact row) =>
        new(row.Id, row.Kind, row.Slug, row.Title, row.DocumentId, row.Summary, row.IsManual, row.UpdatedAt, row.UpdatedReason, ArtifactStore.ToCompiled(row).Fields.GetValueOrDefault("parent") is { Length: > 0 } parent ? parent : null);

    private static ArtifactDetailDto Detail(Artifact row)
    {
        var compiled = ArtifactStore.ToCompiled(row);
        return new ArtifactDetailDto(Dto(row), compiled.Body, compiled.Fields, compiled.SourceChunkIds);
    }
}
