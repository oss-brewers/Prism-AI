using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PrismRag.Abstractions.Agents;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Runs.InProcess;

/// <summary>
/// Wakes the observers of a run in this process when an event of it is stored, here or, through the listener, on
/// another replica. A wake-up says only that something may have changed; an observer reads what did.
/// </summary>
internal sealed class RunSignals
{
    private readonly ConcurrentDictionary<RunId, TaskCompletionSource> _waiting = new();

    /// <summary>Completes at the next wake-up of the run. Taken before reading, so that no wake-up in between is missed.</summary>
    public Task NextAsync(RunId run, CancellationToken cancellationToken) => _waiting.GetOrAdd(run, _ => New()).Task.WaitAsync(cancellationToken);

    /// <summary>Wakes the observers of the run.</summary>
    public void Pulse(RunId run)
    {
        if (_waiting.TryRemove(run, out var waiting))
        {
            waiting.TrySetResult();
        }
    }

    private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>The channel the built-in host's replicas tell one another on, and what they say.</summary>
internal static class RunChannel
{
    /// <summary>The PostgreSQL notification channel.</summary>
    public const string Name = "prismrag_runs";

    /// <summary>An event of a run was stored, or the run came to rest: its observers read on.</summary>
    public static string Changed(RunId run) => "e|" + run.Value.ToString("D");

    /// <summary>A detached run waits for a replica with the runs role.</summary>
    public const string Pending = "p";

    /// <summary>A cancel was asked for a run: its holder stops it.</summary>
    public static string Cancel(RunId run) => "c|" + run.Value.ToString("D");

    /// <summary>Reads a notification.</summary>
    public static (char Kind, RunId? Run) Parse(string payload) =>
        payload.Length > 2 && payload[1] == '|' && Guid.TryParse(payload.AsSpan(2), out var id) ? (payload[0], RunId.FromGuid(id)) : (payload.Length > 0 ? payload[0] : ' ', null);

    /// <summary>Sends a notification on the context's connection; inside a transaction it is sent when the transaction commits.</summary>
    public static Task SendAsync(DbContext context, string payload, CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlRawAsync(PostgresDialect.Instance.Notify("channel", "payload"), [new NpgsqlParameter("channel", Name), new NpgsqlParameter("payload", payload)], cancellationToken);
}

/// <summary>
/// The events of the built-in host's runs, in <c>run_events</c>: appended with a gap-free sequence per run, under an
/// advisory lock on the run, and stored before anyone is told of them; read after a sequence. Every call runs in the
/// workspace scope of the run, so another workspace's runs are not there.
/// </summary>
internal static class RunEventStore
{
    /// <summary>How many events one read returns at most.</summary>
    public const int Page = 500;

    /// <summary>
    /// Appends an event with the next sequence of the run. With <paramref name="holder"/>, only while that replica holds
    /// the run's lease, so that a replica that lost its run writes nothing more; null is returned then.
    /// </summary>
    public static async Task<HostEvent?> AppendAsync(AiRuntimeDbContext context, RunId run, WorkspaceId workspace, HostEventData data, string? holder, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var key = run.Value.ToString("D");
        await context.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken).ConfigureAwait(false);
        if (holder is not null && !await context.Runs.AnyAsync(row => row.Id == run && row.LeaseOwner == holder, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var sequence = (await context.RunEvents.Where(row => row.RunId == run).MaxAsync(row => (long?)row.Seq, cancellationToken).ConfigureAwait(false) ?? 0) + 1;
        context.RunEvents.Add(new RunEventRow
        {
            WorkspaceId = workspace,
            RunId = run,
            Seq = sequence,
            Type = data.Kind,
            ExecutorId = data.ExecutorId,
            At = at,
            Data = data.Payload.GetRawText(),
        });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await RunChannel.SendAsync(context, RunChannel.Changed(run), cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        context.ChangeTracker.Clear();
        return new HostEvent(run, sequence, at, data.Kind, data.ExecutorId, data.Payload);
    }

    /// <summary>The run's events after a sequence, in order, at most <see cref="Page"/>.</summary>
    public static async Task<List<HostEvent>> ReadAsync(AiRuntimeDbContext context, RunId run, long afterSequence, CancellationToken cancellationToken)
    {
        var rows = await context.RunEvents.AsNoTracking()
            .Where(row => row.RunId == run && row.Seq > afterSequence)
            .OrderBy(row => row.Seq)
            .Take(Page)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(row => new HostEvent(row.RunId, row.Seq, row.At, row.Type, row.ExecutorId, Parse(row.Data)))];
    }

    /// <summary>The run's last sequence, or zero.</summary>
    public static async Task<long> LastSequenceAsync(AiRuntimeDbContext context, RunId run, CancellationToken cancellationToken) =>
        await context.RunEvents.Where(row => row.RunId == run).MaxAsync(row => (long?)row.Seq, cancellationToken).ConfigureAwait(false) ?? 0;

    public static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
