using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Memory.Contracts;
using PrismRag.Memory.Domain;
using PrismRag.Memory.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using MemoryAggregate = PrismRag.Memory.Domain.Memory;

namespace PrismRag.Memory.Application;

/// <summary>
/// The memories as agents, nodes and the API write and search them (FR-MEM-006, FR-MEM-007, FR-MEM-009). A write keeps the
/// messages and queues their extraction in one transaction, and returns. A search runs the hybrid query of design document
/// 06, section 17 (full text and vectors, weighted, without a rerank, the top five by default) over each memory's items and
/// raw messages that are not forgotten, of the types asked for, confined to the end user where the memory keeps end users
/// apart, and merges the memories' hits by score.
/// </summary>
internal sealed class MemoryService(MemoryDbContext context, MemoryIndex index, IJobScheduler jobs, TimeProvider clock, IServiceProvider? services = null) : IMemoryService
{
    /// <inheritdoc />
    public Task<Result<UserForgetReport>> ForgetUserAsync(string subject, CancellationToken cancellationToken) =>
        services?.GetService(typeof(UserForgetting)) is UserForgetting forgetting
            ? forgetting.ForgetUserAsync(subject, cancellationToken)
            : Task.FromResult<Result<UserForgetReport>>(Error.NotImplemented("memory.forget_unavailable", "This host cannot forget a user."));

    /// <summary>The most messages one write holds.</summary>
    public const int MaximumMessages = 100;

    /// <summary>The most hits one search returns.</summary>
    public const int MaximumTopN = 50;

    public static readonly Error NotFound = Error.NotFound(MemoryErrors.NotFound, "The memory does not exist, or you cannot see it.");

    // The decision the route's permission filter takes on a write: edit the memory, with the scope a key needs to write.
    private async Task<Error?> RefusalAsync(MemoryAggregate held, CancellationToken cancellationToken)
    {
        if (services?.GetService(typeof(IKnowledgeAuthorizer)) is not IKnowledgeAuthorizer authorizer)
        {
            return null;
        }

        var resource = new ResourceRef(held.TenantId, MemoryResources.Memory, held.Id.ToString(), held.OwnerSubject, held.SharingScope);
        return await authorizer.DecideAsync(Permission.Edit, resource, Endpoints.MemoryEndpointModule.UseScope, cancellationToken).ConfigureAwait(false) switch
        {
            PermissionDecision.Allow => null,
            PermissionDecision.DenyForbidden => Error.Forbidden(PermissionErrorCodes.Forbidden, "Your role, or your key's scope, does not allow this."),
            _ => NotFound,
        };
    }

