using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Apps.Following;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Apps.Triggers;

/// <summary>What the triggers hear of a followed run (T9.4): a failed run and an approval it waits for become the integration events
/// <c>studio.run.failed</c> and <c>studio.approval.waiting</c>, which outbound webhooks carry; and a schedule's run that ends counts for or against its
/// schedule, once by the run's identifier.</summary>
public sealed class TriggerOutcomes(StudioDataSource source, OutboxWriter outbox, ScheduleRuns schedules) : IRunSignals
{
    /// <summary>The event of a failed run.</summary>
    public const string RunFailedEvent = "studio.run.failed";

    /// <summary>The event of a run that waits for an approval.</summary>
    public const string ApprovalWaitingEvent = "studio.approval.waiting";

    /// <inheritdoc />
    public async ValueTask RunEndedAsync(FollowedRun run, string status, StudioEvent end, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(end);
        if (status == "failed")
        {
            await using var tx = await source.BeginForAsync(run.Workspace, ct);
            await outbox.WriteAsync(tx, RunFailedEvent, JsonSerializer.SerializeToElement(new
            {
                run = run.Run.Value,
                app = run.App,
                session = run.Session,
                code = Text(end.Data, "code"),
                message = Text(end.Data, "message"),
            }), null, ct);
            await tx.CommitAsync(ct);
        }

        // A schedule's run: a failure counts towards disabling it; a completion clears its count.
        Guid? schedule = null;
        await using (var tx = await source.BeginForAsync(run.Workspace, ct))
        {
            await using var find = tx.Command("SELECT id FROM prism_studio.schedules WHERE workspace_id = prism_studio.current_workspace() AND last_run_id = @run");
            find.Parameters.AddWithValue("run", run.Run.Value);
            if (await find.ExecuteScalarAsync(ct) is Guid id)
            {
                schedule = id;
                if (status == "completed")
                {
                    await using var clear = tx.Command("""
                        UPDATE prism_studio.schedules SET consecutive_failures = 0, last_error = NULL, last_ended_run_id = @run
                         WHERE id = @id AND last_ended_run_id IS DISTINCT FROM @run
                        """);
                    clear.Parameters.AddWithValue("id", id);
                    clear.Parameters.Add(new NpgsqlParameter("run", NpgsqlDbType.Text) { Value = run.Run.Value });
                    await clear.ExecuteNonQueryAsync(ct);
                    await tx.CommitAsync(ct);
                }
            }
        }

        if (schedule is { } failedSchedule && status == "failed")
        {
            await schedules.FailedAsync(run.Workspace, failedSchedule, Text(end.Data, "code") ?? "run.failed", ct, run.Run);
        }
    }

    /// <inheritdoc />
    public async ValueTask ApprovalWaitingAsync(FollowedRun run, StudioEvent request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(request);
        await using var tx = await source.BeginForAsync(run.Workspace, ct);
        await outbox.WriteAsync(tx, ApprovalWaitingEvent, JsonSerializer.SerializeToElement(new
        {
            run = run.Run.Value,
            app = run.App,
            session = run.Session,
            approval = Text(request.Data, "requestId"),
            tool = Text(request.Data, "tool"),
            title = Text(request.Data, "title"),
        }), null, ct);
        await tx.CommitAsync(ct);
    }

    private static string? Text(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
