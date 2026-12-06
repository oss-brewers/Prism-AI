using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Runs;

/// <summary>
/// The workflow run service (design document 04, sections 6 and 6.7). It resolves and compiles the definition of a
/// run, keeps the <c>runs</c> row as a projection of what the host reports, projects the host's events to public run
/// events, and publishes <see cref="RunCompleted"/> through the outbox. It reaches execution only through
/// <see cref="IWorkflowHost"/>, which it finds in the container when it first needs it, since the host in turn asks the
/// service for workflows and reports to it.
/// </summary>
internal sealed class WorkflowRunService(
    IServiceProvider services,
    IServiceScopeFactory scopes,
    IEnumerable<IRunDefinitionSource> sources,
    NodeCatalog catalog,
    TimeProvider clock) : IWorkflowRunService, IWorkflowSource, IHostRunObserver
{
    private readonly Dictionary<RunKind, IRunDefinitionSource> _sources = sources.GroupBy(source => source.Kind).ToDictionary(group => group.Key, group => group.Last());
    private readonly CanvasCompiler _compiler = new(catalog);
    private readonly IdFactory _ids = new(clock);

    private IWorkflowHost Host => services.GetRequiredService<IWorkflowHost>();

    /// <inheritdoc />
    public async IAsyncEnumerable<RunEvent> StartAsync(RunRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var run = await CreateAsync(request, interactive: true, cancellationToken).ConfigureAwait(false);
        await foreach (var runEvent in ObserveCoreAsync(run, request.Workspace, 0, cancellationToken).ConfigureAwait(false))
        {
            yield return runEvent;
        }
    }

    /// <inheritdoc />
    public Task<RunId> StartDetachedAsync(RunRequest request, CancellationToken cancellationToken) => CreateAsync(request, interactive: false, cancellationToken);

    /// <inheritdoc />
    public async IAsyncEnumerable<RunEvent> ResumeAsync(RunId run, ExternalReply reply, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var workspace = CurrentWorkspace();
        var state = await Host.GetStateAsync(run, workspace, cancellationToken).ConfigureAwait(false);
        if (state is not { Status: HostRunStatus.Suspended } || state.Pending.FirstOrDefault(pending => pending.RequestId == reply.RequestId) is not { } request)
        {
            yield break;
        }

        // A reply of the wrong shape is refused before the run moves: it stays suspended for a right one.
        if (ReplyRules.Check(request, reply.Payload) is [_, ..] faults)
        {
            throw new RunReplyRejectedException(faults);
        }

        await ChangeAsync(run, workspace, row => row.Resume(clock.GetUtcNow()), cancellationToken).ConfigureAwait(false);
        await Host.ReplyAsync(run, workspace, new HostReply(reply.RequestId, reply.Payload), cancellationToken).ConfigureAwait(false);
        await foreach (var runEvent in ObserveCoreAsync(run, workspace, state.LastSequence, cancellationToken).ConfigureAwait(false))
        {
            yield return runEvent;
        }
    }

    /// <inheritdoc />
    public IAsyncEnumerable<RunEvent> ObserveAsync(RunId run, long afterSequence, CancellationToken cancellationToken) =>
        ObserveCoreAsync(run, CurrentWorkspace(), afterSequence, cancellationToken);

    /// <inheritdoc />
    public Task CancelAsync(RunId run, CancellationToken cancellationToken) => Host.CancelAsync(run, CurrentWorkspace(), cancellationToken);

    /// <inheritdoc />
    public async ValueTask<Workflow> BuildAsync(WorkflowRef workflow, RunId run, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        if (!_sources.TryGetValue(workflow.Kind, out var source))
        {
            throw new InvalidOperationException($"No definition source is registered for runs of the kind {workflow.Kind}.");
        }

        // The body of an Iteration runs as a child run of its own, named by its canvas's version and the container's id.
        var (versionHash, container) = ItemBodies.Parse(workflow.VersionHash);
        var document = await source.FindAsync(workflow with { VersionHash = versionHash }, workspace, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"There is no definition '{workflow.DefinitionId}' of the kind {workflow.Kind}.");
        var hash = CanvasSerializer.DefinitionHash(document);
        if (!string.Equals(hash, versionHash, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"The definition '{workflow.DefinitionId}' is now {hash}, not the version {versionHash} the run was started with.");
        }

        // The environment's values are resolved for each execution and kept in memory, never in the run's state.
        var environment = document.Variables.Environment.Count == 0 || services.GetService<IEnvironmentVariableSource>() is not { } values
            ? EnvironmentVariables.Empty
            : await values.ResolveAsync(workflow, workspace, document.Variables.Environment, cancellationToken).ConfigureAwait(false);

        var depth = await DepthAsync(run, workspace, cancellationToken).ConfigureAwait(false);

        // A workflow is owned by one run at a time, so every execution compiles its own.
        var context = new RunActivationContext(run, workspace, environment) { Depth = depth, Workflow = workflow };
        return container is null
            ? _compiler.CompileForRun(document, workspace, services, context).Workflow
            : _compiler.CompileItemBody(document, container, workspace, services, context).Workflow;
    }

    /// <inheritdoc />
    public async ValueTask OnRestingAsync(HostRunState state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        RunStatus? status = state.Status switch
        {
            HostRunStatus.Suspended => RunStatus.Suspended,
            HostRunStatus.Completed => RunStatus.Succeeded,
            HostRunStatus.Failed => RunStatus.Failed,
            HostRunStatus.Cancelled => RunStatus.Cancelled,
            HostRunStatus.Expired => RunStatus.Expired,
            _ => null,
        };
        if (status is not { } resting)
        {
            return;
        }

        var outputs = new List<JsonElement>();
        var steps = 0;
        long inputTokens = 0;
        long outputTokens = 0;
        JsonElement? failure = null;
        await foreach (var hostEvent in Host.ObserveAsync(state.Run, state.Workspace, 0, cancellationToken).ConfigureAwait(false))
        {
            switch (RunEventProjector.Project(hostEvent).FirstOrDefault())
            {
                case { Type: RunEventTypes.NodeStarted }:
                    steps++;
                    break;
                case { Type: RunEventTypes.NodeCompleted } completed when completed.Data.TryGetProperty("usage", out var used) && used.ValueKind == JsonValueKind.Object:
                    inputTokens += used.GetProperty("inputTokens").GetInt64();
                    outputTokens += used.GetProperty("outputTokens").GetInt64();
                    break;
                case { Type: RunEventTypes.NodeFailed } nodeFailed:
                    failure = RunEventProjector.Problem(nodeFailed.Data.GetProperty("code").GetString(), nodeFailed.Data.GetProperty("message").GetString());
                    break;
                case { Type: RunEventTypes.RunFailed } runFailed:
                    failure ??= runFailed.Data;
                    break;
            }

            if (hostEvent.Kind == HostEventKinds.RunOutput)
            {
                outputs.Add(hostEvent.Payload);
            }
        }

        var outputJson = resting == RunStatus.Succeeded ? JsonSerializer.Serialize(outputs) : null;
        var errorJson = resting == RunStatus.Failed ? (failure ?? RunEventProjector.Problem(null, null)).GetRawText() : null;
        var usageJson = inputTokens + outputTokens > 0 ? JsonSerializer.Serialize(new { inputTokens, outputTokens, totalTokens = inputTokens + outputTokens }) : null;
        (RunKind Kind, DateTimeOffset Created)? ended = null;
        await UpdateAsync(
            state.Run,
            state.Workspace,
            row =>
            {
                if (row.IsFinished || !row.Rest(resting, outputJson, errorJson, steps, clock.GetUtcNow(), usageJson))
                {
                    return false;
                }

                ended = (row.Kind, row.CreatedAt);
                return true;
            },
            cancellationToken).ConfigureAwait(false);

        // A suspended run waits for a reply; it has not ended.
        if (ended is { } run && resting != RunStatus.Suspended)
        {
            RunMetrics.RunEnded(JsonNamingPolicy.SnakeCaseLower.ConvertName(run.Kind.ToString()), JsonNamingPolicy.SnakeCaseLower.ConvertName(resting.ToString()), clock.GetUtcNow() - run.Created);
        }
    }

    private async Task<RunId> CreateAsync(RunRequest request, bool interactive, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (WorkspaceScope.CurrentWorkspace is { } current && current != request.Workspace)
        {
            throw new InvalidOperationException($"A run of workspace {request.Workspace} cannot be started from workspace {current}.");
        }

        var run = request.Run ?? RunId.New(_ids);
        using (WorkspaceScope.Begin(request.Workspace))
        {
            await using (var scope = scopes.CreateAsyncScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();
                if (!await context.Runs.AnyAsync(row => row.Id == run, cancellationToken).ConfigureAwait(false))
                {
                    // A run is admitted once, when it is created; a start of a run that exists re-attaches to it.
                    if (services.GetService<IRunAdmission>() is { } admission)
                    {
                        await admission.AdmitAsync(request, cancellationToken).ConfigureAwait(false);
                    }

                    context.Runs.Add(Run.Create(run, request, interactive, clock.GetUtcNow(), System.Diagnostics.Activity.Current?.Id));
                    await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            try
            {
                await Host.StartAsync(new HostStartRequest(run, request.Workspace, request.Workflow, request.Input, interactive ? HostStartMode.Interactive : HostStartMode.Detached), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var problem = RunEventProjector.Problem("run.start_failed", exception.Message).GetRawText();
                await UpdateAsync(run, request.Workspace, row => !row.IsFinished && row.Rest(RunStatus.Failed, null, problem, 0, clock.GetUtcNow()), CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }

        return run;
    }

    private async IAsyncEnumerable<RunEvent> ObserveCoreAsync(RunId run, WorkspaceId workspace, long afterSequence, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var outputs = new List<JsonElement>();
        var at = clock.GetUtcNow();
        await foreach (var hostEvent in Host.ObserveAsync(run, workspace, afterSequence, cancellationToken).ConfigureAwait(false))
        {
            at = hostEvent.At;
            if (hostEvent.Kind == HostEventKinds.RunOutput)
            {
                outputs.Add(hostEvent.Payload);
            }

            foreach (var runEvent in RunEventProjector.Project(hostEvent))
            {
                yield return runEvent;
            }
        }

        // The run rests. A completed run ends its stream with its outputs, one past the host's last event, which no
        // host event of a completed run will take.
        var state = await Host.GetStateAsync(run, workspace, cancellationToken).ConfigureAwait(false);
        if (state is { Status: HostRunStatus.Completed } && afterSequence <= state.LastSequence)
        {
            if (afterSequence > 0)
            {
                outputs.Clear();
                await foreach (var hostEvent in Host.ObserveAsync(run, workspace, 0, cancellationToken).ConfigureAwait(false))
                {
                    if (hostEvent.Kind == HostEventKinds.RunOutput)
                    {
                        outputs.Add(hostEvent.Payload);
                    }
                }
            }

            yield return new RunEvent(run, state.LastSequence + 1, at, RunEventTypes.RunCompleted, null, JsonSerializer.SerializeToElement(new { outputs }));
        }
    }

    // Changes the run row, again when the host wrote its own columns in between.
    private async Task UpdateAsync(RunId run, WorkspaceId workspace, Func<Run, bool> change, CancellationToken cancellationToken)
    {
        using (WorkspaceScope.Begin(workspace))
        {
            for (var attempt = 1; ; attempt++)
            {
                await using var scope = scopes.CreateAsyncScope();
                var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();
                var row = await context.Runs.SingleOrDefaultAsync(found => found.Id == run, cancellationToken).ConfigureAwait(false);
                if (row is null || !change(row))
                {
                    return;
                }

                try
                {
                    await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    return;
                }
                catch (DbUpdateConcurrencyException) when (attempt < 5)
                {
                    // The host renewed its lease or moved the run meanwhile; read it again.
                }
            }
        }
    }

    private Task ChangeAsync(RunId run, WorkspaceId workspace, Action<Run> change, CancellationToken cancellationToken) =>
        UpdateAsync(run, workspace, row =>
        {
            change(row);
            return true;
        }, cancellationToken);

    // How deep the run is among child runs; 0 for a run the service has no row of.
    private async Task<int> DepthAsync(RunId run, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();
            return await context.Runs.Where(row => row.Id == run).Select(row => row.Depth).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static WorkspaceId CurrentWorkspace() =>
        WorkspaceScope.CurrentWorkspace ?? throw new InvalidOperationException("A run belongs to a workspace: observe, resume or cancel it inside a workspace scope.");
}
