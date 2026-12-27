using Microsoft.Extensions.Logging;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Apps.Following;

/// <summary>A run whose last stream closed and has not been reopened.</summary>
public sealed record LeftRun(WorkspaceId Workspace, RunId Run, Guid App);

/// <summary>The open streams of the runs whose app cancels on leave, counted in the database so that a stream reopened on another instance counts.</summary>
public interface IRunWatch
{
    /// <summary>Counts a stream that opened, and clears the run's time of leaving.</summary>
    ValueTask AttachAsync(WorkspaceId workspace, RunId run, Guid app, CancellationToken ct);

    /// <summary>Counts a stream that closed; true when it was the last, and the run's time of leaving is now.</summary>
    ValueTask<bool> DetachAsync(WorkspaceId workspace, RunId run, CancellationToken ct);

    /// <summary>Takes a run's watch away when its last stream closed before <paramref name="before"/> and none has opened since; true when it did.</summary>
    ValueTask<bool> TakeLeftAsync(WorkspaceId workspace, RunId run, DateTimeOffset before, CancellationToken ct);

    /// <summary>The runs, of every workspace, left before <paramref name="before"/>: read in the system scope.</summary>
    ValueTask<IReadOnlyList<LeftRun>> ListLeftAsync(DateTimeOffset before, int limit, CancellationToken ct);
}

/// <summary>The stream counts on <c>prism_studio.run_watch</c>.</summary>
public sealed class PostgreSqlRunWatch(StudioDataSource source, TimeProvider time) : IRunWatch
{
    /// <inheritdoc />
    public async ValueTask AttachAsync(WorkspaceId workspace, RunId run, Guid app, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("""
            INSERT INTO prism_studio.run_watch (workspace_id, run_id, app_id, streams) VALUES (@w, @r, @a, 1)
            ON CONFLICT (workspace_id, run_id) DO UPDATE SET streams = run_watch.streams + 1, left_at = NULL
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("r", run.Value);
        command.Parameters.AddWithValue("a", app);
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask<bool> DetachAsync(WorkspaceId workspace, RunId run, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("""
            UPDATE prism_studio.run_watch SET streams = greatest(streams - 1, 0),
                   left_at = CASE WHEN streams <= 1 THEN @now ELSE NULL END
             WHERE workspace_id = @w AND run_id = @r RETURNING streams
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("r", run.Value);
        command.Parameters.AddWithValue("now", time.GetUtcNow());
        var left = await command.ExecuteScalarAsync(ct) is int streams && streams == 0;
        await tx.CommitAsync(ct);
        return left;
    }

    /// <inheritdoc />
    public async ValueTask<bool> TakeLeftAsync(WorkspaceId workspace, RunId run, DateTimeOffset before, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("""
            DELETE FROM prism_studio.run_watch WHERE workspace_id = @w AND run_id = @r AND streams = 0 AND left_at IS NOT NULL AND left_at <= @before
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("r", run.Value);
        command.Parameters.AddWithValue("before", before);
        var taken = await command.ExecuteNonQueryAsync(ct) == 1;
        await tx.CommitAsync(ct);
        return taken;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<LeftRun>> ListLeftAsync(DateTimeOffset before, int limit, CancellationToken ct)
    {
        await using var tx = await source.BeginAsync(ct);
        await using var command = tx.Command("""
            SELECT workspace_id, run_id, app_id FROM prism_studio.run_watch WHERE left_at IS NOT NULL AND left_at <= @before ORDER BY left_at LIMIT @limit
            """);
        command.Parameters.AddWithValue("before", before);
        command.Parameters.AddWithValue("limit", limit);
        var left = new List<LeftRun>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            left.Add(new LeftRun(new WorkspaceId(reader.GetString(0)), new RunId(reader.GetString(1)), reader.GetGuid(2)));
        }

        return left;
    }
}

/// <summary><c>cancelOnLeave</c> (L07, section 6): a chat app with the setting cancels its run a grace period after the run's only stream closes,
/// unless one reopens, on this instance or another. The instance whose stream closed checks when the grace ends; the apps role's sweep catches the
/// runs of an instance that stopped before it could.</summary>
public sealed partial class LeaveCanceller(IRunWatch watch, IAppStore apps, RunComponents agents, SystemScope system, TimeProvider time,
    ILogger<LeaveCanceller> logger)
{
    /// <summary>How long a run waits for a stream to reopen.</summary>
    public TimeSpan Grace { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The check the last pending grace started; for tests.</summary>
    internal Task Pending { get; private set; } = Task.CompletedTask;

    /// <summary>True when an app's runs are cancelled when its user leaves: a chat app whose settings say so.</summary>
    public static bool CancelsOnLeave(App app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Kind == AppKind.Chat && app.Settings.ValueKind == System.Text.Json.JsonValueKind.Object
            && app.Settings.TryGetProperty("cancelOnLeave", out var value) && value.ValueKind == System.Text.Json.JsonValueKind.True;
    }

    /// <summary>Counts a stream of a run; null when its app does not cancel on leave. Disposing the handle counts the stream closed and, when it was
    /// the last, starts the grace.</summary>
    public async ValueTask<IAsyncDisposable?> AttachAsync(App app, RunId run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (!CancelsOnLeave(app))
        {
            return null;
        }

        await watch.AttachAsync(app.Workspace, run, app.Id, ct);
        return new Attachment(this, app, run);
    }

    /// <summary>Cancels a run left before the grace ended, once; true when it did.</summary>
    public async Task<bool> CancelIfLeftAsync(WorkspaceId workspace, RunId run, Guid appId, CancellationToken ct)
    {
        if (!await watch.TakeLeftAsync(workspace, run, time.GetUtcNow() - Grace, ct))
        {
            return false;
        }

        var app = await apps.GetAsync(workspace, appId, ct);
        if (app is null)
        {
            return false;
        }

        try
        {
            await agents.CancelAsync(AppRunner.AppPrincipal(app).WithPermissions(["runs.cancel"]), run, "The user left.", ct);
            return true;
        }
        catch (PlaneException exception)
        {
            // A run that already ended has nothing to cancel.
            LogNotCancelled(logger, run.Value, exception.Error.Code);
            return false;
        }
    }

    /// <summary>The sweep: cancels the runs left longer ago than the grace whose instance did not; the number cancelled.</summary>
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        IReadOnlyList<LeftRun> left;
        using (system.Begin("cancel-on-leave"))
        {
            left = await watch.ListLeftAsync(time.GetUtcNow() - Grace, 200, ct);
        }

        var cancelled = 0;
        foreach (var run in left)
        {
            if (await CancelIfLeftAsync(run.Workspace, run.Run, run.App, ct))
            {
                cancelled++;
            }
        }

        return cancelled;
    }

    private async Task LeftAsync(App app, RunId run)
    {
        try
        {
            if (await watch.DetachAsync(app.Workspace, run, CancellationToken.None))
            {
                await Task.Delay(Grace, time);
                await CancelIfLeftAsync(app.Workspace, run, app.Id, CancellationToken.None);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The sweep cancels the run later.
            LogNotCancelled(logger, run.Value, exception.GetType().Name);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "The run {Run} was not cancelled on leave ({Reason}).")]
    private static partial void LogNotCancelled(ILogger logger, string run, string reason);

    private sealed class Attachment(LeaveCanceller owner, App app, RunId run) : IAsyncDisposable
    {
        private int _closed;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0)
            {
                // The grace runs after the response ends: the request that closed does not wait for it.
                owner.Pending = owner.LeftAsync(app, run);
            }

            return ValueTask.CompletedTask;
        }
    }
}
