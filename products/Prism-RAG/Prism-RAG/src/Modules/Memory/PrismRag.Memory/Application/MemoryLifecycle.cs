using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Operations;
using PrismRag.Memory.Infrastructure;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Memory.Application;

/// <summary>
/// Looks for the index records an erased tenant's memories left in the search store (NFR-PRIV-003; L09, section 9): the
/// tenant's records in every memory collection, as the store counts them, whichever memories its rows still name (C7.2);
/// from a store that cannot count across datasets, the records of every memory its rows still name. A document or a
/// dataset has none here.
/// </summary>
internal sealed class MemoryDeletionProbe(IServiceScopeFactory scopes) : IDeletionProbe
{
    public string Name => "memory";

    public async Task<IReadOnlyList<DeletionRemnant>> FindAsync(DeletionTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Kind != DeletionTargetKind.Tenant)
        {
            return [];
        }

        await using var scope = scopes.CreateAsyncScope();
        var search = scope.ServiceProvider.GetRequiredService<PrismRag.Abstractions.Search.ISearchIndexProvider>();
        if (await PrismRag.Infrastructure.Tenancy.TenantSearchRecords.FindAsync(search, PrismRag.Infrastructure.Tenancy.TenantSearchRecords.Memory, target.Tenant, cancellationToken).ConfigureAwait(false) is { } found)
        {
            return [.. found.Select(collection => new DeletionRemnant("index", collection.Collection.ToString(), collection.Records))];
        }

        var index = scope.ServiceProvider.GetRequiredService<MemoryIndex>();
        var memories = await scope.ServiceProvider.GetRequiredService<MemoryDbContext>().Memories.AsNoTracking()
            .Where(memory => memory.TenantId == target.Tenant).ToListAsync(cancellationToken).ConfigureAwait(false);
        var remnants = new List<DeletionRemnant>();
        foreach (var memory in memories)
        {
            var count = await index.CountAsync(memory, cancellationToken).ConfigureAwait(false);
            if (count > 0)
            {
                remnants.Add(new DeletionRemnant("index", $"{PrismRag.Abstractions.Search.CollectionName.Memory(memory.EmbeddingDimensions)}/{memory.Id:N}", count));
            }
        }

        return remnants;
    }
}

/// <summary>A memory's settings as a tenant's export writes them.</summary>
/// <param name="Id">The memory.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">Its description.</param>
/// <param name="EmbeddingModel">The model its records are embedded with.</param>
/// <param name="EmbeddingDimensions">The width of its vectors.</param>
/// <param name="ChatModel">The model that extracts its items.</param>
/// <param name="Types">The kinds of record it keeps.</param>
/// <param name="SizeLimitBytes">Its size limit.</param>
/// <param name="ForgettingPolicy">What it forgets first when full.</param>
/// <param name="Isolation">Whose records a search sees.</param>
/// <param name="ExtractionTemplateVersionId">The extraction template version its items are extracted with; null for the built-in one.</param>
/// <param name="CreatedAt">When it was made.</param>
internal sealed record MemoryExport(Guid Id, string Name, string? Description, string EmbeddingModel, int EmbeddingDimensions, string? ChatModel, IReadOnlyList<string> Types, long SizeLimitBytes, string ForgettingPolicy, string Isolation, Guid? ExtractionTemplateVersionId, DateTimeOffset CreatedAt);

/// <summary>
/// The memories of a tenant's export (NFR-PRIV-004; L09, section 9; C6.5): <c>memories/memories.json</c> with each
/// memory's settings, and for each memory its messages (<c>memories/{id}/messages.jsonl</c>) and items
/// (<c>memories/{id}/items.jsonl</c>), in order, without vectors.
/// </summary>
internal sealed class MemoryExportContributor(MemoryDbContext context) : ITenantExportContributor
{
    public string Section => "memories";

    public async Task<int> ExportAsync(TenantId tenant, ITenantExportWriter writer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var memories = await context.Memories.AsNoTracking().Where(memory => memory.TenantId == tenant).OrderBy(memory => memory.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        await writer.WriteJsonAsync(
            "memories/memories.json",
            memories.Select(memory => new MemoryExport(memory.Id, memory.Name, memory.Description, memory.EmbeddingModel, memory.EmbeddingDimensions, memory.ChatModel, memory.Types, memory.SizeLimitBytes, memory.ForgettingPolicy, memory.Isolation, memory.ExtractionTemplateVersionId, memory.CreatedAt)).ToList(),
            cancellationToken).ConfigureAwait(false);
        foreach (var memory in memories)
        {
            await writer.WriteJsonLinesAsync($"memories/{memory.Id:N}/messages.jsonl", MessagesAsync(memory.Id, cancellationToken), cancellationToken).ConfigureAwait(false);
            await writer.WriteJsonLinesAsync($"memories/{memory.Id:N}/items.jsonl", ItemsAsync(memory.Id, cancellationToken), cancellationToken).ConfigureAwait(false);
        }

        return memories.Count;
    }

    private async IAsyncEnumerable<object> MessagesAsync(Guid memory, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var message in context.Messages.AsNoTracking().Where(row => row.MemoryId == memory).OrderBy(row => row.Seq).AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            yield return message.ToDto();
        }
    }

    private async IAsyncEnumerable<object> ItemsAsync(Guid memory, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var item in context.Items.AsNoTracking().Where(row => row.MemoryId == memory).OrderBy(row => row.At).ThenBy(row => row.Id).AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            yield return item.ToDto();
        }
    }
}
