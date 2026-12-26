using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Runs;

/// <summary>The settings of runs, under <see cref="Section"/>.</summary>
public sealed record RunOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Runs";

    /// <summary>The most runs of one workspace that may be queued or running at once; none unless set. Child runs are not counted.</summary>
    public int? MaximumConcurrentRunsPerWorkspace { get; init; }

    /// <summary>How long a run may wait suspended before it expires; for ever unless set (design document 04, section 6.1).</summary>
    public TimeSpan? SuspensionLimit { get; init; }

    /// <summary>How often the hosts with the <c>runs</c> role look for suspended runs past their limit.</summary>
    public TimeSpan ExpiryInterval { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>A run was not admitted: its workspace is at its limit of concurrent runs, or past a quota.</summary>
public sealed class RunAdmissionException : Exception
{
    /// <summary>The workspace has as many runs going as it may.</summary>
    public const string ConcurrencyLimitCode = "run.concurrency_limit";

    /// <summary>A quota of the workspace refuses the run: the code of every quota refusal (FR-ADM-007).</summary>
    public const string QuotaExceededCode = "quota.exceeded";

    /// <summary>Creates the exception.</summary>
    public RunAdmissionException()
        : this(ConcurrencyLimitCode, "The run was not admitted.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public RunAdmissionException(string message)
        : this(ConcurrencyLimitCode, message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public RunAdmissionException(string message, Exception innerException)
        : base(message, innerException) => Code = ConcurrencyLimitCode;

    /// <summary>Creates the exception with its code.</summary>
    public RunAdmissionException(string code, string message)
        : base(message) => Code = code;

    /// <summary>The code of the refusal.</summary>
    public string Code { get; }
}

/// <summary>
/// A quota a run is admitted against (design document 07: quotas are checked at admission of new work). The Agents
/// module implements it with the Platform module's quota service (WP-9.3).
/// </summary>
public interface IRunQuota
{
    /// <summary>Why the run may not start, or null when it may.</summary>
    ValueTask<string?> RefusalAsync(RunRequest request, CancellationToken cancellationToken);
}

/// <summary>Decides, before a run is created, whether it may start (design document 04, section 6.6).</summary>
public interface IRunAdmission
{
    /// <summary>Admits the run, or refuses it.</summary>
    /// <exception cref="RunAdmissionException">The run may not start.</exception>
    ValueTask AdmitAsync(RunRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// The admission of runs: the concurrent-run limit of the workspace, counted over its queued and running runs, and every
/// registered quota. A child run is admitted with its parent, so it is not counted: refusing it would stop the parent
/// that waits for it. The count is not a lock, so two starts at the same moment may both pass a full limit.
/// </summary>
internal sealed class RunAdmission(IServiceScopeFactory scopes, RunOptions options, IEnumerable<IRunQuota> quotas) : IRunAdmission
{
    /// <inheritdoc />
    public async ValueTask AdmitAsync(RunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ParentRun is not null)
        {
            return;
        }

        if (options.MaximumConcurrentRunsPerWorkspace is { } most)
        {
            using (WorkspaceScope.Begin(request.Workspace))
            {
                await using var scope = scopes.CreateAsyncScope();
                var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();
                var going = await context.Runs.CountAsync(run => run.ParentRunId == null && (run.Status == RunStatus.Queued || run.Status == RunStatus.Running), cancellationToken).ConfigureAwait(false);
                if (going >= most)
                {
                    throw new RunAdmissionException(RunAdmissionException.ConcurrencyLimitCode, $"The workspace has {going} runs going, as many as it may at once ({most}); try again when one has finished.");
                }
            }
        }

        foreach (var quota in quotas)
        {
            if (await quota.RefusalAsync(request, cancellationToken).ConfigureAwait(false) is { } refusal)
            {
                throw new RunAdmissionException(RunAdmissionException.QuotaExceededCode, refusal);
            }
        }
    }
}

/// <summary>A child run to start: the workflow and its input.</summary>
/// <param name="Workflow">The definition version it runs.</param>
/// <param name="Input">Its input.</param>
public sealed record ChildRun(WorkflowRef Workflow, JsonElement Input);

/// <summary>What a failed child does to its parent.</summary>
public enum ChildFailurePolicy
{
    /// <summary>The parent fails: the children still going are cancelled.</summary>
    FailParent = 0,

    /// <summary>The failure is collected with the other results.</summary>
    CollectError = 1,
}

/// <summary>How the children of one node run.</summary>
/// <param name="MaximumConcurrency">How many run at once; 0 and 1 run them one after another.</param>
/// <param name="OnFailure">What a failed child does.</param>
public sealed record ChildRunOptions(int MaximumConcurrency = 1, ChildFailurePolicy OnFailure = ChildFailurePolicy.FailParent);

/// <summary>How one child run ended.</summary>
/// <param name="Index">Its place among the children.</param>
/// <param name="Run">Its run.</param>
/// <param name="Status">How it ended.</param>
/// <param name="Outputs">Its outputs: a JSON array, empty unless it succeeded.</param>
/// <param name="Error">Why it failed, as problem details, or null.</param>
public sealed record ChildRunResult(int Index, RunId Run, RunStatus Status, JsonElement Outputs, JsonElement? Error)
{
    /// <summary>True when it succeeded.</summary>
    public bool Succeeded => Status == RunStatus.Succeeded;
}

/// <summary>A child run failed, and its policy fails the parent.</summary>
public sealed class ChildRunFailedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ChildRunFailedException()
        : this("A child run failed.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public ChildRunFailedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public ChildRunFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for a child.</summary>
    public ChildRunFailedException(ChildRunResult child)
        : base($"The child run {child?.Run} ({child?.Index}) ended {child?.Status}.") => Child = child;

    /// <summary>The child that failed.</summary>
    public ChildRunResult? Child { get; }
}

/// <summary>
/// Starts and awaits the child runs of a node: an iteration's items, or sub-agents (design document 04, sections 5.3 and
/// 6.7). A child's run id is derived from the parent's, the node's and the child's index, so that a parent recovered or
/// resumed starts the same children again, and a start of a child that exists changes nothing: it re-attaches to it, and
/// to its result when it has finished. The children run detached, on replicas with the <c>runs</c> role, at most
/// <see cref="ChildRunOptions.MaximumConcurrency"/> at once; their results come back in input order. Cancelling the
/// parent cancels the children still going. A child deeper than <see cref="RunLimits.MaximumDepth"/> is refused.
/// </summary>
public interface IChildRunCoordinator
{
    /// <summary>Runs the children of a node of the parent run, and returns their results in input order.</summary>
    /// <exception cref="RunLimitExceededException">The children would be deeper than the run's limit allows.</exception>
    /// <exception cref="ChildRunFailedException">A child failed, and the policy fails the parent.</exception>
    Task<IReadOnlyList<ChildRunResult>> RunAsync(RunActivationContext parent, string nodeId, IReadOnlyList<ChildRun> children, ChildRunOptions options, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IChildRunCoordinator"/>
internal sealed class ChildRunCoordinator(IWorkflowRunService runs, IServiceScopeFactory scopes, RunLimits? limits = null) : IChildRunCoordinator
{
    private static readonly JsonElement _none = JsonSerializer.SerializeToElement(Array.Empty<object>());

    /// <summary>The run id of a child: the same for the same parent, node and index, whichever process asks.</summary>
    public static RunId ChildRunId(RunId parent, string nodeId, int index)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{parent.Value:N}/{nodeId}/{index.ToString(System.Globalization.CultureInfo.InvariantCulture)}"));
        var bytes = hash.AsSpan(0, 16).ToArray();

        // A version 8 (custom) UUID of the RFC 9562 variant.
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return RunId.FromGuid(new Guid(bytes));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ChildRunResult>> RunAsync(RunActivationContext parent, string nodeId, IReadOnlyList<ChildRun> children, ChildRunOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(children);
        ArgumentNullException.ThrowIfNull(options);
        var depth = parent.Depth + 1;
        var most = (limits ?? new RunLimits()).MaximumDepth;
        if (depth > most)
        {
            throw new RunLimitExceededException(RunLimits.DepthLimitCode, $"The run {parent.Run} is {parent.Depth} levels deep; its children would go past the limit of {most}.");
        }

        using var gate = new SemaphoreSlim(Math.Max(1, options.MaximumConcurrency));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var started = new System.Collections.Concurrent.ConcurrentDictionary<int, RunId>();
        var results = new ChildRunResult[children.Count];
        var tasks = children.Select((child, index) => RunOneAsync(index, child)).ToList();
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (Exception) when (stop.IsCancellationRequested)
        {
            // A child failed the parent, or the parent was cancelled: the children still going are cancelled.
            await CancelUnfinishedAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            throw tasks.Select(task => task.Exception?.InnerException).OfType<ChildRunFailedException>().FirstOrDefault()
                ?? new ChildRunFailedException("A child run failed.");
        }

        return results;

        async Task RunOneAsync(int index, ChildRun child)
        {
            await gate.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                var run = ChildRunId(parent.Run, nodeId, index);
                started[index] = run;
                var result = await FinishedAsync(parent.Workspace, run, index, stop.Token).ConfigureAwait(false);
                if (result is null)
                {
                    using (WorkspaceScope.Begin(parent.Workspace))
                    {
                        await runs.StartDetachedAsync(new RunRequest(parent.Workspace, child.Workflow, child.Input) { Run = run, ParentRun = parent.Run, Depth = depth, Trigger = "child" }, stop.Token).ConfigureAwait(false);
                        await foreach (var _ in runs.ObserveAsync(run, 0, stop.Token).ConfigureAwait(false))
                        {
                            // The events are the child's own; the parent waits for it to come to its end.
                        }
                    }

                    result = await FinishedAsync(parent.Workspace, run, index, stop.Token).ConfigureAwait(false)
                        ?? await UntilFinishedAsync(parent.Workspace, run, index, stop.Token).ConfigureAwait(false);
                }

                results[index] = result;
                if (!result.Succeeded && options.OnFailure == ChildFailurePolicy.FailParent)
                {
                    await stop.CancelAsync().ConfigureAwait(false);
                    throw new ChildRunFailedException(result);
                }
            }
            finally
            {
                gate.Release();
            }
        }

        async Task CancelUnfinishedAsync()
        {
            using (WorkspaceScope.Begin(parent.Workspace))
            {
                foreach (var (index, run) in started)
                {
                    if (results[index] is null)
                    {
                        await runs.CancelAsync(run, CancellationToken.None).ConfigureAwait(false);
                    }
                }
            }
        }
    }

    // The result of a child that has come to its end, or null.
    private async Task<ChildRunResult?> FinishedAsync(WorkspaceId workspace, RunId run, int index, CancellationToken cancellationToken)
    {
        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();
            var row = await context.Runs.AsNoTracking().Where(found => found.Id == run).Select(found => new { found.Status, found.Outputs, found.Error }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            return row is null || !Run.IsTerminal(row.Status)
                ? null
                : new ChildRunResult(index, run, row.Status, row.Outputs is null ? _none : Parse(row.Outputs), row.Error is null ? null : Parse(row.Error));
        }
    }

    // A child whose stream ended before its row was written to its end: its observer is told of the rest just after.
    private async Task<ChildRunResult> UntilFinishedAsync(WorkspaceId workspace, RunId run, int index, CancellationToken cancellationToken)
    {
        for (var wait = 10; ; wait = Math.Min(wait * 2, 500))
        {
            await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            if (await FinishedAsync(workspace, run, index, cancellationToken).ConfigureAwait(false) is { } result)
            {
                return result;
            }
        }
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

/// <summary>
/// Ends the suspended runs that waited longer than <see cref="RunOptions.SuspensionLimit"/> (design document 04, section
/// 6.1), through the workflow host, which stores <c>run.expired</c>. It works across workspaces, in a system scope, on
/// hosts with the <c>runs</c> role, and does nothing when no limit is set.
/// </summary>
internal sealed partial class SuspensionExpiryJob(IServiceProvider services, IServiceScopeFactory scopes, SystemScope system, RunOptions options, TimeProvider clock, ILogger<SuspensionExpiryJob> logger, RoleGate? gate = null) : BackgroundService
{
    /// <summary>Expires the runs past their limit, and says how many.</summary>
    public async Task<int> ExpireAsync(CancellationToken cancellationToken)
    {
        if (options.SuspensionLimit is not { } limit)
        {
            return 0;
        }

        List<(RunId Run, WorkspaceId Workspace)> due;
        var before = clock.GetUtcNow() - limit;
        using (system.Begin("suspension expiry: suspended runs past their limit"))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();
            due = [.. (await context.Runs.AsNoTracking().AcrossWorkspaces()
                .Where(run => run.Status == RunStatus.Suspended && run.SuspendedAt <= before)
                .OrderBy(run => run.SuspendedAt)
                .Take(200)
                .Select(run => new { run.Id, run.WorkspaceId })
                .ToListAsync(cancellationToken).ConfigureAwait(false)).Select(run => (run.Id, run.WorkspaceId))];
        }

        var host = services.GetRequiredService<IWorkflowHost>();
        foreach (var (run, workspace) in due)
        {
            await host.ExpireAsync(run, workspace, cancellationToken).ConfigureAwait(false);
        }

        return due.Count;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (gate?.IsEnabled(HostRoles.Runs) != true || options.SuspensionLimit is null)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(options.ExpiryInterval, clock, stoppingToken).ConfigureAwait(false);
            try
            {
                var expired = await ExpireAsync(stoppingToken).ConfigureAwait(false);
                LogExpired(logger, expired);
            }
            catch (Exception exception) when (exception is DbUpdateException or InvalidOperationException or Npgsql.NpgsqlException)
            {
                LogFailed(logger, exception);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "The suspension expiry ended {Count} runs")]
    private static partial void LogExpired(ILogger logger, int count);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The suspension expiry failed; it tries again at the next pass")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