    public async Task<Result<MemoryWriteReceipt>> WriteAsync(Guid memory, IReadOnlyList<MemoryMessageInput> messages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (Problems(messages) is { } invalid)
        {
            return invalid;
        }

        // A write and an extraction both change the memory's size; the one that loses the race reads it again.
        for (var attempt = 1; ; attempt++)
        {
            if (await context.Memories.FirstOrDefaultAsync(found => found.Id == memory, cancellationToken).ConfigureAwait(false) is not { } held)
            {
                return NotFound;
            }

            // In process the contract decides as the route does (C6.6): the caller may edit the memory, or it is not found.
            if (attempt == 1 && await RefusalAsync(held, cancellationToken).ConfigureAwait(false) is { } refused)
            {
                return refused;
            }

            var now = clock.GetUtcNow();
            var seq = held.Append(messages.Count, now);
            var written = new List<Guid>(messages.Count);
            foreach (var input in messages)
            {
                var message = new MemoryMessage
                {
                    Id = IdFactory.System.NewGuid(),
                    TenantId = held.TenantId,
                    MemoryId = held.Id,
                    Seq = seq++,
                    Role = input.Role,
                    Content = input.Content,
                    AgentId = Tag(input.AgentId),
                    SessionId = Tag(input.SessionId),
                    EndUser = Tag(input.EndUser),
                    At = input.At ?? now,
                    SizeBytes = MemorySizes.Of(input.Content),
                };
                context.Messages.Add(message);
                held.Grow(message.SizeBytes);
                written.Add(message.Id);
            }

            MemoryExtractionJob.Schedule(jobs, context, held, IdFactory.System);
            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return new MemoryWriteReceipt(held.Id, written);
            }
            catch (DbUpdateConcurrencyException) when (attempt < 5)
            {
                context.ChangeTracker.Clear();
            }
        }
    }

    public async Task<Result<IReadOnlyList<MemoryHit>>> SearchAsync(MemoryQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Types?.FirstOrDefault(type => !MemoryTypes.All.Contains(type, StringComparer.Ordinal)) is { } unknown)
        {
            return new ValidationError([new("types", $"The types are {string.Join(", ", MemoryTypes.All)}; {unknown} is not one.")], MemoryErrors.Invalid);
        }

        var text = query.Text?.Trim() ?? string.Empty;
        var ids = (query.Memories ?? []).Distinct().ToList();
        if (text.Length == 0 || ids.Count == 0)
        {
            return Array.Empty<MemoryHit>();
        }

        var memories = await context.Memories.AsNoTracking().Where(memory => ids.Contains(memory.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (memories.Count < ids.Count)
        {
            return NotFound;
        }

        var top = Math.Clamp(query.TopN, 1, MaximumTopN);
        var hits = new List<MemoryHit>();
        // A memory that never held messages has no records, and needs no vector.
        foreach (var model in memories.Where(memory => memory.Locked).GroupBy(memory => memory.EmbeddingModel, StringComparer.Ordinal))
        {
            var vector = index.Capabilities.HasFlag(SearchCapabilities.Dense)
                ? (await index.EmbedAsync(model.First(), [text], ModelLane.Interactive, cancellationToken).ConfigureAwait(false))[0]
                : ReadOnlyMemory<float>.Empty;
            foreach (var memory in model)
            {
                hits.AddRange(await SearchAsync(memory, query, text, vector, top, cancellationToken).ConfigureAwait(false));
            }
        }

        return hits.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Id).Take(top).ToList();
    }

    /// <summary>The filter of a memory's search: the types it keeps that are asked for, not forgotten, and the tags asked for.</summary>
    public static Filter? FilterOf(MemoryAggregate memory, MemoryQuery query)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(query);
        var types = (query.Types ?? memory.Types).Where(memory.Keeps).Distinct(StringComparer.Ordinal).ToList();
        if (types.Count == 0)
        {
            return null;
        }

        var filters = new List<Filter>
        {
            Filter.In(IndexFields.Kind, [.. types.Select(type => (FilterValue)type)]),
            Filter.Not(Filter.Eq(IndexFields.Forgotten, true)),
        };
        if (Tag(query.AgentId) is { } agent)
        {
            filters.Add(Filter.Eq(IndexFields.AgentId, agent));
        }

        if (Tag(query.SessionId) is { } session)
        {
            filters.Add(Filter.Eq(IndexFields.SessionId, session));
        }

        // A memory that keeps end users apart answers each for themselves; a shared one for everyone unless told otherwise.
        if (memory.Isolation == MemoryIsolations.PerUser || query.MatchEndUser)
        {
            filters.Add(Tag(query.EndUser) is { } user ? Filter.Eq(IndexFields.EndUser, user) : Filter.Not(Filter.Exists(IndexFields.EndUser)));
        }

        if (query.From is not null || query.To is not null)
        {
            filters.Add(Filter.Range(IndexFields.At, query.From is { } from ? (FilterValue?)from : null, query.To is { } to ? (FilterValue?)to : null));
        }

        return Filter.And([.. filters]);
    }

    private async Task<IReadOnlyList<MemoryHit>> SearchAsync(MemoryAggregate memory, MemoryQuery query, string text, ReadOnlyMemory<float> vector, int top, CancellationToken cancellationToken)
    {
        if (FilterOf(memory, query) is not { } filter || !memory.Locked)
        {
            return [];
        }

        var request = new SearchRequest(MemoryIndex.Scope(memory))
        {
            Lexical = index.Capabilities.HasFlag(SearchCapabilities.Lexical) ? new LexicalQuery { RawText = text, Fields = [new FieldBoost(IndexFields.Text)], K = top * 4 } : null,
            Dense = vector.IsEmpty ? null : new DenseQuery(vector, top * 4),
            Filter = filter,
            Limit = top,
        };
        if (!request.HasQuery)
        {
            return [];
        }

        SearchResponse found;
        try
        {
            found = await index.Of(memory).SearchAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Abstractions.Errors.PermanentPortException)
        {
            // A memory whose records were never written has no collection yet.
            return [];
        }

        return [.. found.Hits.Where(hit => Guid.TryParse(hit.Record.Id, out _)).Select(hit => new MemoryHit(
            memory.Id,
            Guid.Parse(hit.Record.Id),
            hit.Record.Fields.GetValueOrDefault(IndexFields.Kind)?.ToString() ?? MemoryTypes.Raw,
            hit.Record.Fields.GetValueOrDefault(IndexFields.Text)?.ToString() ?? string.Empty,
            hit.Score)
        {
            At = Instant(hit.Record.Fields.GetValueOrDefault(IndexFields.At)),
            EndUser = hit.Record.Fields.GetValueOrDefault(IndexFields.EndUser)?.ToString(),
        })];
    }

    /// <summary>The instant of a hit, in whichever form the search store gives it back; null when it is none.</summary>
    internal static DateTimeOffset? Instant(object? value) => value switch
    {
        DateTimeOffset instant => instant,
        DateTime time => new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)),
        JsonElement { ValueKind: JsonValueKind.String } element when element.TryGetDateTimeOffset(out var parsed) => parsed,
        string written when DateTimeOffset.TryParse(written, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) => parsed,
        _ => null,
    };

    private static string? Tag(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static ValidationError? Problems(IReadOnlyList<MemoryMessageInput> messages)
    {
        var failures = new List<KeyValuePair<string, string>>();
        if (messages.Count is 0 or > MaximumMessages)
        {
            failures.Add(new("messages", $"Write 1 to {MaximumMessages} messages at a time."));
        }

        for (var at = 0; at < messages.Count && failures.Count < 10; at++)
        {
            var message = messages[at];
            if (message is null)
            {
                failures.Add(new($"messages[{at}]", "A message is an object."));
                continue;
            }

            if (!MemoryRoles.All.Contains(message.Role, StringComparer.Ordinal))
            {
                failures.Add(new($"messages[{at}].role", "The role is user or assistant."));
            }

            if (string.IsNullOrWhiteSpace(message.Content) || message.Content.Length > MemoryMessage.MaximumContentLength)
            {
                failures.Add(new($"messages[{at}].content", $"A message says something, in at most {MemoryMessage.MaximumContentLength} characters."));
            }

            if (new[] { message.AgentId, message.SessionId, message.EndUser }.Any(tag => tag is { Length: > MemoryMessage.MaximumTagLength }))
            {
                failures.Add(new($"messages[{at}]", $"An agent, a session and an end user are named in at most {MemoryMessage.MaximumTagLength} characters."));
            }
        }

        return failures.Count == 0 ? null : new ValidationError(failures, MemoryErrors.Invalid);
    }
}
