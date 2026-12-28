using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Access;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Memory.Contracts;
using PrismRag.Memory.Domain;
using PrismRag.Memory.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Contracts;
using MemoryAggregate = PrismRag.Memory.Domain.Memory;

namespace PrismRag.Memory.Application;

/// <summary>
/// The memories as the API manages them (FR-MEM-001, FR-MEM-003, FR-MEM-008): created, listed, read, replaced and deleted
/// within the sharing rules; their messages listed; their items listed, searched, edited, forgotten, recalled and deleted,
/// and an item's source messages read. The permission filter has checked the memory a route names before any of these
/// runs; a list shows the memories the caller may read.
/// </summary>
internal sealed class Memories(
    MemoryDbContext context,
    IKnowledgeContext workspace,
    IKnowledgeAuthorizer permissions,
    IModelResolver models,
    MemoryIndex index,
    IMemoryService service,
    IJobScheduler jobs,
    IOptions<MemoryOptions> options,
    IServiceProvider services,
    TimeProvider clock)
{
    public static readonly Error ItemNotFound = Error.NotFound(MemoryErrors.ItemNotFound, "The item does not exist in this memory.");

    public static ResourceRef Reference(MemoryAggregate memory) => new(memory.TenantId, MemoryResources.Memory, memory.Id.ToString(), memory.OwnerSubject, memory.SharingScope);

    public async Task<Result<MemoryDto>> CreateAsync(MemoryRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (workspace.Current is not { } current || workspace.User is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "A memory is created by a user in a workspace.");
        }

        var embedding = await EmbeddingModelAsync(request.EmbeddingModel, cancellationToken).ConfigureAwait(false);
        if (embedding.IsFailure)
        {
            return embedding.Error;
        }

        var template = await ExtractionTemplateAsync(request.ExtractionTemplate, cancellationToken).ConfigureAwait(false);
        if (template.IsFailure)
        {
            return template.Error;
        }

        var created = MemoryAggregate.Create(IdFactory.System.NewGuid(), current, user, request, embedding.Value, template.Value, options.Value.MaximumSizeLimitBytes, clock.GetUtcNow());
        if (created.IsFailure)
        {
            return created.Error;
        }

        context.Memories.Add(created.Value);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return await DtoAsync(created.Value, 0, 0, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<MemoryDto>> UpdateAsync(Guid id, MemoryRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await context.Memories.FirstOrDefaultAsync(memory => memory.Id == id, cancellationToken).ConfigureAwait(false) is not { } memory)
        {
            return MemoryService.NotFound;
        }

        // Sharing a memory, or making it private again, is its owner's or the workspace's owners' and admins'. A scope left
        // out keeps the memory's own.
        var scope = request.SharingScope is { } named && SharingScopes.TryParse(named, out var parsed) ? parsed : memory.SharingScope;
        if (scope != memory.SharingScope)
        {
            var allowed = await permissions.EnsureAsync(Permission.Delete, Reference(memory), cancellationToken).ConfigureAwait(false);
            if (allowed.IsFailure)
            {
                return allowed.Error;
            }
        }

        // The embedding model left out is the one it has.
        var embedding = request.EmbeddingModel is null || request.EmbeddingModel == memory.EmbeddingModel
            ? Result.Success((memory.EmbeddingModel, memory.EmbeddingDimensions))
            : await EmbeddingModelAsync(request.EmbeddingModel, cancellationToken).ConfigureAwait(false);
        if (embedding.IsFailure)
        {
            return embedding.Error;
        }

        var template = await ExtractionTemplateAsync(request.ExtractionTemplate, cancellationToken).ConfigureAwait(false);
        if (template.IsFailure)
        {
            return template.Error;
        }

        var replaced = memory.Replace(request, embedding.Value, template.Value, options.Value.MaximumSizeLimitBytes, clock.GetUtcNow());
        if (replaced.IsFailure)
        {
            return replaced.Error;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // A smaller limit makes room at once, as a full memory would.
        if (memory.Excess > 0)
        {
            MemoryExtractionJob.Schedule(jobs, context, memory, IdFactory.System);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return await DtoAsync(memory, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<MemoryDto>> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await context.Memories.AsNoTracking().FirstOrDefaultAsync(memory => memory.Id == id, cancellationToken).ConfigureAwait(false) is { } memory
            ? await DtoAsync(memory, cancellationToken).ConfigureAwait(false)
            : MemoryService.NotFound;

    public async Task<Result<IReadOnlyList<MemoryDto>>> ListAsync(CancellationToken cancellationToken)
    {
        var readable = await permissions.FilterReadableAsync(context.Memories.AsNoTracking(), MemoryResources.Memory, ids =>
        {
            var granted = ids.Select(id => Guid.TryParse(id, out var parsed) ? parsed : Guid.Empty).Where(id => id != Guid.Empty).ToList();
            return memory => granted.Contains(memory.Id);
        }, cancellationToken).ConfigureAwait(false);
        var memories = await readable.OrderBy(memory => memory.Name).ThenBy(memory => memory.Id).Take(500)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = memories.Select(memory => memory.Id).ToList();
        var messages = await context.Messages.AsNoTracking().Where(message => ids.Contains(message.MemoryId)).GroupBy(message => message.MemoryId)
            .Select(group => new { group.Key, Count = group.LongCount() }).ToDictionaryAsync(entry => entry.Key, entry => entry.Count, cancellationToken).ConfigureAwait(false);
        var items = await context.Items.AsNoTracking().Where(item => ids.Contains(item.MemoryId)).GroupBy(item => item.MemoryId)
            .Select(group => new { group.Key, Count = group.LongCount() }).ToDictionaryAsync(entry => entry.Key, entry => entry.Count, cancellationToken).ConfigureAwait(false);
        var listed = new List<MemoryDto>(memories.Count);
        foreach (var memory in memories)
        {
            listed.Add(await DtoAsync(memory, messages.GetValueOrDefault(memory.Id), items.GetValueOrDefault(memory.Id), cancellationToken).ConfigureAwait(false));
        }

        return listed;
    }

    /// <summary>Deletes a memory, its messages and items, and their records.</summary>
    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await context.Memories.FirstOrDefaultAsync(memory => memory.Id == id, cancellationToken).ConfigureAwait(false) is not { } memory)
        {
            return MemoryService.NotFound;
        }

        await index.RemoveAllAsync(memory, cancellationToken).ConfigureAwait(false);
        context.Memories.Remove(memory);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    public Task<Result<MemoryWriteReceipt>> WriteAsync(Guid id, WriteMemoryRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return service.WriteAsync(id, request.Messages ?? [], cancellationToken);
    }

    public async Task<Result<Page<MemoryMessageDto>>> MessagesAsync(Guid id, PageRequest page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        var offset = Offset(page);
        var rows = await context.Messages.AsNoTracking().Where(message => message.MemoryId == id).OrderByDescending(message => message.Seq)
            .Skip(offset).Take(page.Limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new Page<MemoryMessageDto>([.. rows.Take(page.Limit).Select(message => message.ToDto())], Next(rows.Count, offset, page), null);
    }

    public async Task<Result<Page<MemoryItemDto>>> ItemsAsync(Guid id, string? type, bool? forgotten, PageRequest page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (type is not null && !MemoryTypes.Extracted.Contains(type, StringComparer.Ordinal))
        {
            return new ValidationError([new("type", $"The type of an item is one of {string.Join(", ", MemoryTypes.Extracted)}.")], MemoryErrors.Invalid);
        }

        var offset = Offset(page);
        var rows = await context.Items.AsNoTracking()
            .Where(item => item.MemoryId == id && (type == null || item.Type == type) && (forgotten == null || (item.ForgottenAt != null) == forgotten))
            .OrderByDescending(item => item.CreatedAt).ThenBy(item => item.Id)
            .Skip(offset).Take(page.Limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new Page<MemoryItemDto>([.. rows.Take(page.Limit).Select(item => item.ToDto())], Next(rows.Count, offset, page), null);
    }

    /// <summary>The items and raw messages that best match a search, the best first, as items.</summary>
    public async Task<Result<IReadOnlyList<MemoryItemDto>>> SearchAsync(Guid id, MemorySearchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            return new ValidationError([new("query", "Say what to look for.")], MemoryErrors.Invalid);
        }

        var found = await service.SearchAsync(new MemoryQuery([id], request.Query)
        {
            Types = request.Types,
            AgentId = request.AgentId,
            SessionId = request.SessionId,
            EndUser = request.EndUser,
            MatchEndUser = request.EndUser is not null,
            From = request.From,
            To = request.To,
            TopN = request.TopN ?? MemoryQuery.DefaultTopN,
        }, cancellationToken).ConfigureAwait(false);
        if (found.IsFailure)
        {
            return found.Error;
        }

        var hits = found.Value;
        var itemIds = hits.Where(hit => hit.Type != MemoryTypes.Raw).Select(hit => hit.Id).ToList();
        var messageIds = hits.Where(hit => hit.Type == MemoryTypes.Raw).Select(hit => hit.Id).ToList();
        var items = await context.Items.AsNoTracking().Where(item => itemIds.Contains(item.Id)).ToDictionaryAsync(item => item.Id, cancellationToken).ConfigureAwait(false);
        var messages = await context.Messages.AsNoTracking().Where(message => messageIds.Contains(message.Id)).ToDictionaryAsync(message => message.Id, cancellationToken).ConfigureAwait(false);
        var results = new List<MemoryItemDto>();
        foreach (var hit in hits)
        {
            if (items.TryGetValue(hit.Id, out var item))
            {
                results.Add(item.ToDto() with { Score = hit.Score });
            }
            else if (messages.TryGetValue(hit.Id, out var message))
            {
                results.Add(new MemoryItemDto(message.Id, MemoryTypes.Raw, message.Content, [message.Id], message.EndUser, message.AgentId, message.SessionId, message.At, null, null, false, message.SizeBytes, message.At, message.At) { Score = hit.Score });
            }
        }

        return results;
    }

    /// <summary>A person's edit of an item: new content is indexed again at once; forgetting keeps it out of every search.</summary>
    public async Task<Result<MemoryItemDto>> UpdateItemAsync(Guid id, Guid itemId, UpdateMemoryItemRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Content is { } content && (content.Trim().Length == 0 || content.Length > MemoryItem.MaximumContentLength))
        {
            return new ValidationError([new("content", $"An item says something, in at most {MemoryItem.MaximumContentLength} characters.")], MemoryErrors.Invalid);
        }

        var memory = await context.Memories.FirstOrDefaultAsync(found => found.Id == id, cancellationToken).ConfigureAwait(false);
        var item = await context.Items.FirstOrDefaultAsync(found => found.MemoryId == id && found.Id == itemId, cancellationToken).ConfigureAwait(false);
        if (memory is null || item is null)
        {
            return ItemNotFound;
        }

        var now = clock.GetUtcNow();
        if (request.Content is { } edited && edited.Trim() != item.Content)
        {
            var size = MemorySizes.Of(edited.Trim());
            memory.Grow(size - item.SizeBytes);
            item.Content = edited.Trim();
            item.SizeBytes = size;
            var vector = (await index.EmbedAsync(memory, [item.Content], ModelLane.Interactive, cancellationToken).ConfigureAwait(false))[0];
            await index.EnsureAsync(memory, cancellationToken).ConfigureAwait(false);
            await index.Of(memory).UpsertAsync([MemoryIndex.Record(memory, item, vector, now)], cancellationToken).ConfigureAwait(false);
            item.IndexedAt = now;
            item.UpdatedAt = now;
        }

        if (request.Forgotten is { } forget && forget != (item.ForgottenAt is not null))
        {
            item.ForgottenAt = forget ? now : null;
            item.UpdatedAt = now;
            if (item.IndexedAt is not null)
            {
                await index.ForgetAsync(memory, item.Id, forget, cancellationToken).ConfigureAwait(false);
            }
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return item.ToDto();
    }

    public async Task<Result> DeleteItemAsync(Guid id, Guid itemId, CancellationToken cancellationToken)
    {
        var memory = await context.Memories.FirstOrDefaultAsync(found => found.Id == id, cancellationToken).ConfigureAwait(false);
        var item = await context.Items.FirstOrDefaultAsync(found => found.MemoryId == id && found.Id == itemId, cancellationToken).ConfigureAwait(false);
        if (memory is null || item is null)
        {
            return ItemNotFound;
        }

        await index.RemoveAsync(memory, [item.Id], cancellationToken).ConfigureAwait(false);
        context.Items.Remove(item);
        memory.Grow(-item.SizeBytes);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>The messages an item was extracted from that the memory still holds.</summary>
    public async Task<Result<MemoryItemSourceDto>> SourceAsync(Guid id, Guid itemId, CancellationToken cancellationToken)
    {
        if (await context.Items.AsNoTracking().FirstOrDefaultAsync(found => found.MemoryId == id && found.Id == itemId, cancellationToken).ConfigureAwait(false) is not { } item)
        {
            return ItemNotFound;
        }

        var sources = item.SourceMessageIds.ToList();
        var messages = await context.Messages.AsNoTracking().Where(message => sources.Contains(message.Id)).OrderBy(message => message.Seq).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new MemoryItemSourceDto(item.ToDto(), [.. messages.Select(message => message.ToDto())], sources.Count - messages.Count);
    }

    private async Task<MemoryDto> DtoAsync(MemoryAggregate memory, CancellationToken cancellationToken)
    {
        var messages = await context.Messages.AsNoTracking().LongCountAsync(message => message.MemoryId == memory.Id, cancellationToken).ConfigureAwait(false);
        var items = await context.Items.AsNoTracking().LongCountAsync(item => item.MemoryId == memory.Id, cancellationToken).ConfigureAwait(false);
        return await DtoAsync(memory, messages, items, cancellationToken).ConfigureAwait(false);
    }

    private async Task<MemoryDto> DtoAsync(MemoryAggregate memory, long messages, long items, CancellationToken cancellationToken) =>
        memory.ToDto(messages, items, await ExtractionTemplateNameAsync(services, memory.ExtractionTemplateVersionId, cancellationToken).ConfigureAwait(false));

    /// <summary>The extraction template a memory's items are extracted with, as <c>name@version</c>.</summary>
    public static async Task<string> ExtractionTemplateNameAsync(IServiceProvider services, Guid? version, CancellationToken cancellationToken) =>
        version is { } pinned && services.GetService<ITemplateResolver>() is { } templates && await templates.GetAsync(new TemplateVersionId(pinned), cancellationToken).ConfigureAwait(false) is { IsSuccess: true } found
            ? $"{found.Value.Name}@{found.Value.Version}"
            : ItemExtractor.Template;

    /// <summary>The extraction template a memory's items are extracted with, as a pinned reference for the extraction service.</summary>
    public static async Task<string> ExtractionTemplateReferenceAsync(IServiceProvider services, Guid? version, CancellationToken cancellationToken) =>
        version is { } pinned && services.GetService<ITemplateResolver>() is { } templates && await templates.GetAsync(new TemplateVersionId(pinned), cancellationToken).ConfigureAwait(false) is { IsSuccess: true } found
            ? $"{found.Value.Name}@sha256:{found.Value.Identity}"
            : ItemExtractor.Template;

    // The extraction template a request names, pinned to its version; none for the built-in one.
    private async Task<Result<Guid?>> ExtractionTemplateAsync(string? reference, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return Result.Success<Guid?>(null);
        }

        if (services.GetService<ITemplateResolver>() is not { } templates)
        {
            return new ValidationError([new("extractionTemplate", "This host has no templates to pin an extraction template from.")], MemoryErrors.Invalid);
        }

        var resolved = await templates.ResolveAsync(TemplateKind.Extraction, reference.Trim(), forNewPin: true, cancellationToken).ConfigureAwait(false);
        return resolved.IsFailure
            ? new ValidationError([new("extractionTemplate", resolved.Error.Message)], MemoryErrors.Invalid)
            : Result.Success<Guid?>(resolved.Value.Id.Value);
    }

    // The embedding model and the dimensions of its vectors: the one named, or the deployment's default.
    private async Task<Result<(string Model, int Dimensions)>> EmbeddingModelAsync(string? named, CancellationToken cancellationToken)
    {
        if (named is not null && !ModelTarget.IsValid(named))
        {
            return new ValidationError([new("embeddingModel", "Write the model as a target: route:<name>, default:embedding, connection/model or model@instance@provider.")], MemoryErrors.Invalid);
        }

        try
        {
            var facts = await models.DescribeAsync(named, ModelKind.Embedding, cancellationToken).ConfigureAwait(false);
            if (!facts.Descriptor.Capabilities.HasFlag(ModelCapabilities.Embedding) || facts.Dimensions is not > 0)
            {
                return new ValidationError([new("embeddingModel", $"{facts.Reference} is not an embedding model.")], MemoryErrors.Invalid);
            }

            return (facts.Reference, facts.Dimensions.Value);
        }
        catch (ModelUnavailableException failure)
        {
            return failure.Error;
        }
    }

    private static int Offset(PageRequest page) =>
        page.Cursor is { } cursor && Cursors.Decode(cursor) is { } decoded && int.TryParse(decoded, NumberStyles.None, CultureInfo.InvariantCulture, out var at) ? at : 0;

    private static string? Next(int count, int offset, PageRequest page) =>
        count > page.Limit ? Cursors.Encode((offset + page.Limit).ToString(CultureInfo.InvariantCulture)) : null;
}
