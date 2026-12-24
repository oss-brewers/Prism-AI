using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Documents;
using PrismRag.Compilation.Domain;
using PrismRag.Compilation.Infrastructure;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Application;

/// <summary>
/// The artifacts of datasets (design document 02, section 4.5): an artifact is known by its dataset, kind and slug; it is
/// written only when its content changed, and a manual one keeps a person's edit unless a regeneration was asked for. A
/// document's artifacts of a kind are replaced as a set: those a compilation no longer writes go, in the same transaction.
/// </summary>
internal sealed class ArtifactStore(CompilationDbContext context, TimeProvider clock)
{
    /// <summary>
    /// Stages the artifacts of one compilation, and the removal of those of the same document and kind it no longer
    /// writes; returns how many were created or changed. The caller saves.
    /// </summary>
    public async Task<(int Written, int Unchanged)> ReplaceAsync(WorkspaceId workspace, DatasetId dataset, DocumentId? document, string kind, IReadOnlyList<CompiledArtifact> artifacts, IReadOnlyCollection<string> deleted, int generation, bool regenerate, string reason, CancellationToken cancellationToken)
    {
        var slugs = artifacts.Select(artifact => artifact.Key).ToHashSet(StringComparer.Ordinal);
        var existing = await context.Artifacts.Where(artifact => artifact.DatasetId == dataset && artifact.Kind == kind && artifact.DocumentId == document && (slugs.Contains(artifact.Slug) || deleted.Contains(artifact.Slug) || document != null))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var bySlug = existing.ToDictionary(artifact => artifact.Slug, StringComparer.Ordinal);
        var now = clock.GetUtcNow();
        var written = 0;
        var unchanged = 0;
        foreach (var artifact in artifacts.GroupBy(artifact => artifact.Key, StringComparer.Ordinal).Select(group => group.Last()))
        {
            var hash = HashOf(artifact);
            if (!bySlug.TryGetValue(artifact.Key, out var row))
            {
                context.Artifacts.Add(new Artifact
                {
                    Id = IdFactory.System.NewGuid(),
                    WorkspaceId = workspace,
                    DatasetId = dataset,
                    DocumentId = document,
                    Kind = kind,
                    Slug = artifact.Key,
                    Title = Cut(artifact.Title, 1024),
                    Body = BodyOf(artifact),
                    Summary = artifact.Fields.GetValueOrDefault("summary"),
                    Sources = JsonSerializer.Serialize(artifact.SourceChunkIds),
                    ContentHash = hash,
                    Generation = generation,
                    UpdatedReason = reason,
                    UpdatedAt = now,
                });
                written++;
            }
            else if (row.IsManual && !regenerate)
            {
                unchanged++;
            }
            else if (row.ContentHash == hash && !row.IsManual)
            {
                row.Generation = generation;
                unchanged++;
            }
            else
            {
                row.Title = Cut(artifact.Title, 1024);
                row.Body = BodyOf(artifact);
                row.Summary = artifact.Fields.GetValueOrDefault("summary");
                row.Sources = JsonSerializer.Serialize(artifact.SourceChunkIds);
                row.ContentHash = hash;
                row.IsManual = false;
                row.Generation = generation;
                row.UpdatedReason = reason;
                row.UpdatedAt = now;
                written++;
            }
        }

        // What the compilation no longer writes, of this document, or named for removal, goes; a manual edit stays unless
        // a regeneration was asked for.
        foreach (var row in existing.Where(row => !slugs.Contains(row.Slug) && (deleted.Contains(row.Slug) || (document is not null && row.DocumentId == document)) && (!row.IsManual || regenerate)))
        {
            context.Artifacts.Remove(row);
        }

        return (written, unchanged);
    }

