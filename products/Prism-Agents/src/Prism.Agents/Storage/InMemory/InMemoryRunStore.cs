using Prism.Agents.Runs;
using Prism.Agents.Tenancy;
using static Prism.Agents.Storage.InMemory.InMemoryStoreState;

namespace Prism.Agents.Storage.InMemory;

/// <summary>The runs, in memory (design 02, section 11). Creation, its session and input, the idempotency key and the quota on concurrent runs
/// are one atomic step. Past the capacity per tenant, the oldest finished runs are evicted first.</summary>
public sealed class InMemoryRunStore : IRunStore
{
    private readonly InMemoryStoreState _state;

    internal InMemoryRunStore(InMemoryStoreState state) => _state = state;

    /// <inheritdoc />
    public StoreDescriptor Descriptor => InMemoryStores.Descriptor;

    /// <inheritdoc />
    public ValueTask<RunAdmission> CreateAsync(TenantId tenant, NewRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ct.ThrowIfCancellationRequested();
        var input = InMemorySessionStore.Redacted(_state.Content, tenant, run.Input);
        lock (_state.Gate)
        {
            var data = _state.For(tenant);
            var existing = data.Runs.GetValueOrDefault(run.Id)?.Record
                ?? (run.IdempotencyKey is { } key && data.IdempotencyKeys.TryGetValue(key, out var keyed) ? data.Runs[keyed].Record : null);
            if (existing is not null)
            {
                var same = string.Equals(existing.RequestHash, run.RequestHash, StringComparison.Ordinal);
                return ValueTask.FromResult(new RunAdmission(same ? RunAdmissionOutcome.Existing : RunAdmissionOutcome.IdempotencyConflict, existing, 0));
            }

            // A child's reservation from its tree's budget is a conditional write on the root (ORC-4): the root's tree version must be the one the
            // reservation was computed at, and moves on with the child's creation.
            RunEntry? root = null;
            if (run.ExpectedTreeVersion is { } expected && run.RootRun is { } rootId && rootId != run.Id)
            {
                root = data.Runs.GetValueOrDefault(rootId);
                if (root is null || root.Record.TreeVersion != expected)
                {
                    return ValueTask.FromResult(new RunAdmission(RunAdmissionOutcome.TreeChanged, null, 0));
                }
            }

            // One run at a time advances a session (design 07, section 2), checked under the gate that the creation holds.
            if (run.ExclusiveSession && data.Runs.Values.Select(r => r.Record).Where(r => r.Session == run.Session && !r.IsTerminal)
                    .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id.Value, StringComparer.Ordinal).FirstOrDefault() is { } holder)
            {
                return ValueTask.FromResult(new RunAdmission(RunAdmissionOutcome.SessionBusy, holder, 0));
            }

            var active = data.Runs.Values.Count(r => r.Record.ParentRun is null && r.Record.Status is RunStatus.Pending or RunStatus.Running);
            if (run.ParentRun is null && run.ConcurrentRunLimit is { } limit && active >= limit)
            {
                return ValueTask.FromResult(new RunAdmission(RunAdmissionOutcome.QuotaExceeded, null, active));
            }

            var session = InMemorySessionStore.GetOrCreate(_state, data, tenant, run.Session, run.SessionDefaults);
            InMemorySessionStore.Append(session, tenant, input);
            var record = new RunRecord
            {
                Tenant = tenant,
                Id = run.Id,
                RootRun = run.RootRun ?? run.Id,
                ParentRun = run.ParentRun,
                ParentCallId = run.ParentCallId,
                Depth = run.Depth,
                Session = run.Session,
                User = run.User,
                AgentName = run.AgentName,
                AgentVersion = run.AgentVersion,
                ConfigHash = run.ConfigHash,
                IdempotencyKey = run.IdempotencyKey,
                RequestHash = run.RequestHash,
                SettingsVersion = run.SettingsVersion,
                Limits = run.Limits,
                DryRun = run.DryRun,
                TraceParent = run.TraceParent,
                Mode = run.Mode,
                Status = RunStatus.Pending,
                StatusAt = run.CreatedAt,
                CreatedAt = run.CreatedAt,
            };
            data.Runs[run.Id] = new RunEntry(record);
            if (root is not null)
            {
                root.Record = root.Record with { TreeVersion = root.Record.TreeVersion + 1 };
            }

            if (run.IdempotencyKey is { } newKey)
            {
                data.IdempotencyKeys[newKey] = run.Id;
            }

            Evict(data);
            return ValueTask.FromResult(new RunAdmission(RunAdmissionOutcome.Created, record, active + (run.ParentRun is null ? 1 : 0)));
        }
    }

    /// <inheritdoc />
    public ValueTask<RunRecord?> GetAsync(TenantId tenant, RunId run, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            return ValueTask.FromResult(_state.Find(tenant)?.Runs.GetValueOrDefault(run)?.Record);
        }
    }

    /// <inheritdoc />
    public ValueTask<RunRecord?> FindByIdempotencyKeyAsync(TenantId tenant, string idempotencyKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(idempotencyKey);
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            var data = _state.Find(tenant);
            return ValueTask.FromResult(data is not null && data.IdempotencyKeys.TryGetValue(idempotencyKey, out var run) ? data.Runs[run].Record : null);
        }
    }

    /// <inheritdoc />
    public ValueTask<Page<RunRecord>> ListAsync(TenantId tenant, RunQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            var runs = (_state.Find(tenant)?.Runs.Values.Select(r => r.Record) ?? [])
                .Where(r => query.Session is not { } session || r.Session == session)
                .Where(r => query.Status is not { } status || r.Status == status)
                .Where(r => query.RootRun is not { } rootRun || r.RootRun == rootRun)
                .Where(r => query.Agent is not { } agent || string.Equals(r.AgentName, agent, StringComparison.Ordinal))
                .Where(r => query.CreatedFrom is not { } from || r.CreatedAt >= from)
                .Where(r => query.CreatedBefore is not { } before || r.CreatedAt < before);
            return ValueTask.FromResult(Keyset.Page(runs, r => r.CreatedAt, r => r.Id.Value, query.Limit, query.Cursor));
        }
    }

    /// <inheritdoc />
    public ValueTask SetHostReferenceAsync(TenantId tenant, RunId run, string hostReference, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(hostReference);
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            var entry = Entry(tenant, run);
            entry.Record = entry.Record with { HostReference = hostReference };
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<bool> ProjectAsync(TenantId tenant, RunId run, RunProjection projection, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(projection);
        ct.ThrowIfCancellationRequested();
        var output = _state.Content.Redact(tenant, projection.End?.Output);
        var structured = _state.Content.Redact(tenant, projection.End?.StructuredOutput);
        lock (_state.Gate)
        {
            var entry = Entry(tenant, run);
            var record = entry.Record;
            if (projection.Sequence <= record.ProjectedSequence || record.IsTerminal)
            {
                return ValueTask.FromResult(false);
            }

            record = record with
            {
                Status = projection.Status,
                StatusAt = projection.At,
                ProjectedSequence = projection.Sequence,
                StartedAt = record.StartedAt ?? (projection.Status == RunStatus.Pending ? null : projection.At),
            };
            if (record.IsTerminal)
            {
                record = record with { FinishedAt = projection.At };
                if (projection.End is { } end && record.EndReason is null)
                {
                    record = record with
                    {
                        EndReason = end.Reason,
                        Output = output,
                        StructuredOutput = structured,
                        Error = end.Error,
                    };
                }
            }

            entry.Record = record;
            if (record.IsTerminal)
            {
                RedactWaitingSteps(tenant, entry);
            }

            return ValueTask.FromResult(true);
        }
    }

    // A run that ends while a step waits (an expiry, a cancellation, a limit) keeps no exact content: what a resumed step would have needed
    // exactly is replaced by its redacted form in the end's own write, as a step's commit does for its step (WP-9.4, R-20; design 02, section 9).
    private void RedactWaitingSteps(TenantId tenant, RunEntry entry)
    {
        var content = _state.Content;
        if (!content.Redacts || content.AllowLossyResume)
        {
            return;
        }

        foreach (var step in entry.Steps.Values.Where(s => s.Record.State != StepState.Committed))
        {
            step.Record = step.Record with { Response = step.Record.Response with { Response = content.Redact(tenant, step.Record.Response.Response) } };
            var calls = step.Calls.Select(c => c with { Arguments = content.Redact(tenant, c.Arguments), EffectiveArguments = content.Redact(tenant, c.EffectiveArguments) }).ToList();
            step.Calls.Clear();
            step.Calls.AddRange(calls);
        }
    }

    /// <inheritdoc />
    public ValueTask DeleteAsync(TenantId tenant, RunId run, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            if (_state.Find(tenant) is { } data)
            {
                RemoveRun(data, run);
            }
        }

        return ValueTask.CompletedTask;
    }

    private RunEntry Entry(TenantId tenant, RunId run) =>
        _state.Find(tenant)?.Runs.GetValueOrDefault(run) ?? throw new InvalidOperationException($"The tenant '{tenant}' has no run '{run}'.");

    private void Evict(TenantData data)
    {
        var excess = data.Runs.Count - _state.Options.MaxRunsPerTenant;
        if (excess <= 0)
        {
            return;
        }

        foreach (var old in data.Runs.Values.Select(r => r.Record).Where(r => r.IsTerminal).OrderBy(r => r.FinishedAt ?? r.CreatedAt).Take(excess).ToList())
        {
            RemoveRun(data, old.Id);
        }
    }
}
