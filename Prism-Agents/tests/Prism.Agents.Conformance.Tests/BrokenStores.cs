using System.Runtime.CompilerServices;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Conformance.Stores;
using Prism.Agents.Storage;
using Prism.Agents.Storage.InMemory;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Conformance.Tests;

/// <summary>Which store of a set is broken, and how.</summary>
public enum Breakage
{
    /// <summary>The run store ignores the tenant: every tenant reads and writes one shared tenant.</summary>
    RunStoreIgnoresTenant,

    /// <summary>The journal commits unconditionally: every commit reports that it was applied.</summary>
    JournalCommitsUnconditionally,

    /// <summary>The session store loses order: messages come back in reverse.</summary>
    SessionStoreLosesOrder,
}

/// <summary>Stores broken on purpose, to show that each suite of TCK-STORE catches them (WP-1.3, <c>ConformanceKitSelfTests</c>).</summary>
public sealed class BrokenStoreFixture(Breakage breakage) : IStoreFixture
{
    private static readonly TenantId Shared = new("shared-by-all");

    public ValueTask<StoreSet> CreateStoresAsync(CancellationToken ct)
    {
        var stores = new InMemoryStores(new FakeTimeProvider());
        var set = new StoreSet(stores.Runs, stores.Journal, stores.Sessions, stores.Tenants, stores.Audit, stores.Files) { ContextItems = stores.ContextItems };
        return ValueTask.FromResult(breakage switch
        {
            Breakage.RunStoreIgnoresTenant => set with { Runs = new TenantBlindRunStore(stores.Runs) },
            Breakage.JournalCommitsUnconditionally => set with { Journal = new UnconditionalJournal(stores.Journal) },
            _ => set with { Sessions = new DisorderedSessionStore(stores.Sessions) },
        });
    }

    private sealed class TenantBlindRunStore(IRunStore inner) : IRunStore
    {
        public StoreDescriptor Descriptor => inner.Descriptor;

        public ValueTask<RunAdmission> CreateAsync(TenantId tenant, NewRun run, CancellationToken ct) => inner.CreateAsync(Shared, run, ct);

        public ValueTask<RunRecord?> GetAsync(TenantId tenant, RunId run, CancellationToken ct) => inner.GetAsync(Shared, run, ct);

        public ValueTask<RunRecord?> FindByIdempotencyKeyAsync(TenantId tenant, string idempotencyKey, CancellationToken ct) => inner.FindByIdempotencyKeyAsync(Shared, idempotencyKey, ct);

        public ValueTask<Page<RunRecord>> ListAsync(TenantId tenant, RunQuery query, CancellationToken ct) => inner.ListAsync(Shared, query, ct);

        public ValueTask SetHostReferenceAsync(TenantId tenant, RunId run, string hostReference, CancellationToken ct) => inner.SetHostReferenceAsync(Shared, run, hostReference, ct);

        public ValueTask<bool> ProjectAsync(TenantId tenant, RunId run, RunProjection projection, CancellationToken ct) => inner.ProjectAsync(Shared, run, projection, ct);

        public ValueTask DeleteAsync(TenantId tenant, RunId run, CancellationToken ct) => inner.DeleteAsync(Shared, run, ct);
    }

    private sealed class UnconditionalJournal(IStepJournal inner) : IStepJournal
    {
        public StoreDescriptor Descriptor => inner.Descriptor;

        public ValueTask<StepJournalView> ReadAsync(TenantId tenant, RunId run, int stepIndex, CancellationToken ct) => inner.ReadAsync(tenant, run, stepIndex, ct);

        public ValueTask RecordResponseAsync(TenantId tenant, RunId run, int stepIndex, ModelResponseRecord response, IReadOnlyList<ToolCallRecord> calls, CancellationToken ct) =>
            inner.RecordResponseAsync(tenant, run, stepIndex, response, calls, ct);

        public ValueTask RecordDecisionsAsync(TenantId tenant, RunId run, int stepIndex, IReadOnlyList<ToolCallDecision> decisions, CancellationToken ct) =>
            inner.RecordDecisionsAsync(tenant, run, stepIndex, decisions, ct);

        public ValueTask<int> MarkCallStartedAsync(TenantId tenant, RunId run, int stepIndex, string callId, DateTimeOffset startedAt, CancellationToken ct) =>
            inner.MarkCallStartedAsync(tenant, run, stepIndex, callId, startedAt, ct);

        public ValueTask RecordResultAsync(TenantId tenant, RunId run, int stepIndex, string callId, ToolResultRecord result, AuditRecordDraft audit, CancellationToken ct) =>
            inner.RecordResultAsync(tenant, run, stepIndex, callId, result, audit, ct);

        public async ValueTask<StepCommitResult> CommitStepAsync(TenantId tenant, RunId run, int stepIndex, StepCommit commit, CancellationToken ct)
        {
            await inner.CommitStepAsync(tenant, run, stepIndex, commit, ct);
            return StepCommitResult.Committed;
        }
    }

    private sealed class DisorderedSessionStore(ISessionStore inner) : ISessionStore
    {
        public StoreDescriptor Descriptor => inner.Descriptor;

        public ValueTask<SessionRecord> GetOrCreateAsync(TenantId tenant, SessionId session, NewSession defaults, CancellationToken ct) => inner.GetOrCreateAsync(tenant, session, defaults, ct);

        public ValueTask<SessionRecord?> GetAsync(TenantId tenant, SessionId session, CancellationToken ct) => inner.GetAsync(tenant, session, ct);

        public ValueTask<SessionAppendResult> AppendAsync(TenantId tenant, SessionId session, long expectedNextSeq, IReadOnlyList<NewMessage> messages, CancellationToken ct) =>
            inner.AppendAsync(tenant, session, expectedNextSeq, messages, ct);

        public async IAsyncEnumerable<StoredMessage> ReadMessagesAsync(TenantId tenant, SessionId session, MessageRange range, [EnumeratorCancellation] CancellationToken ct)
        {
            var all = await inner.ReadMessagesAsync(tenant, session, range, ct).ToListAsync(ct);
            all.Reverse();
            foreach (var message in all)
            {
                yield return message;
            }
        }

        public ValueTask<Page<SessionRecord>> ListAsync(TenantId tenant, SessionQuery query, CancellationToken ct) => inner.ListAsync(tenant, query, ct);

        public ValueTask DeleteAsync(TenantId tenant, SessionId session, CancellationToken ct) => inner.DeleteAsync(tenant, session, ct);
    }
}
