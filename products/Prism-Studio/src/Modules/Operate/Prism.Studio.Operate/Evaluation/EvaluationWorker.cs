using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Studio.Apps;
using Prism.Studio.Artefacts;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Operate.Evaluation;

/// <summary>What a case is run against: the design, its entry, and the version for a run of a version.</summary>
/// <param name="Design">The design.</param>
/// <param name="Entry">The entry artefact.</param>
public sealed record EvaluationTarget(Guid Design, ArtefactRef Entry)
{
    /// <summary>The design's version, for a run of a version.</summary>
    public Guid? DesignVersion { get; init; }

    /// <summary>The version's number.</summary>
    public int? Version { get; init; }
}

/// <summary>Runs one case and grades it (T11.5): its run through the app runner, the rules where a rule decides, the model grader for the graders the
/// set names. A run that could not be made is an error, whose reason is kept; a case is never passed for a check that could not be made.</summary>
/// <param name="runner">Runs a case's run to its end; absent in a host without the Apps module, which leaves evaluations to a host that has it.</param>
/// <param name="grader">The model grader.</param>
/// <param name="time">The clock.</param>
public sealed class CaseEvaluator(IEvaluationCaseRunner? runner, ModelGrader grader, TimeProvider time)
{
    /// <summary>Whether this host runs cases.</summary>
    public bool CanRun => runner is not null;

