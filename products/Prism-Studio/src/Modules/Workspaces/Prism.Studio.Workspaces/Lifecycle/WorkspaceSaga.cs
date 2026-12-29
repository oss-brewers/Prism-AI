using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Telemetry;

namespace Prism.Studio.Workspaces.Lifecycle;

/// <summary>What a pass of the saga left: done, or to be tried again at a time.</summary>
/// <param name="Done">Nothing is left to do for the workspace.</param>
/// <param name="RetryAt">When to try again, when something is left.</param>
public sealed record SagaOutcome(bool Done, DateTimeOffset? RetryAt)
{
    /// <summary>Nothing left.</summary>
    public static SagaOutcome Finished { get; } = new(true, null);
}

/// <summary>Removes what Studio holds for a workspace outside its rows, before they go: the secrets in the provider (T4.7).</summary>
public interface IWorkspaceErasure
{
    /// <summary>What it is, for the operation's report.</summary>
    string Name { get; }

    /// <summary>Removes the workspace's; the number of things removed.</summary>
    ValueTask<long> EraseAsync(WorkspaceId workspace, CancellationToken ct);
}

/// <summary>Applies one target of a workspace in its component (L06, sections 5 and 6), and returns the component's version of what it wrote.</summary>
public interface IProvisioningApplier
{
    /// <summary>Applies the target; throws <see cref="PlaneException"/> when the component refuses or cannot be reached.</summary>
    ValueTask<int?> ApplyAsync(WorkspaceId workspace, string target, CancellationToken ct);
}

