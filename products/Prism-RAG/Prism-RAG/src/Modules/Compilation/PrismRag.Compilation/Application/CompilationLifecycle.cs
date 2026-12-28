using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Operations;
using PrismRag.Compilation.Infrastructure;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Application;

/// <summary>An artifact as a tenant's export writes it: what was compiled, with its sources, as the store keeps it.</summary>
/// <param name="Id">The artifact.</param>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Document">The document it is of, when it is of one.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="Slug">Its slug.</param>
/// <param name="Title">Its title.</param>
/// <param name="Parent">The artifact above it, if any.</param>
/// <param name="Body">Its body.</param>
/// <param name="Summary">Its summary.</param>
/// <param name="Sources">The chunks and documents it rests on.</param>
/// <param name="IsManual">Whether a person wrote it.</param>
/// <param name="Generation">The generation it was compiled in.</param>
internal sealed record ArtifactExport(Guid Id, string Dataset, string? Document, string Kind, string Slug, string Title, Guid? Parent, JsonElement Body, string? Summary, JsonElement Sources, bool IsManual, int Generation);

/// <summary>A relation between two artifacts as a tenant's export writes it.</summary>
/// <param name="Id">The relation.</param>
/// <param name="Dataset">Its dataset.</param>
/// <param name="From">The artifact it goes from.</param>
/// <param name="To">The artifact it goes to.</param>
/// <param name="Relation">What it says.</param>
/// <param name="Weight">How strong it is.</param>
/// <param name="Sources">The chunks it rests on.</param>
internal sealed record ArtifactEdgeExport(Guid Id, string Dataset, Guid From, Guid To, string Relation, double Weight, JsonElement Sources);

/// <summary>
/// The compiled knowledge of a tenant's export (NFR-PRIV-004; L09, section 9; C6.5): <c>compilation/artifacts.jsonl</c>
/// with every artifact of its datasets, and <c>compilation/edges.jsonl</c> with the relations between them, as the store
/// keeps them, so that what was compiled and corrected by hand survives.
/// </summary>
internal sealed class CompilationExportContributor(CompilationDbContext context) : ITenantExportContributor
{
    public string Section => "compilation";

    public async Task<int> ExportAsync(TenantId tenant, ITenantExportWriter writer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var counted = new Counter();
        await writer.WriteJsonLinesAsync("compilation/artifacts.jsonl", ArtifactsAsync(tenant, counted, cancellationToken), cancellationToken).ConfigureAwait(false);
        await writer.WriteJsonLinesAsync("compilation/edges.jsonl", EdgesAsync(tenant, cancellationToken), cancellationToken).ConfigureAwait(false);
        return counted.Value;
    }

    private async IAsyncEnumerable<object> ArtifactsAsync(TenantId tenant, Counter counted, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var rows = context.Artifacts.AsNoTracking().Where(artifact => artifact.TenantId == tenant).OrderBy(artifact => artifact.Id).AsAsyncEnumerable();
        await foreach (var artifact in rows.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            counted.Value++;
            yield return new ArtifactExport(
                artifact.Id,
                artifact.DatasetId.ToString(),
                artifact.DocumentId?.ToString(),
                artifact.Kind,
                artifact.Slug,
                artifact.Title,
                artifact.ParentId,
                JsonElement.Parse(artifact.Body),
                artifact.Summary,
                JsonElement.Parse(artifact.Sources),
                artifact.IsManual,
                artifact.Generation);
        }
    }

    private async IAsyncEnumerable<object> EdgesAsync(TenantId tenant, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var rows = context.Edges.AsNoTracking().Where(edge => edge.TenantId == tenant).OrderBy(edge => edge.Id).AsAsyncEnumerable();
        await foreach (var edge in rows.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            yield return new ArtifactEdgeExport(edge.Id, edge.DatasetId.ToString(), edge.FromId, edge.ToId, edge.Relation, edge.Weight, JsonElement.Parse(edge.Sources));
        }
    }

    private sealed class Counter
    {
        public int Value { get; set; }
    }
}