    /// <summary>The longest a case's run may take.</summary>
    public TimeSpan CaseTimeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Runs and grades a case.</summary>
    /// <param name="by">Who the run carries.</param>
    /// <param name="target">What it runs.</param>
    /// <param name="graders">The quality graders the set names.</param>
    /// <param name="item">The case.</param>
    /// <param name="key">The key of the case's run within the evaluation, so that a run taken up again follows the run it started before.</param>
    /// <param name="ct">Cancels the case and its run.</param>
    public async Task<CaseResult> EvaluateAsync(Principal by, EvaluationTarget target, IReadOnlyList<string> graders, PlannedCase item, string key, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(graders);
        ArgumentNullException.ThrowIfNull(item);
        var began = time.GetTimestamp();
        Result<EvaluationObservation> observed;
        try
        {
            observed = runner is null
                ? StudioErrors.Create(StudioErrors.PlaneUnsupported, "This host does not run apps.")
                : await runner.RunAsync(new EvaluationCaseRun(by, target.Design, target.Entry, item.Form.Input)
                {
                    History = item.Form.History,
                    DesignVersion = target.DesignVersion,
                    Version = target.Version,
                    IdempotencyKey = key,
                    Timeout = CaseTimeout,
                }, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Error(item, $"The case's run failed in Studio ({exception.GetType().Name}).", began);
        }

        if (!observed.IsSuccess)
        {
            return Error(item, $"The case's run did not start: {observed.Error!.Code}: {observed.Error.Message}", began);
        }

        var run = observed.Value!;
        var checks = RuleGrader.Grade(Expectations.Read(item.Form.Expect), run).ToList();
        checks.AddRange(await grader.GradeAsync(by, graders, item.Form, run, ct));
        return new CaseResult(item.Id, item.Form.Key, item.Form.Input, CaseOutcomes.Of(checks), checks)
        {
            Output = run.Output is { Length: > 4000 } answer ? answer[..4000] : run.Output,
            Run = run.Run?.Value,
            Cost = run.Cost,
            DurationMs = (int)Math.Min(int.MaxValue, (run.Duration > TimeSpan.Zero ? run.Duration : time.GetElapsedTime(began)).TotalMilliseconds),
            FinishedAt = time.GetUtcNow(),
        };
    }

    private CaseResult Error(PlannedCase item, string reason, long began) =>
        new(item.Id, item.Form.Key, item.Form.Input, CaseOutcomes.Error, [new EvaluationCheck("Run", EvaluationCheck.Rule, false, reason)])
        {
            DurationMs = (int)Math.Min(int.MaxValue, time.GetElapsedTime(began).TotalMilliseconds),
            FinishedAt = time.GetUtcNow(),
        };
}

/// <summary>
/// The job <c>evaluation-run</c> (T11.5; L11, section 3): runs a set's cases against a version or a draft, at most four at a time for a workspace, each
/// a test run through the app runner, as the person who started the evaluation with the permissions of an evaluation. A workspace's runs take turns,
/// under the lease <c>evaluation:&lt;workspace&gt;</c>, so that its cases never run more than four at once across the instances. Each case's result
/// is written as it finishes: a run taken up after a restart repeats no finished case, and a case in flight is followed again through its run's key
/// rather than started anew. A cancellation stops the cases still to start and those in flight.
/// </summary>
public sealed partial class EvaluationWorker(IJobQueue jobs, ILeaseStore leases, EvaluationStore store, CaseEvaluator evaluator, TimeProvider time,
    ILogger<EvaluationWorker> logger) : BackgroundService
{
    /// <summary>The queue.</summary>
    public const string Queue = "evaluation";

    /// <summary>The kind of its jobs.</summary>
    public const string JobKind = "evaluation-run";

    /// <summary>How long a job and a workspace's turn are held without renewal.</summary>
    public static readonly TimeSpan LeaseFor = TimeSpan.FromMinutes(2);

    private readonly string _worker = $"{Environment.MachineName}/{Guid.NewGuid():N}";

    /// <summary>How often a cancellation is looked for while cases run.</summary>
    public TimeSpan WatchEvery { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long to wait when no job was taken.</summary>
    public TimeSpan Idle { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>The permissions an evaluation's runs carry.</summary>
    public static IReadOnlyList<string> Permissions { get; } = [.. PermissionMap.Components.SelectMany(c => PermissionMap.ForSystem("evaluation", c))];

    /// <summary>Who an evaluation's runs carry: the person who started it, with the permissions of an evaluation and no more.</summary>
    public static Principal PrincipalOf(WorkspaceId workspace, string startedBy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(startedBy);
        var kind = startedBy.StartsWith("user:", StringComparison.Ordinal) ? PrincipalKind.User : PrincipalKind.Service;
        return new Principal(workspace, startedBy, kind).WithPermissions(Permissions);
    }

    /// <summary>Leases and runs a batch of jobs, each in its workspace's turn; how many jobs it took.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var leased = await jobs.LeaseAsync(Queue, _worker, 4, LeaseFor, ct);
        await Task.WhenAll(leased.Select(job => TakeAsync(job, ct)));
        return leased.Count;
    }

    private async Task TakeAsync(LeasedJob job, CancellationToken ct)
    {
        if (job.Workspace is not { } ws || job.Payload.ValueKind != JsonValueKind.Object || !job.Payload.TryGetProperty("run", out var id) || !id.TryGetGuid(out var run))
        {
            await jobs.CompleteAsync(job.Id, _worker, CancellationToken.None);
            return;
        }

        var workspace = new WorkspaceId(ws);
        var turn = $"evaluation:{ws}";
        if (!await leases.TryAcquireAsync(turn, _worker, LeaseFor, ct))
        {
            // Another run of the workspace has its turn: this one waits for it.
            await jobs.FailAsync(job.Id, _worker, time.GetUtcNow().AddSeconds(5), CancellationToken.None);
            return;
        }

        try
        {
            using var scope = WorkspaceScope.Begin(workspace);
            using var held = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var renewing = RenewAsync(job.Id, turn, held);
            bool done;
            try
            {
                done = await RunAsync(workspace, run, held.Token);
            }
            finally
            {
                await held.CancelAsync();
                await renewing;
            }

            if (done)
            {
                await jobs.CompleteAsync(job.Id, _worker, CancellationToken.None);
            }
            else
            {
                await jobs.FailAsync(job.Id, _worker, time.GetUtcNow(), CancellationToken.None);
            }
        }
        catch (OperationCanceledException)
        {
            // The host stops, or the lease was lost: the run is taken up again, without repeating a finished case.
            await jobs.FailAsync(job.Id, _worker, time.GetUtcNow(), CancellationToken.None);
        }
        catch (Exception exception)
        {
            LogRunFailed(logger, run, exception.GetType().Name);
            if (job.Attempts >= 5)
            {
                using var scope = WorkspaceScope.Begin(workspace);
                await store.FinishRunAsync(workspace, run, cancelled: false, $"The evaluation could not run ({exception.GetType().Name}).", time.GetUtcNow(), CancellationToken.None);
                await jobs.CompleteAsync(job.Id, _worker, CancellationToken.None);
            }
            else
            {
                await jobs.FailAsync(job.Id, _worker, time.GetUtcNow().AddMinutes(1), CancellationToken.None);
            }
        }
        finally
        {
            await leases.ReleaseAsync(turn, _worker, CancellationToken.None);
        }
    }

    // Renews the job and the workspace's turn every quarter of a lease; a renewal refused stops the work, which another instance then takes up.
    private async Task RenewAsync(Guid job, string turn, CancellationTokenSource held)
    {
        try
        {
            while (!held.IsCancellationRequested)
            {
                await Task.Delay(LeaseFor / 4, time, held.Token);
                if (!await jobs.RenewAsync(job, _worker, LeaseFor, held.Token) || !await leases.TryAcquireAsync(turn, _worker, LeaseFor, held.Token))
                {
                    await held.CancelAsync();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The work ended.
        }
    }

    /// <summary>Runs an evaluation's cases that have no result yet, and ends it; false when it was stopped before its end.</summary>
    public async Task<bool> RunAsync(WorkspaceId workspace, Guid id, CancellationToken ct)
    {
        var run = await store.FindRunAsync(workspace, id, ct);
        if (run is null || run.Ended)
        {
            return true;
        }

        var set = await store.FindSetAsync(workspace, run.Set.ToString("D"), ct);
        if (set is null || run.CancelRequested)
        {
            await store.FinishRunAsync(workspace, id, cancelled: true, null, time.GetUtcNow(), CancellationToken.None);
            return true;
        }

        await store.StartRunAsync(workspace, id, ct);
        var rows = await store.ListCasesAsync(workspace, set.Id, 0, null, ct, run.CaseIds);
        var finished = (await store.ListResultsAsync(workspace, id, ct)).Select(r => r.Case).ToHashSet();

        // A case deleted since the run started has no input to run: it is recorded as an error, so that the run still accounts for every case.
        foreach (var gone in run.CaseIds.Where(c => !finished.Contains(c) && rows.All(r => r.Id != c)))
        {
            await store.AddResultAsync(workspace, id, new CaseResult(gone, gone.ToString("D"), string.Empty, CaseOutcomes.Error,
                [new EvaluationCheck("Run", EvaluationCheck.Rule, false, "The case was deleted after the run started.")])
            { FinishedAt = time.GetUtcNow() }, ct);
            finished.Add(gone);
        }

        var planned = run.CaseIds.Select(c => rows.FirstOrDefault(r => r.Id == c)).OfType<EvaluationCaseRow>().Select(r => new PlannedCase(r.Id, r.Form)).ToList();
        var by = PrincipalOf(workspace, run.StartedBy);
        var target = new EvaluationTarget(set.DesignId, run.Entry) { DesignVersion = run.DesignVersion, Version = run.Version };
        await EvaluationExecution.RunAsync(planned, finished,
            (item, token) => evaluator.EvaluateAsync(by, target, set.Graders, item, $"evaluation:{id:N}:{item.Id:N}", token),
            async (result, token) => await store.AddResultAsync(workspace, id, result, token),
            token => store.CancelRequestedAsync(workspace, id, token),
            EvaluationExecution.MaxConcurrency, ct, WatchEvery, time);
        ct.ThrowIfCancellationRequested();
        var cancelled = await store.CancelRequestedAsync(workspace, id, CancellationToken.None);
        await store.FinishRunAsync(workspace, id, cancelled, null, time.GetUtcNow(), CancellationToken.None);
        return true;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!evaluator.CanRun)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            int taken;
            try
            {
                taken = await RunOnceAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception.GetType().Name);
                taken = 0;
            }

            if (taken == 0)
            {
                await Task.Delay(Idle, time, stoppingToken);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The evaluation run {Run} failed ({Error}).")]
    private static partial void LogRunFailed(ILogger logger, Guid run, string error);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The evaluation runs failed ({Error}).")]
    private static partial void LogFailed(ILogger logger, string error);
}