/// <summary>The saga of a workspace's life (L06, section 6): each pass carries the workspace's running operations and its provisioning rows as far
/// as the components let it, records each step's outcome on the operation, and says when to try again. Every step is idempotent, so that a pass
/// interrupted anywhere is resumed by the next.</summary>
public sealed partial class WorkspaceSaga(
    StudioDataSource source,
    SystemScope system,
    IProvisioningApplier applier,
    IAgentPlane agents,
    IModelPlane models,
    IRunPlane runs,
    IStudioAuditor audit,
    OutboxWriter outbox,
    IEnumerable<IWorkspaceErasure> erasures,
    TimeProvider time,
    ILogger<WorkspaceSaga> logger,
    IContextPlane? context = null,
    IContextBindingSource? contextBindings = null)
{
    /// <summary>The longest wait before a failed step is tried again.</summary>
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(10);

    /// <summary>How long to wait for a component's operation before asking again.</summary>
    public static readonly TimeSpan OperationPoll = TimeSpan.FromSeconds(30);

    /// <summary>The steps of a deletion, in order (L06, section 6). The first, <c>stop</c>, is done when the deletion is requested.</summary>
    public static IReadOnlyList<string> DeletionSteps { get; } = ["stop", "runs", "agents", "context", "gateway", "studio", "audit"];

    /// <summary>The event of a workspace that has become active.</summary>
    public const string CreatedEvent = "studio.workspace.created";

    /// <summary>The principal of the saga's calls, by its reason: <c>provisioning</c> or <c>offboarding</c>.</summary>
    public static Principal SystemPrincipal(WorkspaceId workspace, string reason) =>
        new Principal(workspace, "system:" + reason, PrincipalKind.System).WithPermissions(PermissionMap.Components.SelectMany(c => PermissionMap.ForSystem(reason, c)));

    /// <summary>One pass for one workspace.</summary>
    public async Task<SagaOutcome> AdvanceAsync(WorkspaceId workspace, CancellationToken ct)
    {
        // Everything of the pass is the workspace's: its spans, its plane calls and its audit records carry the tenant (L11, section 5).
        using var scope = StudioTelemetry.Begin(workspace.Value);
        var (state, operations) = await ReadAsync(workspace, ct);
        var retry = new List<DateTimeOffset>();
        foreach (var operation in operations)
        {
            var outcome = operation.Kind switch
            {
                "delete" => await DeleteAsync(workspace, operation, ct),
                "suspend" => await ChangeTenantAsync(workspace, operation, suspend: true, ct),
                "resume" => await ChangeTenantAsync(workspace, operation, suspend: false, ct),
                _ => SagaOutcome.Finished,
            };
            if (outcome.RetryAt is { } at)
            {
                retry.Add(at);
            }
        }

        if (state is "provisioning" or "active" or "suspended")
        {
            if (await ApplyDueAsync(workspace, ct) is { } at)
            {
                retry.Add(at);
            }

            if (state == "provisioning" && !await ActivateAsync(workspace, ct))
            {
                retry.Add(retry.Count == 0 ? time.GetUtcNow() + OperationPoll : retry.Min());
            }
        }

        return retry.Count == 0 ? SagaOutcome.Finished : new SagaOutcome(false, retry.Min());
    }

    /// <summary>The workspaces with something to do: a running operation, or a provisioning row that is not applied and is due.</summary>
    public async Task<IReadOnlyList<WorkspaceId>> DueAsync(int limit, CancellationToken ct)
    {
        using (system.Begin("workspace-saga: due"))
        {
            await using var tx = await source.BeginAsync(ct);
            await using var read = tx.Command("""
                SELECT workspace_id FROM prism_studio.workspace_operations WHERE state = 'running'
                UNION
                SELECT workspace_id FROM prism_studio.workspace_provisioning WHERE state <> 'applied' AND next_attempt_at <= @now
                LIMIT @limit
                """);
            read.Parameters.AddWithValue("now", time.GetUtcNow());
            read.Parameters.AddWithValue("limit", limit);
            await using var reader = await read.ExecuteReaderAsync(ct);
            var due = new List<WorkspaceId>();
            while (await reader.ReadAsync(ct))
            {
                due.Add(new WorkspaceId(reader.GetString(0)));
            }

            await reader.CloseAsync();

            // The instrument prism.studio.provisioning.pending, read in the same system scope.
            await using var pending = tx.Command("SELECT count(*) FROM prism_studio.workspace_provisioning WHERE state <> 'applied'");
            StudioInstruments.ProvisioningPending.Record((long)(await pending.ExecuteScalarAsync(ct))!);
            return due;
        }
    }

    // ---- provisioning rows ----

    /// <summary>Applies each row of the workspace that is not applied and is due; the earliest time a failed one is tried again.</summary>
    private async Task<DateTimeOffset?> ApplyDueAsync(WorkspaceId workspace, CancellationToken ct)
    {
        var due = new List<string>();
        await using (var tx = await source.BeginForAsync(workspace, ct))
        {
            await using var read = tx.Command("SELECT target FROM prism_studio.workspace_provisioning WHERE workspace_id = @w AND state <> 'applied' AND next_attempt_at <= @now ORDER BY target");
            read.Parameters.AddWithValue("w", workspace.Value);
            read.Parameters.AddWithValue("now", time.GetUtcNow());
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                due.Add(reader.GetString(0));
            }
        }

        // Prism-Agents' tenant comes first: its approval policy is written into it.
        foreach (var target in due.OrderBy(t => t == ProvisioningTargets.AgentsApprovals ? 1 : 0))
        {
            await ApplyAsync(workspace, target, ct);
        }

        await using (var tx = await source.BeginForAsync(workspace, ct))
        {
            await using var next = tx.Command("SELECT min(next_attempt_at) FROM prism_studio.workspace_provisioning WHERE workspace_id = @w AND state <> 'applied'");
            next.Parameters.AddWithValue("w", workspace.Value);
            return await next.ExecuteScalarAsync(ct) is DateTime at ? new DateTimeOffset(at, TimeSpan.Zero) : null;
        }
    }

    /// <summary>Applies one row (L06, section 5): locked with <c>SKIP LOCKED</c>, so that one applier works on it at a time; the wanted version is read
    /// before the component is called and stored as applied only if no change arrived meanwhile.</summary>
    public async Task ApplyAsync(WorkspaceId workspace, string target, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        int wanted, attempts;
        await using (var read = tx.Command("""
            SELECT wanted_version, applied_version, attempts FROM prism_studio.workspace_provisioning WHERE workspace_id = @w AND target = @t FOR UPDATE SKIP LOCKED
            """))
        {
            read.Parameters.AddWithValue("w", workspace.Value);
            read.Parameters.AddWithValue("t", target);
            await using var reader = await read.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct) || reader.GetInt32(0) == reader.GetInt32(1))
            {
                return;
            }

            (wanted, attempts) = (reader.GetInt32(0), reader.GetInt32(2));
        }

        // studio.projection.apply (L11, section 5): the target, the wanted and the applied versions.
        using var span = StudioTelemetry.Start(StudioTelemetry.Planes, "studio.projection.apply");
        span?.SetTag(StudioTelemetry.TenantAttribute, workspace.Value);
        span?.SetTag("prism.studio.target", target);
        span?.SetTag("prism.studio.wanted_version", wanted);
        using var logScope = logger.BeginScope(StudioTelemetry.LogScope(workspace.Value));
        var now = time.GetUtcNow();
        try
        {
            var version = await applier.ApplyAsync(workspace, target, ct);
            span?.SetTag("prism.studio.applied_version", wanted);
            await using var applied = tx.Command("""
                UPDATE prism_studio.workspace_provisioning SET state = CASE WHEN wanted_version = @wanted THEN 'applied' ELSE 'pending' END, applied_version = @wanted,
                       component_version = coalesce(@version, component_version), attempts = 0, last_error = NULL, next_attempt_at = @now, updated_at = @now
                 WHERE workspace_id = @w AND target = @t
                """);
            applied.Parameters.AddWithValue("w", workspace.Value);
            applied.Parameters.AddWithValue("t", target);
            applied.Parameters.AddWithValue("wanted", wanted);
            applied.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer) { Value = (object?)version ?? DBNull.Value });
            applied.Parameters.AddWithValue("now", now);
            await applied.ExecuteNonQueryAsync(ct);
        }
        catch (PlaneException exception)
        {
            span.Fail(exception.Error.Code);
            LogTargetFailed(logger, workspace.Value, target, exception.Error.Code);
            await using var failed = tx.Command("""
                UPDATE prism_studio.workspace_provisioning SET state = 'failed', attempts = attempts + 1, last_error = @error, next_attempt_at = @next, updated_at = @now
                 WHERE workspace_id = @w AND target = @t
                """);
            failed.Parameters.AddWithValue("w", workspace.Value);
            failed.Parameters.AddWithValue("t", target);
            failed.Parameters.AddWithValue("error", Cut($"{exception.Error.Code}: {exception.Error.Message}"));
            failed.Parameters.AddWithValue("next", now + Backoff(attempts + 1));
            failed.Parameters.AddWithValue("now", now);
            await failed.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    /// <summary>Step 5 of creation: <c>active</c>, by a compare-and-set, once the gateway and Prism-Agents have the workspace; the event and the
    /// audit record. False while they do not.</summary>
    private async Task<bool> ActivateAsync(WorkspaceId workspace, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        WorkspaceOperationView? operation;
        await using (var tx = await source.BeginForAsync(workspace, ct))
        {
            await using (var activate = tx.Command("""
                UPDATE prism_studio.workspaces SET state = 'active', state_changed_at = @now
                 WHERE id = @w AND state = 'provisioning'
                   AND (SELECT count(*) FROM prism_studio.workspace_provisioning p WHERE p.workspace_id = @w AND p.target IN ('gateway', 'agents') AND p.state = 'applied') = 2
                """))
            {
                activate.Parameters.AddWithValue("w", workspace.Value);
                activate.Parameters.AddWithValue("now", now);
                if (await activate.ExecuteNonQueryAsync(ct) == 0)
                {
                    return false;
                }
            }

            await outbox.WriteAsync(tx, CreatedEvent, JsonSerializer.SerializeToElement(new { workspace = workspace.Value }), System.Diagnostics.Activity.Current?.Id, ct);
            operation = await RunningAsync(tx, workspace, "create", ct);
            if (operation is not null)
            {
                await AppendAsync(tx, operation.Id, new OperationStep("active", "done", now), complete: "completed", ct);
            }

            await tx.CommitAsync(ct);
        }

        await audit.RecordAsync(workspace, new AuditEntry(AuditActors.System, "system:provisioning", CreatedEvent, "workspace", workspace.Value, "success", now)
        {
            Details = new Dictionary<string, string> { ["gateway"] = "applied", ["agents"] = "applied", ["operation"] = operation?.Id.ToString() ?? string.Empty },
        }, ct);
        return true;
    }

    // ---- suspension ----

    private async Task<SagaOutcome> ChangeTenantAsync(WorkspaceId workspace, WorkspaceOperationView operation, bool suspend, CancellationToken ct)
    {
        var by = SystemPrincipal(workspace, "provisioning");
        var now = time.GetUtcNow();
        try
        {
            if (suspend)
            {
                await agents.SuspendTenantAsync(by, (operation.Steps.Count > 0 ? operation.Steps[0].Detail : null) ?? "Suspended by an operator.", ct);
            }
            else
            {
                await agents.ResumeTenantAsync(by, ct);
            }
        }
        catch (PlaneException exception) when (exception.Error.Kind == ErrorKind.Conflict)
        {
            // Already in the state asked for.
        }
        catch (PlaneException exception)
        {
            return await StepFailedAsync(workspace, operation, "agents", exception, ct);
        }

        await using (var tx = await source.BeginForAsync(workspace, ct))
        {
            await AppendAsync(tx, operation.Id, new OperationStep("agents", "done", now), complete: "completed", ct);
            await tx.CommitAsync(ct);
        }

        var action = suspend ? "studio.workspace.suspended" : "studio.workspace.resumed";
        await audit.RecordAsync(workspace, new AuditEntry(AuditActors.System, "system:provisioning", action, "workspace", workspace.Value, "success", now)
        {
            Details = new Dictionary<string, string> { ["agents"] = suspend ? "suspended" : "resumed" },
        }, ct);
        return SagaOutcome.Finished;
    }

    // ---- deletion ----

    private async Task<SagaOutcome> DeleteAsync(WorkspaceId workspace, WorkspaceOperationView operation, CancellationToken ct)
    {
        var by = SystemPrincipal(workspace, "offboarding");
        var done = operation.Steps.Where(s => s.Outcome == "done").Select(s => s.Step).ToHashSet(StringComparer.Ordinal);
        foreach (var step in DeletionSteps.Where(s => !done.Contains(s)))
        {
            SagaOutcome? stop;
            try
            {
                stop = step switch
                {
                    "runs" => await EraseRunsAsync(workspace, operation, by, ct),
                    "agents" => await DeleteAgentsTenantAsync(workspace, operation, by, ct),
                    "context" => await EraseContextAsync(workspace, operation, by, ct),
                    "gateway" => await DeleteGatewayTenantAsync(workspace, operation, by, ct),
                    "studio" => await EraseStudioAsync(workspace, operation, ct),
                    "audit" => await CloseAsync(workspace, operation, ct),
                    _ => null,
                };
            }
            catch (PlaneException exception)
            {
                return await StepFailedAsync(workspace, operation, step, exception, ct);
            }

            if (stop is not null)
            {
                return stop;
            }

            operation = await ReloadAsync(workspace, operation.Id, ct) ?? operation;
        }

        return SagaOutcome.Finished;
    }

    /// <summary>Step 2: every flow instance that has not ended is cancelled, then the workspace's instances are erased; Prism AI Workflow refuses to
    /// erase a running one, so erasure is retried until it succeeds.</summary>
    private async Task<SagaOutcome?> EraseRunsAsync(WorkspaceId workspace, WorkspaceOperationView operation, Principal by, CancellationToken ct)
    {
        var open = new List<string>();
        await using (var tx = await source.BeginForAsync(workspace, ct))
        {
            await using var read = tx.Command("SELECT component_ref FROM prism_studio.run_links WHERE workspace_id = @w AND component = 'workflow' AND final_status IS NULL");
            read.Parameters.AddWithValue("w", workspace.Value);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                open.Add(reader.GetString(0));
            }
        }

        foreach (var instance in open)
        {
            try
            {
                await runs.CancelAsync(by, instance, "The workspace is being deleted.", ct);
            }
            catch (PlaneException exception) when (exception.Error.Kind is ErrorKind.NotFound or ErrorKind.Conflict)
            {
                // Gone, or ended meanwhile.
            }
        }

        var report = await runs.EraseTenantAsync(by, ct);
        return report.Completed
            ? await RecordAsync(workspace, operation, new OperationStep("runs", "done", time.GetUtcNow()) { Report = report.Removed, Detail = $"{open.Count} instance(s) cancelled." }, ct)
            : await WaitAsync(workspace, operation, new OperationStep("runs", "waiting", time.GetUtcNow()) { Detail = report.Detail ?? report.Operation }, ct);
    }

    /// <summary>Step 3: Prism-Agents deletes the tenant as an operation, which is followed to its end.</summary>
    private async Task<SagaOutcome?> DeleteAgentsTenantAsync(WorkspaceId workspace, WorkspaceOperationView operation, Principal by, CancellationToken ct)
    {
        var requested = operation.Steps.LastOrDefault(s => s.Step == "agents" && s.Outcome is "requested" or "waiting")?.Detail;
        if (requested is null)
        {
            var started = await agents.DeleteTenantAsync(by, ct);
            requested = started.Id;
            await RecordAsync(workspace, operation, new OperationStep("agents", "requested", time.GetUtcNow()) { Detail = requested }, ct);
        }

        var current = await agents.GetOperationAsync(by, requested, ct);
        return current?.State switch
        {
            "Completed" or null => await RecordAsync(workspace, operation, new OperationStep("agents", "done", time.GetUtcNow()) { Detail = requested }, ct),
            "Failed" or "Withdrawn" => throw new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnavailable, $"Prism-Agents' deletion {requested} ended {current.State}.")),
            _ => await WaitAsync(workspace, operation, new OperationStep("agents", "waiting", time.GetUtcNow()) { Detail = requested }, ct),
        };
    }

    /// <summary>Step 4: the workspace's tenant in each context binding's Prism-RAG is erased (T10.1). An erasure that continues as Prism-RAG's operation
    /// is asked about again at the next pass; the binding rows themselves go with Studio's rows in step 6.</summary>
    private async Task<SagaOutcome?> EraseContextAsync(WorkspaceId workspace, WorkspaceOperationView operation, Principal by, CancellationToken ct)
    {
        var bindings = contextBindings is null ? [] : await contextBindings.ListAsync(workspace, ct);
        if (bindings.Count == 0)
        {
            return await RecordAsync(workspace, operation, new OperationStep("context", "done", time.GetUtcNow()) { Detail = "No context binding." }, ct);
        }

        var plane = context ?? NullContextPlane.Instance;
        var removed = new Dictionary<string, long>(StringComparer.Ordinal);
        var waiting = new List<string>();
        foreach (var binding in bindings)
        {
            var report = await plane.EraseTenantAsync(by, binding.Slug, ct);
            if (!report.Completed)
            {
                waiting.Add($"{binding.Slug}: {report.Detail ?? report.Operation ?? "erasing"}");
                continue;
            }

            foreach (var (kind, count) in report.Removed)
            {
                removed[$"{binding.Slug}.{kind}"] = count;
            }

            removed[binding.Slug] = removed.GetValueOrDefault(binding.Slug) + 1;
        }

        return waiting.Count == 0
            ? await RecordAsync(workspace, operation, new OperationStep("context", "done", time.GetUtcNow()) { Report = removed, Detail = $"{bindings.Count} binding(s) erased." }, ct)
            : await WaitAsync(workspace, operation, new OperationStep("context", "waiting", time.GetUtcNow()) { Detail = Cut(string.Join("; ", waiting)) }, ct);
    }

    /// <summary>Step 5, late on purpose: the ledger is the record of what the workspace cost, and it goes once nothing can add to it.</summary>
    private async Task<SagaOutcome?> DeleteGatewayTenantAsync(WorkspaceId workspace, WorkspaceOperationView operation, Principal by, CancellationToken ct)
    {
        var report = await models.DeleteTenantAsync(by, ct);
        return report.Completed
            ? await RecordAsync(workspace, operation, new OperationStep("gateway", "done", time.GetUtcNow()) { Report = report.Removed }, ct)
            : await WaitAsync(workspace, operation, new OperationStep("gateway", "waiting", time.GetUtcNow()) { Detail = report.Detail ?? report.Operation }, ct);
    }

    /// <summary>Step 6: what Studio holds outside its rows, then every row of every table with a workspace column, ending with <c>workspaces</c>;
    /// the operation, the deletion's receipt, is kept.</summary>
    private async Task<SagaOutcome?> EraseStudioAsync(WorkspaceId workspace, WorkspaceOperationView operation, CancellationToken ct)
    {
        var report = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var erasure in erasures)
        {
            report[erasure.Name] = await erasure.EraseAsync(workspace, ct);
        }

        foreach (var (table, count) in await WorkspaceRows.DeleteAsync(source, workspace, ct))
        {
            report[table] = count;
        }

        return await RecordAsync(workspace, operation, new OperationStep("studio", "done", time.GetUtcNow()) { Report = report.Where(r => r.Value > 0).ToDictionary() }, ct);
    }

    /// <summary>Step 7: a closing record in the system chain, with what each component reported; the operation is completed.</summary>
    private async Task<SagaOutcome?> CloseAsync(WorkspaceId workspace, WorkspaceOperationView operation, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var details = new Dictionary<string, string>(StringComparer.Ordinal) { ["workspace"] = workspace.Value, ["operation"] = operation.Id.ToString() };
        foreach (var step in operation.Steps.Where(s => s.Outcome == "done"))
        {
            details[step.Step] = step.Report is { Count: > 0 } removed
                ? string.Join(", ", removed.Select(r => $"{r.Key}={r.Value.ToString(CultureInfo.InvariantCulture)}"))
                : step.Detail ?? "done";
        }

        await audit.RecordAsync(null, new AuditEntry(AuditActors.System, "system:offboarding", "studio.workspace.deleted", "workspace", workspace.Value, "success", now) { Details = details }, ct);
        await using var tx = await source.BeginForAsync(workspace, ct);
        await AppendAsync(tx, operation.Id, new OperationStep("audit", "done", now), complete: "completed", ct);
        await tx.CommitAsync(ct);
        return null;
    }

    // ---- the operation ----

    private async Task<SagaOutcome?> RecordAsync(WorkspaceId workspace, WorkspaceOperationView operation, OperationStep step, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await AppendAsync(tx, operation.Id, step, complete: null, ct);
        await tx.CommitAsync(ct);
        return null;
    }

    private async Task<SagaOutcome> WaitAsync(WorkspaceId workspace, WorkspaceOperationView operation, OperationStep step, CancellationToken ct)
    {
        // A wait is recorded once: a component's grace period can last days, and the operation would otherwise gain a step at every pass.
        var last = (await ReloadAsync(workspace, operation.Id, ct) ?? operation).Steps;
        if (last.Count == 0 || last[^1] is not { Outcome: "waiting" } previous || previous.Step != step.Step || previous.Detail != step.Detail)
        {
            await RecordAsync(workspace, operation, step, ct);
        }

        return new SagaOutcome(false, time.GetUtcNow() + OperationPoll);
    }

    private async Task<SagaOutcome> StepFailedAsync(WorkspaceId workspace, WorkspaceOperationView operation, string step, PlaneException exception, CancellationToken ct)
    {
        LogStepFailed(logger, workspace.Value, operation.Kind, step, exception.Error.Code);
        var failures = operation.Steps.Count(s => s.Step == step && s.Outcome == "failed") + 1;
        await RecordAsync(workspace, operation, new OperationStep(step, "failed", time.GetUtcNow()) { Detail = Cut($"{exception.Error.Code}: {exception.Error.Message}") }, ct);
        return new SagaOutcome(false, time.GetUtcNow() + Backoff(failures));
    }

    private async Task<WorkspaceOperationView?> ReloadAsync(WorkspaceId workspace, Guid id, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT id, kind, state, steps, created_at, completed_at FROM prism_studio.workspace_operations WHERE id = @id");
        read.Parameters.AddWithValue("id", id);
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? WorkspaceLifecycle.ReadOperation(reader, workspace) : null;
    }

    private static async Task<WorkspaceOperationView?> RunningAsync(StudioTransaction tx, WorkspaceId workspace, string kind, CancellationToken ct)
    {
        await using var read = tx.Command("SELECT id, kind, state, steps, created_at, completed_at FROM prism_studio.workspace_operations WHERE workspace_id = @w AND kind = @k AND state = 'running'");
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("k", kind);
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? WorkspaceLifecycle.ReadOperation(reader, workspace) : null;
    }

    private static async Task AppendAsync(StudioTransaction tx, Guid operation, OperationStep step, string? complete, CancellationToken ct)
    {
        await using var append = tx.Command("""
            UPDATE prism_studio.workspace_operations SET steps = steps || @step, updated_at = @at, state = coalesce(@state, state),
                   completed_at = CASE WHEN @state::text IS NULL THEN completed_at ELSE @at END
             WHERE id = @id
            """);
        append.Parameters.AddWithValue("id", operation);
        append.Parameters.Add(new NpgsqlParameter("step", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(new[] { step }, WorkspaceLifecycle.Json) });
        append.Parameters.AddWithValue("at", step.At);
        append.Parameters.Add(new NpgsqlParameter("state", NpgsqlDbType.Text) { Value = (object?)complete ?? DBNull.Value });
        await append.ExecuteNonQueryAsync(ct);
    }

    private async Task<(string? State, IReadOnlyList<WorkspaceOperationView> Running)> ReadAsync(WorkspaceId workspace, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        string? state;
        await using (var read = tx.Command("SELECT state FROM prism_studio.workspaces WHERE id = @w"))
        {
            read.Parameters.AddWithValue("w", workspace.Value);
            state = (string?)await read.ExecuteScalarAsync(ct);
        }

        var running = new List<WorkspaceOperationView>();
        await using (var read = tx.Command("""
            SELECT id, kind, state, steps, created_at, completed_at FROM prism_studio.workspace_operations
             WHERE workspace_id = @w AND state = 'running' AND kind <> 'create' ORDER BY seq
            """))
        {
            read.Parameters.AddWithValue("w", workspace.Value);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                running.Add(WorkspaceLifecycle.ReadOperation(reader, workspace));
            }
        }

        return (state, running);
    }

    private static TimeSpan Backoff(int attempts) => TimeSpan.FromSeconds(Math.Min(Math.Pow(2, Math.Min(attempts, 20)), MaxBackoff.TotalSeconds));

    private static string Cut(string text) => text.Length <= 1000 ? text : text[..1000];

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The target {Target} of workspace {Workspace} could not be applied ({Code}); it is retried.")]
    private static partial void LogTargetFailed(ILogger logger, string workspace, string target, string code);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The step {Step} of the {Kind} of workspace {Workspace} failed ({Code}); it is retried.")]
    private static partial void LogStepFailed(ILogger logger, string workspace, string kind, string step, string code);
}

