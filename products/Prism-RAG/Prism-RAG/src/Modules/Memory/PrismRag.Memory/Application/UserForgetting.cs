using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Hosting;
using PrismRag.Memory.Contracts;
using PrismRag.Memory.Domain;
using PrismRag.Memory.Infrastructure;
using PrismRag.SharedKernel;

namespace PrismRag.Memory.Application;

/// <summary>
/// Forgetting an end user (L07, section 5.3; C6.4): in every memory of the tenant, the user's messages and items go, rows
/// and records; another user's item that rested on a message of theirs loses that source, and an item left with no source
/// goes unless the memory is shared. The size of each memory follows. The caller is the user themselves, or a tenant
/// administrator (the permission to manage members). It is idempotent, and audited as <c>memory.user_forgotten</c>.
/// </summary>
internal sealed class UserForgetting(MemoryDbContext context, MemoryIndex index, IKnowledgeContext caller, IKnowledgeAuthorizer permissions, TimeProvider clock, IAuditRecorder? audit = null)
{
    /// <summary>The longest subject.</summary>
    public const int MaximumSubject = 200;

    /// <summary>The key scope a tenant administrator's key needs to forget another user.</summary>
    public const string AdministratorScope = "admin";

    public async Task<Result<UserForgetReport>> ForgetUserAsync(string subject, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(subject) || subject.Length > MaximumSubject)
        {
            return Error.Validation("memory.subject_invalid", $"subject: name the end user, at most {MaximumSubject} characters.");
        }

        var tenant = caller.Tenant;
        if (caller.Principal?.Subject != subject && !caller.IsSystem
            && await permissions.DecideAsync(Permission.ManageMembers, ResourceRef.ForWorkspace(tenant), AdministratorScope, cancellationToken).ConfigureAwait(false) != PermissionDecision.Allow)
        {
            return Error.Forbidden("memory.forget_forbidden", "Only the user themselves, or a tenant administrator, may forget a user.");
        }

        var counts = new List<MemoryForgetCount>();
        foreach (var memory in await context.Memories.OrderBy(memory => memory.Name).ToListAsync(cancellationToken).ConfigureAwait(false))
        {
            var messages = await context.Messages.Where(message => message.MemoryId == memory.Id && message.EndUser == subject).ToListAsync(cancellationToken).ConfigureAwait(false);
            var items = await context.Items.Where(item => item.MemoryId == memory.Id && item.EndUser == subject).ToListAsync(cancellationToken).ConfigureAwait(false);
            var gone = messages.Select(message => message.Id).ToArray();

            // Other users' items that rested on the user's messages lose those sources.
            var orphaned = new List<MemoryItem>();
            if (gone.Length > 0)
            {
                var others = await context.Items.Where(item => item.MemoryId == memory.Id && (item.EndUser == null || item.EndUser != subject) && item.SourceMessageIds.Any(id => gone.Contains(id)))
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var other in others)
                {
                    other.SourceMessageIds = [.. other.SourceMessageIds.Where(id => !gone.Contains(id))];
                    if (other.SourceMessageIds.Length == 0 && memory.Isolation != MemoryIsolations.Shared)
                    {
                        orphaned.Add(other);
                    }
                }
            }

            if (messages.Count == 0 && items.Count == 0 && orphaned.Count == 0)
            {
                continue;
            }

            var removedItems = items.Concat(orphaned).ToList();
            try
            {
                await index.RemoveAsync(memory, [.. gone, .. removedItems.Select(item => item.Id)], cancellationToken).ConfigureAwait(false);
            }
            catch (Abstractions.Errors.CollectionNotFoundException)
            {
                // A memory nothing was indexed for yet has no records to remove.
            }

            context.Messages.RemoveRange(messages);
            context.Items.RemoveRange(removedItems);
            memory.Grow(-(messages.Sum(message => (long)message.SizeBytes) + removedItems.Sum(item => (long)item.SizeBytes)));
            counts.Add(new MemoryForgetCount(memory.Id, memory.Name, messages.Count, removedItems.Count));
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var report = new UserForgetReport(counts, new MemoryForgetTotal(counts.Sum(count => count.Messages), counts.Sum(count => count.Items)));
        if (audit is not null)
        {
            await audit.RecordAsync(new KnowledgeAuditRecord(tenant, caller.Principal is { } who ? System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(who.Kind.ToString()) : "system", caller.Principal?.Subject, "memory.user_forgotten", "end_user", subject, "success", clock.GetUtcNow())
            {
                Details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["memories"] = counts.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["messages"] = report.Total.Messages.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["items"] = report.Total.Items.ToString(System.Globalization.CultureInfo.InvariantCulture),
                },
            }, cancellationToken).ConfigureAwait(false);
        }

        return report;
    }
}
