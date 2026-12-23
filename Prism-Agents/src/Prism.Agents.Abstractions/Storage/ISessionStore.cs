using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>The sessions of each tenant and their ordered messages (design 02, section 3; MEM-1). Every member takes the tenant first.</summary>
public interface ISessionStore
{
    /// <summary>What the store says of itself.</summary>
    StoreDescriptor Descriptor { get; }

    /// <summary>Reads a session, or creates it with the values given.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="session">The session.</param>
    /// <param name="defaults">The values of a new session.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The session.</returns>
    ValueTask<SessionRecord> GetOrCreateAsync(TenantId tenant, SessionId session, NewSession defaults, CancellationToken ct);

    /// <summary>Reads a session.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="session">The session.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The session, or null when the tenant has no such session.</returns>
    ValueTask<SessionRecord?> GetAsync(TenantId tenant, SessionId session, CancellationToken ct);

    /// <summary>Appends messages, conditionally on the session's next sequence: under contention, one writer appends and the others learn the
    /// sequence to read from.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="session">The session; it must exist.</param>
    /// <param name="expectedNextSeq">The next sequence the writer expects.</param>
    /// <param name="messages">The messages, in order.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>Whether they were appended, and the session's next sequence.</returns>
    ValueTask<SessionAppendResult> AppendAsync(TenantId tenant, SessionId session, long expectedNextSeq, IReadOnlyList<NewMessage> messages, CancellationToken ct);

    /// <summary>Reads a session's messages, in order.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="session">The session.</param>
    /// <param name="range">Which messages.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The messages; none when the tenant has no such session.</returns>
    IAsyncEnumerable<StoredMessage> ReadMessagesAsync(TenantId tenant, SessionId session, MessageRange range, CancellationToken ct);

    /// <summary>Lists a tenant's sessions in stable keyset pages.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="query">The filters and the page.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The page.</returns>
    ValueTask<Page<SessionRecord>> ListAsync(TenantId tenant, SessionQuery query, CancellationToken ct);

    /// <summary>Deletes a session with its messages and state, its runs with their journals, and their files (MEM-6).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="session">The session.</param>
    /// <param name="ct">Cancels the delete.</param>
    /// <returns>A task that completes when the session is gone.</returns>
    ValueTask DeleteAsync(TenantId tenant, SessionId session, CancellationToken ct);
}
