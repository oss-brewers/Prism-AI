using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace Prism.Agents.PrismWorkflow;

/// <summary>Keeps a run's record in step with its instance (design 08, section 3.6; STA-8, ADR-018): it reads the run's events stored after the
/// record's <c>projected_sequence</c>, which is the instance's sequence, tells every <see cref="IRunLifecycleHandler"/> of each lifecycle event among them, in order, with the event's own
/// identifier, and then writes the instance's status with the sequence it read up to, which only moves forward. An end that Prism AI Workflow
/// decided, where the engine wrote none, is written through the engine's seam. A projection repeated, or made by two processes at once, changes
/// nothing more than one would: the write is conditional on the sequence, and a handler may be told an event again, with the same identifier.
/// The record is never ahead of the instance: it holds what the instance had stored when it was read.</summary>
internal sealed class RunProjector(IServiceProvider services, IRunStore runs, IRunEndWriter ends, IEnumerable<IRunLifecycleHandler> handlers, TimeProvider time,
    ILogger<RunProjector>? logger = null)
{
    private const int HandlerAttempts = 3;

    // The runs whose mapper is kept at most; a run beyond it is read from its first event on each projection, as before.
    private const int MaxCursors = 10_000;
    private readonly IReadOnlyList<IRunLifecycleHandler> _handlers = [.. handlers];
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _delivered = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _deliveredUpTo = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Cursor> _cursors = new(StringComparer.Ordinal);
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    /// <summary>Projects the run of an instance.</summary>
    /// <param name="instanceId">The instance.</param>
    /// <param name="ct">Cancels the projection; what was written stays.</param>
    /// <returns>Whether the record changed.</returns>
    public async ValueTask<bool> ProjectInstanceAsync(string instanceId, CancellationToken ct)
    {
        WorkflowInstance? instance;
        using (TenantScope.BeginSystem("prism-agents: run projection"))
        {
            instance = await services.GetRequiredService<IInstanceStore>().GetAsync(instanceId, ct);
        }

        if (instance is null || AgentRunWorkflow.AgentOf(instance.WorkflowName) is null || !RunId.TryParse(instance.CorrelationId, out var run))
        {
            return false;
        }

        return await ProjectAsync(new TenantId(instance.TenantId), run, ct);
    }

    /// <summary>Projects a run.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the projection; what was written stays.</param>
    /// <returns>Whether the record changed.</returns>
    public async ValueTask<bool> ProjectAsync(TenantId tenant, RunId run, CancellationToken ct)
    {
        var gate = _gates.GetOrAdd($"{tenant}/{run}", _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            return await ProjectCoreAsync(tenant, run, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private async ValueTask<bool> ProjectCoreAsync(TenantId tenant, RunId run, CancellationToken ct)
    {
        var record = await runs.GetAsync(tenant, run, ct);
        if (record is null)
        {
            return false;
        }

        using var scope = TenantScope.Begin(tenant.Value);
        var instance = await services.GetRequiredService<IInstanceStore>().FindByIdempotencyKeyAsync(tenant.Value, run.ToString(), ct);
        if (instance is null || !string.Equals(instance.TenantId, tenant.Value, StringComparison.Ordinal))
        {
            return false;
        }

        // The record's projected_sequence is in the instance's sequence, so that a change of status that no run event carries, such as a park,
        // moves it too. What this projector delivered of a run whose record no longer moves, such as one its step's commit ended, is not
        // delivered again.
        var key = $"{tenant}/{run}";
        var from = Math.Max(record.ProjectedSequence, _deliveredUpTo.GetValueOrDefault(key));

        // The mapper of the run's last projection is kept, with what it learnt of the events before (approval and question requests), and
        // reads on from the last event it mapped, so that a run's projections read each of its events once (finding P-3 of WP-9.1). It is
        // taken out while in use and put back only when the projection succeeds: one that fails or is cancelled after the mapper read further
        // than it delivered leaves the next projection to read the instance again from its first event.
        _cursors.TryRemove(key, out var cursor);
        if (cursor is null || !string.Equals(cursor.InstanceId, instance.InstanceId, StringComparison.Ordinal))
        {
            cursor = new Cursor(instance.InstanceId, new PrismWorkflowEventMapper(record));
        }

        var mapper = cursor.Mapper;
        mapper.Refresh(record);
        var events = new List<RunHostEvent>();
        await foreach (var e in services.GetRequiredService<IEventStore>().ReadAsync(instance.InstanceId, mapper.InstanceSequence, ct))
        {
            if (mapper.Map(e) is { } mapped && e.Sequence > from)
            {
                events.Add(mapped);
            }
        }

        foreach (var e in events)
        {
            await DeliverAsync(tenant, run, e, ct);
        }

        _deliveredUpTo[key] = Math.Max(from, mapper.InstanceSequence);
        if (!record.IsTerminal && !instance.Status.IsTerminal() && _cursors.Count < MaxCursors)
        {
            // A run that has ended keeps no mapper: a projection after its end, which is rare, reads its events again.
            _cursors[key] = cursor;
        }

        if (record.IsTerminal)
        {
            return false;
        }

        var status = RunStatusMapper.Status(instance.Status, out _);
        if (instance.Status.IsTerminal() && status != RunStatus.Completed && RunStatusMapper.End(instance.Status, instance.TerminalReason) is { } end)
        {
            // An end that Prism AI Workflow decided (retries exhausted, a version gone, a cancellation): the record first reaches what was read,
            // and the engine's seam then writes the end once, above it.
            if (mapper.InstanceSequence > record.ProjectedSequence)
            {
                await runs.ProjectAsync(tenant, run, new RunProjection { Status = record.Status, Sequence = mapper.InstanceSequence, At = instance.UpdatedAt }, ct);
            }

            await ends.EndAsync(tenant, run, end, null, ct);
            return true;
        }

        if (mapper.InstanceSequence <= record.ProjectedSequence)
        {
            return false;
        }

        // A run that has started is never projected back to pending: an instance between two claims is, to the record, still running.
        if (status == RunStatus.Pending && record.Status != RunStatus.Pending)
        {
            status = record.Status;
        }

        return await runs.ProjectAsync(tenant, run, new RunProjection { Status = status, Sequence = mapper.InstanceSequence, At = instance.UpdatedAt }, ct);
    }

    private async ValueTask DeliverAsync(TenantId tenant, RunId run, RunHostEvent e, CancellationToken ct)
    {
        if (_handlers.Count == 0 || RunLifecycleEvent.KindOf(e.Event) is not { } kind)
        {
            return;
        }

        var delivery = new RunLifecycleEvent(e.Event.Id, kind, tenant, run, e.Event) { Redelivered = !_delivered.TryAdd(e.Event.Id, 0) };
        foreach (var handler in _handlers)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await handler.HandleAsync(attempt == 1 ? delivery : delivery with { Redelivered = true }, ct);
                    break;
                }
                catch (Exception failure) when (failure is not OperationCanceledException)
                {
                    if (attempt >= HandlerAttempts)
                    {
                        // A handler never stops the run (STA-8): the failure is logged, and the projection goes on.
                        _logger.LogError(failure, "The lifecycle handler {Handler} failed on {Delivery} ({Kind}) {Attempts} times; the projection goes on.",
                            handler.GetType().Name, delivery.DeliveryId, kind, attempt);
                        break;
                    }

                    _logger.LogWarning(failure, "The lifecycle handler {Handler} failed on {Delivery} ({Kind}); it is retried.", handler.GetType().Name, delivery.DeliveryId, kind);
                    await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), time, ct);
                }
            }
        }
    }

    // A run's mapper between two projections, with the instance it read.
    private sealed record Cursor(string InstanceId, PrismWorkflowEventMapper Mapper);
}