/// <summary>Deletes every row of a workspace from Studio's tables (L06, section 6, step 6): each table with a workspace column, found in the
/// catalogue so that a table added later is never forgotten, deleted in passes so that a row another row refers to goes after it, and
/// <c>workspaces</c> last. <c>workspace_operations</c> is kept: it is the receipt of the deletion.</summary>
public static class WorkspaceRows
{
    /// <summary>The tables that keep a workspace's rows after its deletion.</summary>
    public static IReadOnlyList<string> Kept { get; } = ["workspace_operations"];

    /// <summary>Deletes the rows; the number deleted from each table.</summary>
    public static async Task<IReadOnlyList<(string Table, long Count)>> DeleteAsync(StudioDataSource source, WorkspaceId workspace, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        await using var tx = await source.BeginForAsync(workspace, ct);
        var tables = await TablesAsync(tx, ct);
        var deleted = new List<(string, long)>();
        for (var pass = 0; pass < 8 && tables.Count > 0; pass++)
        {
            foreach (var table in tables.ToList())
            {
                await using (var savepoint = tx.Command("SAVEPOINT erase"))
                {
                    await savepoint.ExecuteNonQueryAsync(ct);
                }

                try
                {
                    await using var delete = tx.Command($"DELETE FROM prism_studio.\"{table.Replace("\"", "\"\"", StringComparison.Ordinal)}\" WHERE workspace_id = @w");
                    delete.Parameters.AddWithValue("w", workspace.Value);
                    deleted.Add((table, await delete.ExecuteNonQueryAsync(ct)));
                    tables.Remove(table);
                    await using var release = tx.Command("RELEASE SAVEPOINT erase");
                    await release.ExecuteNonQueryAsync(ct);
                }
                catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.ForeignKeyViolation)
                {
                    await using var rollback = tx.Command("ROLLBACK TO SAVEPOINT erase");
                    await rollback.ExecuteNonQueryAsync(ct);
                }
            }
        }

        if (tables.Count > 0)
        {
            throw new InvalidOperationException($"The rows of {string.Join(", ", tables)} could not be deleted: their references go in a circle.");
        }

        await using (var last = tx.Command("DELETE FROM prism_studio.workspaces WHERE id = @w"))
        {
            last.Parameters.AddWithValue("w", workspace.Value);
            deleted.Add(("workspaces", await last.ExecuteNonQueryAsync(ct)));
        }

        await tx.CommitAsync(ct);
        return deleted;
    }

    /// <summary>The tables of the schema with a workspace column, but partitions, which their parent's delete reaches, and the kept ones.</summary>
    public static async Task<List<string>> TablesAsync(StudioTransaction tx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tx);
        await using var read = tx.Command("""
            SELECT c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
             WHERE n.nspname = 'prism_studio' AND c.relkind IN ('r', 'p') AND NOT c.relispartition
               AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'workspace_id' AND NOT a.attisdropped)
             ORDER BY c.relname
            """);
        await using var reader = await read.ExecuteReaderAsync(ct);
        var tables = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            if (!Kept.Contains(reader.GetString(0)))
            {
                tables.Add(reader.GetString(0));
            }
        }

        return tables;
    }
}
