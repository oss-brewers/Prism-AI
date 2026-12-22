using Microsoft.EntityFrameworkCore;
using PrismRag.Memory.Infrastructure;
using MemoryAggregate = PrismRag.Memory.Domain.Memory;

namespace PrismRag.Memory.Application;

/// <summary>Something a memory holds, as the forgetting policy weighs it: what it is, when it came and what it counts for.</summary>
/// <param name="Id">The message's or the item's id.</param>
/// <param name="IsMessage">True for a raw message, false for an item.</param>
/// <param name="At">When it came: a message when it was said, an item when it was extracted.</param>
/// <param name="SizeBytes">How many bytes it counts for.</param>
internal sealed record HeldEntry(Guid Id, bool IsMessage, DateTimeOffset At, int SizeBytes);

/// <summary>
/// First in, first out (FR-MEM-004): when a memory holds more than its limit, its oldest raw messages and items, together
/// in the order they came, are removed until it is within the limit again. A message whose items wait to be extracted is
/// kept, so that what it says is not lost before it is read.
/// </summary>
internal sealed class ForgettingPolicy(MemoryDbContext context, MemoryIndex index)
{
    /// <summary>The entries to remove, oldest first, until the excess is made up; none when there is none.</summary>
    public static IReadOnlyList<HeldEntry> Evict(IEnumerable<HeldEntry> held, long excess)
    {
        ArgumentNullException.ThrowIfNull(held);
        var evicted = new List<HeldEntry>();
        var freed = 0L;
        foreach (var entry in held.OrderBy(entry => entry.At).ThenBy(entry => entry.IsMessage ? 0 : 1).ThenBy(entry => entry.Id))
        {
            if (freed >= excess)
            {
                break;
            }

            evicted.Add(entry);
            freed += entry.SizeBytes;
        }

        return evicted;
    }

    /// <summary>Removes the memory's oldest messages and items until it is within its limit, and their records.</summary>
    public async Task<int> ApplyAsync(MemoryAggregate memory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(memory);
        if (memory.Excess == 0)
        {
            return 0;
        }

        var messages = await context.Messages.AsNoTracking().Where(message => message.MemoryId == memory.Id && message.ExtractedAt != null)
            .Select(message => new HeldEntry(message.Id, true, message.At, message.SizeBytes)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var items = await context.Items.AsNoTracking().Where(item => item.MemoryId == memory.Id)
            .Select(item => new HeldEntry(item.Id, false, item.CreatedAt, item.SizeBytes)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var evicted = Evict(messages.Concat(items), memory.Excess);
        if (evicted.Count == 0)
        {
            return 0;
        }

        var messageIds = evicted.Where(entry => entry.IsMessage).Select(entry => entry.Id).ToList();
        var itemIds = evicted.Where(entry => !entry.IsMessage).Select(entry => entry.Id).ToList();
        await index.RemoveAsync(memory, [.. messageIds, .. itemIds], cancellationToken).ConfigureAwait(false);
        await context.Messages.Where(message => messageIds.Contains(message.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.Items.Where(item => itemIds.Contains(item.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        memory.Grow(-evicted.Sum(entry => (long)entry.SizeBytes));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return evicted.Count;
    }
}
