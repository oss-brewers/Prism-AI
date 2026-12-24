using System.Runtime.CompilerServices;
using System.Text.Json;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using static Prism.Agents.Storage.InMemory.InMemoryStoreState;

namespace Prism.Agents.Storage.InMemory;

/// <summary>The sessions and their messages, in memory (design 02, section 11). An append is conditional on the session's next sequence. Past
/// the capacity per tenant, the least recently updated sessions with no run in flight are evicted first.</summary>
public sealed class InMemorySessionStore : ISessionStore
{
    private readonly InMemoryStoreState _state;

    internal InMemorySessionStore(InMemoryStoreState state) => _state = state;

    /// <inheritdoc />
    public StoreDescriptor Descriptor => InMemoryStores.Descriptor;

    /// <inheritdoc />
    public ValueTask<SessionRecord> GetOrCreateAsync(TenantId tenant, SessionId session, NewSession defaults, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            return ValueTask.FromResult(GetOrCreate(_state, _state.For(tenant), tenant, session, defaults).Record);
        }
    }

    /// <inheritdoc />
    public ValueTask<SessionRecord?> GetAsync(TenantId tenant, SessionId session, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            return ValueTask.FromResult(_state.Find(tenant)?.Sessions.GetValueOrDefault(session)?.Record);
        }
    }

    /// <inheritdoc />
    public ValueTask<SessionAppendResult> AppendAsync(TenantId tenant, SessionId session, long expectedNextSeq, IReadOnlyList<NewMessage> messages, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ct.ThrowIfCancellationRequested();
        var redacted = Redacted(_state.Content, tenant, messages);
        lock (_state.Gate)
        {
            var entry = _state.Find(tenant)?.Sessions.GetValueOrDefault(session)
                ?? throw new InvalidOperationException($"The tenant '{tenant}' has no session '{session}'; create it before appending to it.");
            if (entry.Record.NextSeq != expectedNextSeq)
            {
                return ValueTask.FromResult(new SessionAppendResult(false, entry.Record.NextSeq));
            }

            Append(entry, tenant, redacted);
            return ValueTask.FromResult(new SessionAppendResult(true, entry.Record.NextSeq));
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<StoredMessage> ReadMessagesAsync(TenantId tenant, SessionId session, MessageRange range, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(range);
        List<StoredMessage> messages;
        lock (_state.Gate)
        {
            messages = _state.Find(tenant)?.Sessions.GetValueOrDefault(session)?.Messages
                .Where(m => m.Seq >= range.FromSeq && (range.ToSeq is not { } to || m.Seq < to)).ToList() ?? [];
        }

        foreach (var message in messages)
        {
            ct.ThrowIfCancellationRequested();
            yield return message;
        }

        await Task.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<Page<SessionRecord>> ListAsync(TenantId tenant, SessionQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            var sessions = (_state.Find(tenant)?.Sessions.Values.Select(s => s.Record) ?? []).Where(s => query.User is not { } user || s.User == user);
            return ValueTask.FromResult(Keyset.Page(sessions, s => s.CreatedAt, s => s.Id.Value, query.Limit, query.Cursor));
        }
    }

    /// <inheritdoc />
    public ValueTask DeleteAsync(TenantId tenant, SessionId session, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            if (_state.Find(tenant) is { } data)
            {
                Remove(data, session);
            }
        }

        return ValueTask.CompletedTask;
    }

    // Callers hold the gate.
    internal static SessionEntry GetOrCreate(InMemoryStoreState state, TenantData data, TenantId tenant, SessionId session, NewSession defaults)
    {
        if (data.Sessions.TryGetValue(session, out var entry))
        {
            return entry;
        }

        entry = new SessionEntry(new SessionRecord
        {
            Tenant = tenant,
            Id = session,
            User = defaults.User,
            EntryAgent = defaults.EntryAgent,
            ActiveAgent = defaults.EntryAgent,
            CreatedAt = defaults.CreatedAt,
            UpdatedAt = defaults.CreatedAt,
            ExpiresAt = defaults.ExpiresAt,
        });
        data.Sessions[session] = entry;
        var excess = data.Sessions.Count - state.Options.MaxSessionsPerTenant;
        if (excess > 0)
        {
            var busy = data.Runs.Values.Where(r => !r.Record.IsTerminal).Select(r => r.Record.Session).ToHashSet();
            foreach (var old in data.Sessions.Values.Select(s => s.Record).Where(s => s.Id != session && !busy.Contains(s.Id))
                .OrderBy(s => s.UpdatedAt).Take(excess).ToList())
            {
                Remove(data, old.Id);
            }
        }

        return entry;
    }

    // Redacts messages before anything is written, so that a redactor that fails leaves nothing behind (SEC-8, SEC-9).
    internal static IReadOnlyList<(NewMessage Message, JsonElement Stored)> Redacted(ContentProtector content, TenantId tenant, IEnumerable<NewMessage> messages) =>
        [.. messages.Select(m => (m, content.Redact(tenant, m.Content)))];

    // Callers hold the gate. Each message is kept as redacted, with the SHA-256 of what it was.
    internal static void Append(SessionEntry entry, TenantId tenant, IReadOnlyList<(NewMessage Message, JsonElement Stored)> messages)
    {
        var record = entry.Record;
        var next = record.NextSeq;
        var updated = record.UpdatedAt;
        foreach (var (message, stored) in messages)
        {
            entry.Messages.Add(new StoredMessage
            {
                Tenant = tenant,
                Session = record.Id,
                Seq = next++,
                Run = message.Run,
                Step = message.Step,
                Ordinal = message.Ordinal,
                Role = message.Role,
                AuthorAgent = message.AuthorAgent,
                Content = stored.Clone(),
                ContentSha256 = Sha256(message.Content),
                Tokens = message.Tokens,
                CreatedAt = message.CreatedAt,
            });
            updated = message.CreatedAt > updated ? message.CreatedAt : updated;
        }

        entry.Record = record with { NextSeq = next, UpdatedAt = updated };
    }

    private static void Remove(TenantData data, SessionId session)
    {
        data.Sessions.Remove(session);
        foreach (var run in data.Runs.Values.Where(r => r.Record.Session == session).Select(r => r.Record.Id).ToList())
        {
            RemoveRun(data, run);
        }

        foreach (var file in data.Files.Values.Where(f => f.Record.Session == session).Select(f => f.Record.Id).ToList())
        {
            data.Files.Remove(file);
        }
    }
}