    /// <summary>The artifacts of a kind as a compiler wrote them: the dataset's, or one document's.</summary>
    public async Task<IReadOnlyList<CompiledArtifact>> ReadAsync(DatasetId dataset, string kind, DocumentId? document, CancellationToken cancellationToken)
    {
        var rows = await context.Artifacts.AsNoTracking().Where(artifact => artifact.DatasetId == dataset && artifact.Kind == kind && artifact.DocumentId == document)
            .OrderBy(artifact => artifact.Slug).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(ToCompiled)];
    }

    /// <summary>
    /// Replaces the edges of a kind's artifacts (of one document's, when one is given) with those a compilation wrote, their
    /// ends found by key among the kind's artifacts; an edge whose end is not among them is left out. The caller saves.
    /// </summary>
    public async Task<int> ReplaceEdgesAsync(WorkspaceId workspace, DatasetId dataset, string kind, DocumentId? document, IReadOnlyList<CompiledEdge> edges, CancellationToken cancellationToken)
    {
        var stored = await context.Artifacts.Where(artifact => artifact.DatasetId == dataset && artifact.Kind == kind && artifact.DocumentId == document)
            .Select(artifact => new { artifact.Id, artifact.Slug }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = stored.ToDictionary(artifact => artifact.Slug, artifact => artifact.Id, StringComparer.Ordinal);
        var scope = stored.Select(artifact => artifact.Id).ToList();
        var old = await context.Edges.Where(edge => edge.DatasetId == dataset && scope.Contains(edge.FromId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        context.Edges.RemoveRange(old);
        var added = 0;
        foreach (var edge in edges)
        {
            if (!ids.TryGetValue(edge.From, out var from) || !ids.TryGetValue(edge.To, out var to))
            {
                continue;
            }

            context.Edges.Add(new ArtifactEdge
            {
                Id = IdFactory.System.NewGuid(),
                WorkspaceId = workspace,
                DatasetId = dataset,
                FromId = from,
                ToId = to,
                Relation = Cut(edge.Relation, 256),
                Weight = edge.Weight,
                Sources = JsonSerializer.Serialize(edge.SourceChunkIds),
            });
            added++;
        }

        return added;
    }

    /// <summary>Stages the removal of a document's artifacts of every kind, manual ones included, as its deletion asks.</summary>
    public async Task<int> RemoveDocumentAsync(DatasetId dataset, DocumentId document, CancellationToken cancellationToken)
    {
        var rows = await context.Artifacts.Where(artifact => artifact.DatasetId == dataset && artifact.DocumentId == document).ToListAsync(cancellationToken).ConfigureAwait(false);
        context.Artifacts.RemoveRange(rows);
        return rows.Count;
    }

    /// <summary>The SHA-256 of what an artifact holds, which decides whether a compilation changed it.</summary>
    public static string HashOf(CompiledArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        var text = new StringBuilder().Append(artifact.Title).Append('\u001f').Append(artifact.Body).Append('\u001f')
            .AppendJoin('\u001e', artifact.SourceChunkIds).Append('\u001f')
            .AppendJoin('\u001e', artifact.Fields.OrderBy(field => field.Key, StringComparer.Ordinal).Select(field => $"{field.Key}={field.Value}"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    // The body as the store keeps it: the compiler's body, and its fields.
    public static CompiledArtifact ToCompiled(Artifact row)
    {
        using var body = JsonDocument.Parse(row.Body);
        var fields = body.RootElement.TryGetProperty("fields", out var stored) && stored.ValueKind == JsonValueKind.Object
            ? stored.EnumerateObject().Where(field => field.Value.ValueKind == JsonValueKind.String).ToDictionary(field => field.Name, field => field.Value.GetString()!, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return new CompiledArtifact
        {
            Key = row.Slug,
            Title = row.Title,
            Body = body.RootElement.TryGetProperty("body", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString()! : string.Empty,
            SourceChunkIds = JsonSerializer.Deserialize<List<string>>(row.Sources) ?? [],
            Fields = fields,
            Manual = row.IsManual,
        };
    }

    private static string BodyOf(CompiledArtifact artifact) =>
        JsonSerializer.Serialize(new { body = artifact.Body, fields = artifact.Fields });

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..length];
}

/// <summary>A claimed set of changes of one dataset and kind.</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="Dataset">The dataset.</param>
/// <param name="Kind">The kind of artifact.</param>
/// <param name="Items">The changes.</param>
internal sealed record BacklogClaim(WorkspaceId Workspace, DatasetId Dataset, string Kind, IReadOnlyList<CompileBacklogItem> Items);

/// <summary>
/// The compile backlog (table <c>compile_backlog</c>; design document 05, section 13.1): one item per dataset, kind and
/// document; claimed with a lease, per dataset and kind, by the scheduler that compiles it; deleted when it is compiled,
/// and released with a backoff when it is not. A change that arrives while its item is claimed marks it to compile again.
/// </summary>
internal sealed class BacklogStore(CompilationDbContext context, SystemScope system)
{
    /// <summary>Queues a change; one already waiting is brought up to date, and one being compiled is compiled again.</summary>
    public async Task EnqueueAsync(WorkspaceId workspace, DatasetId dataset, DocumentId? document, string kind, Guid group, string? chatModel, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var id = IdFactory.System.NewGuid();
        var documentValue = document?.Value;
        await context.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO compile_backlog (id, workspace_id, dataset_id, document_id, kind, template_group_id, reason, chat_model, enqueued_at, available_at, attempts, again)
            VALUES ({id}, {workspace.Value}, {dataset.Value}, {documentValue}, {kind}, {group}, {reason}, {chatModel}, {now}, {now}, 0, false)
            ON CONFLICT (dataset_id, kind, document_id) DO UPDATE
            SET reason = EXCLUDED.reason, template_group_id = EXCLUDED.template_group_id, chat_model = EXCLUDED.chat_model,
                enqueued_at = EXCLUDED.enqueued_at, available_at = EXCLUDED.available_at, attempts = 0,
                again = compile_backlog.claimed_by IS NOT NULL
            """,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Claims every waiting change of the dataset and kind whose last change is older than the quiet period, oldest first,
    /// leaving out the workspaces given; null when nothing is ready. Two schedulers never claim the same dataset and kind.
    /// </summary>
    public async Task<BacklogClaim?> ClaimAsync(string replica, DateTimeOffset now, TimeSpan quiet, TimeSpan lease, IReadOnlyCollection<Guid> busyWorkspaces, CancellationToken cancellationToken)
    {
        using var scope = system.Begin("compilation: the backlog of every workspace");
        var settled = now - quiet;
        var busy = busyWorkspaces.ToArray();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var candidate = await context.Database.SqlQuery<ClaimCandidate>(
            $"""
            SELECT b.workspace_id AS workspace, b.dataset_id AS dataset, b.kind AS kind
            FROM compile_backlog b
            WHERE NOT (b.workspace_id = ANY({busy}))
            GROUP BY b.workspace_id, b.dataset_id, b.kind
            HAVING MAX(b.enqueued_at) <= {settled}
               AND MIN(b.available_at) <= {now}
               AND BOOL_AND(b.claimed_by IS NULL OR b.claimed_until < {now})
            ORDER BY MIN(b.enqueued_at)
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (candidate is null)
        {
            return null;
        }

        var until = now + lease;
        var claimed = await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE compile_backlog SET claimed_by = {replica}, claimed_until = {until}, again = false
            WHERE id IN (
                SELECT id FROM compile_backlog
                WHERE dataset_id = {candidate.Dataset} AND kind = {candidate.Kind} AND available_at <= {now}
                  AND (claimed_by IS NULL OR claimed_until < {now})
                FOR UPDATE SKIP LOCKED)
            """,
            cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        if (claimed == 0)
        {
            return null;
        }

        var dataset = new DatasetId(candidate.Dataset);
        var items = await context.Backlog.AcrossWorkspaces().AsNoTracking()
            .Where(item => item.DatasetId == dataset && item.Kind == candidate.Kind && item.ClaimedBy == replica)
            .OrderBy(item => item.EnqueuedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        return items.Count == 0 ? null : new BacklogClaim(new WorkspaceId(candidate.Workspace), dataset, candidate.Kind, items);
    }

    /// <summary>The changes are compiled: they go, except those that changed again meanwhile, which wait once more.</summary>
    public async Task CompleteAsync(BacklogClaim claim, string replica, CancellationToken cancellationToken)
    {
        using var scope = system.Begin("compilation: the backlog of every workspace");
        var ids = claim.Items.Select(item => item.Id).ToArray();
        await context.Database.ExecuteSqlAsync($"DELETE FROM compile_backlog WHERE id = ANY({ids}) AND claimed_by = {replica} AND NOT again", cancellationToken).ConfigureAwait(false);
        await context.Database.ExecuteSqlAsync($"UPDATE compile_backlog SET claimed_by = NULL, claimed_until = NULL, again = false WHERE id = ANY({ids}) AND claimed_by = {replica}", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The compilation failed: the changes wait again, after a backoff that doubles with each failure.</summary>
    public async Task ReleaseAsync(BacklogClaim claim, string replica, DateTimeOffset now, TimeSpan backoff, CancellationToken cancellationToken)
    {
        using var scope = system.Begin("compilation: the backlog of every workspace");
        var ids = claim.Items.Select(item => item.Id).ToArray();
        var attempts = claim.Items.Max(item => item.Attempts) + 1;
        var until = now + TimeSpan.FromTicks(backoff.Ticks * (1L << Math.Min(attempts - 1, 10)));
        await context.Database.ExecuteSqlAsync(
            $"UPDATE compile_backlog SET claimed_by = NULL, claimed_until = NULL, attempts = {attempts}, available_at = {until}, again = false WHERE id = ANY({ids}) AND claimed_by = {replica}",
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Extends the lease of claimed changes while they are compiled.</summary>
    public async Task RenewAsync(BacklogClaim claim, string replica, DateTimeOffset until, CancellationToken cancellationToken)
    {
        using var scope = system.Begin("compilation: the backlog of every workspace");
        var ids = claim.Items.Select(item => item.Id).ToArray();
        await context.Database.ExecuteSqlAsync($"UPDATE compile_backlog SET claimed_until = {until} WHERE id = ANY({ids}) AND claimed_by = {replica}", cancellationToken).ConfigureAwait(false);
    }

    private sealed record ClaimCandidate(Guid Workspace, Guid Dataset, string Kind);
}
