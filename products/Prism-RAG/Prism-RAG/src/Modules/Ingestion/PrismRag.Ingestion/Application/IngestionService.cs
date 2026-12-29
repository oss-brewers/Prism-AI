using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Operations;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Infrastructure;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Application;

/// <summary>The views of runs, stages and messages.</summary>
internal static class IngestionViews
{
    public static IngestionRunDto ToDto(IngestionRun run) => new(
        run.Id,
        run.DocumentId,
        run.DatasetId,
        run.Trigger,
        IngestionTransitions.Name(run.Status),
        run.Stage,
        run.Progress,
        run.Attempt,
        run.TargetGeneration,
        run.ConfigHash,
        run.CreatedAt,
        run.StartedAt,
        run.FinishedAt,
        run.Error,
        run.Version);

    public static IngestionStageDto ToDto(StageRun stage) => new(
        stage.Stage,
        stage.Status switch { StageRunStatus.Running => "running", StageRunStatus.Succeeded => "succeeded", StageRunStatus.Skipped => "skipped", _ => "failed" },
        stage.StartedAt,
        stage.FinishedAt,
        stage.DurationMs,
        stage.Error);

    public static IngestionMessageDto ToDto(IngestionMessage message) => new(message.At, message.Level, message.Stage, message.Text);
}

/// <summary>Tells the progress streams of every host that a run changed, on the bus (FR-ING-010).</summary>
internal sealed class IngestionProgressPublisher(IEventBus bus, TimeProvider clock)
{
    private readonly IdFactory _ids = new(clock);

    public async Task PublishAsync(IngestionRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        var progress = new IngestionProgress(run.TenantId, IngestionViews.ToDto(run));
        await bus.PublishAsync(
            new IntegrationEvent
            {
                Id = _ids.NewGuid().ToString("N"),
                Type = IngestionProgress.EventType,
                OccurredAt = clock.GetUtcNow(),
                Payload = JsonSerializer.Serialize(progress, JsonSerializerOptions.Web),
                Workspace = run.TenantId,
            },
            cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Records a run's changes: a version from the progress sequence, the save, the document's mirrored state and the progress event.</summary>
internal sealed class IngestionRecorder(IngestionDbContext context, IDocumentLifecycle documents, IngestionProgressPublisher progress)
{
    public IngestionDbContext Context => context;

    /// <summary>Saves the runs, mirrors the given state on their documents, and tells the progress streams.</summary>
    public async Task SaveAsync(IReadOnlyCollection<IngestionRun> runs, DocumentIngestionStatus? mirror, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runs);
        foreach (var run in runs)
        {
            run.Touch(await context.NextVersionAsync(cancellationToken).ConfigureAwait(false));
        }

        await SaveResolvingAsync(cancellationToken).ConfigureAwait(false);
        foreach (var run in runs)
        {
            // The jobs saved with the runs may be leased at once: a worker that mirrored its run's later state on the
            // document first keeps it, and the document is not put back to queued (journey J7, a rebuild of a dataset).
            // A run that ended while this save was resolved keeps its own end on the document, not the state asked for.
            if (mirror is { } status && !(run.IsTerminal && Mirrored(run.Status) != status) && (status != DocumentIngestionStatus.Queued || await StoredStatusAsync(run, cancellationToken).ConfigureAwait(false) is null or IngestionRunStatus.Queued))
            {
                await documents.SetIngestionStatusAsync(run.DocumentId, status, cancellationToken).ConfigureAwait(false);

                // A worker may take the job and end the run between the check above and the queued state's arrival; its
                // end, refused or overtaken meanwhile, is mirrored again over the queued state.
                if (status == DocumentIngestionStatus.Queued && await StoredStatusAsync(run, cancellationToken).ConfigureAwait(false) is { } stored && IngestionTransitions.IsTerminal(stored))
                {
                    await documents.SetIngestionStatusAsync(run.DocumentId, Mirrored(stored), cancellationToken).ConfigureAwait(false);
                }
            }

            await progress.PublishAsync(run, cancellationToken).ConfigureAwait(false);
        }
    }

    public Task SaveAsync(IngestionRun run, DocumentIngestionStatus? mirror, CancellationToken cancellationToken) => SaveAsync([run], mirror, cancellationToken);

    private async Task<IngestionRunStatus?> StoredStatusAsync(IngestionRun run, CancellationToken cancellationToken) =>
        await context.Runs.AsNoTracking().Where(stored => stored.Id == run.Id).Select(stored => (IngestionRunStatus?)stored.Status).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>The state a run's state puts on its document.</summary>
    internal static DocumentIngestionStatus Mirrored(IngestionRunStatus status) => status switch
    {
        IngestionRunStatus.Queued => DocumentIngestionStatus.Queued,
        IngestionRunStatus.Running => DocumentIngestionStatus.Running,
        IngestionRunStatus.Succeeded => DocumentIngestionStatus.Succeeded,
        IngestionRunStatus.Failed => DocumentIngestionStatus.Failed,
        _ => DocumentIngestionStatus.Cancelled,
    };

    // A cancel may change a run while its worker holds it: the worker takes the cancel request and saves again; a run
    // that ended meanwhile is read again, and the worker's change is dropped.
    private async Task SaveResolvingAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (DbUpdateConcurrencyException conflict) when (attempt < 5)
            {
                foreach (var entry in conflict.Entries)
                {
                    var stored = await entry.GetDatabaseValuesAsync(cancellationToken).ConfigureAwait(false);
                    if (stored is null || entry.Entity is not IngestionRun run)
                    {
                        await entry.ReloadAsync(cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    var status = stored.GetValue<IngestionRunStatus>(nameof(IngestionRun.Status));
                    if (IngestionTransitions.IsTerminal(status) && !run.IsTerminal)
                    {
                        await entry.ReloadAsync(cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    entry.OriginalValues.SetValues(stored);
                    if (stored.GetValue<bool>(nameof(IngestionRun.CancelRequested)))
                    {
                        run.AdoptCancelRequest();
                    }
                }
            }
        }
    }

    /// <summary>Adds a message to a run's log.</summary>
    public void Log(IngestionRun run, string level, string? stage, string text, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(run);
        context.Messages.Add(new IngestionMessage { RunId = run.Id, TenantId = run.TenantId, At = at, Level = level, Stage = stage, Text = text.Length > 2000 ? text[..2000] : text });
    }
}

/// <summary>
/// Starts, cancels and retries ingestion runs (design document 05, section 2.1; FR-ING-003, 004, 006). A start creates one
/// run per document and its job in one transaction, through the outbox; a document with a run that has not ended is
/// refused. A cancel ends a queued run at once and asks a running one to stop; a retry puts a failed or cancelled run back
/// in the queue as itself, so that its stages that finished are not done again.
/// </summary>
internal sealed class IngestionService(
    IngestionRecorder recorder,
    IDocumentLifecycle documents,
    IJobScheduler jobs,
    IPipelineCatalog pipelines,
    IKnowledgeContext workspace,
    TimeProvider clock,
    IQuotaService? quotas = null,
    IDatasetCatalog? datasets = null,
    IKnowledgeAuthorizer? authorizer = null) : IIngestionService
{
    private readonly IdFactory _ids = new(clock);

    // The decision the routes take (Edit on the dataset, with a key's write scope), taken here too, so that an in-process
    // caller (C6.6) is allowed or refused as the route is. Prism-RAG's own work (an upload's automatic parsing, a sync, the
    // maintenance of the search store) has no caller, or runs in a system scope, and is not refused.
    private async Task<Error?> RefusalAsync(DatasetId dataset, CancellationToken cancellationToken)
    {
        if (workspace.IsSystem || workspace.User is null || datasets is null || authorizer is null)
        {
            return null;
        }

        if (await datasets.ReadableAsync([dataset], cancellationToken).ConfigureAwait(false) is not [var found, ..])
        {
            return Error.NotFound(KnowledgeErrors.DatasetNotFound, "The dataset does not exist, or you cannot see it.");
        }

        var resource = new ResourceRef(found.Workspace, KnowledgeResources.Dataset, dataset.ToString(), found.Owner, found.Sharing);
        return await authorizer.DecideAsync(Permission.Edit, resource, Endpoints.IngestionEndpointModule.WriteScope, cancellationToken).ConfigureAwait(false) switch
        {
            PermissionDecision.Allow => null,
            PermissionDecision.DenyForbidden => Error.Forbidden(PermissionErrorCodes.Forbidden, "Your role, or your key's scope, does not allow this."),
            _ => Error.NotFound(KnowledgeErrors.DatasetNotFound, "The dataset does not exist, or you cannot see it."),
        };
    }

    private IngestionDbContext Context => recorder.Context;

    public async Task<Result<IReadOnlyList<IngestionRunDto>>> StartAsync(DatasetId dataset, IngestionDocumentsRequest request, string trigger, CancellationToken cancellationToken)
    {
        if (Validate(request) is { } invalid)
        {
            return invalid;
        }

        if (await RefusalAsync(dataset, cancellationToken).ConfigureAwait(false) is { } forbidden)
        {
            return forbidden;
        }

        if (await QuotaRefusalAsync(cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        if (await ReembeddingAsync(dataset, cancellationToken).ConfigureAwait(false) is { } reembedding)
        {
            return reembedding;
        }

        var wanted = request.DocumentIds.Distinct().ToList();
        var found = await documents.FindAsync(dataset, wanted, cancellationToken).ConfigureAwait(false);
        if (wanted.Except(found.Select(document => document.Id)).ToList() is { Count: > 0 } missing)
        {
            return Error.NotFound(DocumentErrorCodes.NotFound, $"The dataset has no document {string.Join(", ", missing)}.").WithMetadata("documentIds", missing);
        }

        var busy = await Context.Runs.Where(run => wanted.Contains(run.DocumentId) && (run.Status == IngestionRunStatus.Queued || run.Status == IngestionRunStatus.Running))
            .Select(run => run.DocumentId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        if (busy.Count > 0)
        {
            return Busy(busy);
        }

        var now = clock.GetUtcNow();
        var current = workspace.Current ?? throw new InvalidOperationException("Ingestion runs belong to a workspace: start them inside a workspace scope.");
        var created = new List<IngestionRun>();
        foreach (var document in found)
        {
            var configuration = EffectiveConfiguration.Of(document);
            var run = IngestionRun.Queue(_ids.NewGuid(), current, dataset, document.Id, trigger, pipelines.RefFor(configuration), configuration.ConfigHash, document.ActiveGeneration + 1, now);
            Context.Runs.Add(run);
            recorder.Log(run, "info", null, $"Queued ({trigger}).", now);
            jobs.Schedule(Context, IngestionJob.Envelope(current, run.Id, _ids));
            created.Add(run);
        }

        try
        {
            await recorder.SaveAsync(created, DocumentIngestionStatus.Queued, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (exception.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Another start of the same documents won the race.
            return Busy(wanted);
        }

        return Result.Success<IReadOnlyList<IngestionRunDto>>([.. created.Select(IngestionViews.ToDto)]);
    }

    // A run is new work, which the workspace's quota of pages a month admits (FR-ADM-007): none starts once it is used up.
    private async Task<Error?> QuotaRefusalAsync(CancellationToken cancellationToken) =>
        quotas is not null && workspace.Current is { } current && await quotas.AdmitAsync(current, QuotaAdmissionPoint.IngestionStart, null, cancellationToken).ConfigureAwait(false) is { IsFailure: true } refused
            ? refused.Error
            : null;

    // A dataset being embedded again with another model parses nothing until the switch (FR-DS-004): a run would build its
    // generation with the old model, and take the generation the re-embedding builds.
    private async Task<Error?> ReembeddingAsync(DatasetId dataset, CancellationToken cancellationToken) =>
        await Context.Set<Maintenance.SearchOperation>().AnyAsync(row => row.DatasetId == dataset && row.FinishedAt == null && row.Kind == SearchOperationKinds.Reembed, cancellationToken).ConfigureAwait(false)
            ? Error.Conflict(SearchMaintenanceErrorCodes.Reembedding, "The dataset is being embedded again with another model; its documents are parsed once that has finished.")
            : null;

    /// <summary>
    /// Ingests again the documents whose effective configuration's hash differs from the one of their last successful run
    /// (L05, section 6), after a change of the dataset's pins, the templates they name, or a document's own settings. A dry
    /// run only counts them.
    /// </summary>
    public async Task<Result<ReapplyResponse>> ReapplyAsync(DatasetId dataset, ReapplyRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await RefusalAsync(dataset, cancellationToken).ConfigureAwait(false) is { } forbidden)
        {
            return forbidden;
        }

        var succeeded = Context.Runs.AsNoTracking().Where(run => run.DatasetId == dataset && run.Status == IngestionRunStatus.Succeeded);
        if (request.DocumentIds is { Count: > 0 } only)
        {
            var wanted = only.ToList();
            succeeded = succeeded.Where(run => wanted.Contains(run.DocumentId));
        }

        var latest = (await succeeded.Select(run => new { run.DocumentId, run.ConfigHash, run.FinishedAt }).ToListAsync(cancellationToken).ConfigureAwait(false))
            .GroupBy(run => run.DocumentId).ToDictionary(group => group.Key, group => group.MaxBy(run => run.FinishedAt)!.ConfigHash);
        var changed = new List<DocumentId>();
        foreach (var batch in latest.Keys.Chunk(IngestionDocumentsRequest.MaximumDocuments))
        {
            foreach (var document in await documents.FindAsync(dataset, batch, cancellationToken).ConfigureAwait(false))
            {
                if (EffectiveConfiguration.Of(document).ConfigHash != latest[document.Id])
                {
                    changed.Add(document.Id);
                }
            }
        }

        if (request.DryRun || changed.Count == 0)
        {
            return new ReapplyResponse(changed, latest.Count - changed.Count, []);
        }

        var runs = new List<IngestionRunDto>();
        foreach (var batch in changed.Chunk(IngestionDocumentsRequest.MaximumDocuments))
        {
            var started = await StartAsync(dataset, new IngestionDocumentsRequest(batch), IngestionTriggers.Reapply, cancellationToken).ConfigureAwait(false);
            if (started.IsFailure)
            {
                return started.Error;
            }

            runs.AddRange(started.Value);
        }

        return new ReapplyResponse(changed, latest.Count - changed.Count, runs);
    }

    public async Task<Result<IngestionCancelResponse>> CancelAsync(DatasetId dataset, IngestionDocumentsRequest request, CancellationToken cancellationToken)
    {
        if (Validate(request) is { } invalid)
        {
            return invalid;
        }

        if (await RefusalAsync(dataset, cancellationToken).ConfigureAwait(false) is { } forbidden)
        {
            return forbidden;
        }

        var wanted = request.DocumentIds.Distinct().ToList();
        var active = await Context.Runs.Where(run => run.DatasetId == dataset && wanted.Contains(run.DocumentId) && (run.Status == IngestionRunStatus.Queued || run.Status == IngestionRunStatus.Running))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        foreach (var run in active)
        {
            run.RequestCancel(now);
            recorder.Log(run, "info", run.Stage, "Cancel requested.", now);
        }

        var ended = active.Where(run => run.Status == IngestionRunStatus.Cancelled).ToList();
        await recorder.SaveAsync(ended, DocumentIngestionStatus.Cancelled, cancellationToken).ConfigureAwait(false);
        await recorder.SaveAsync(active.Except(ended).ToList(), null, cancellationToken).ConfigureAwait(false);

        // A running run's worker sees the flag within seconds and stops its stage (CancellationRegistry).
        return new IngestionCancelResponse(active.Count);
    }

    public async Task<Result<IReadOnlyList<IngestionRunDto>>> RetryAsync(DatasetId dataset, IngestionDocumentsRequest request, CancellationToken cancellationToken)
    {
        if (Validate(request) is { } invalid)
        {
            return invalid;
        }

        if (await RefusalAsync(dataset, cancellationToken).ConfigureAwait(false) is { } forbidden)
        {
            return forbidden;
        }

        if (await QuotaRefusalAsync(cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        if (await ReembeddingAsync(dataset, cancellationToken).ConfigureAwait(false) is { } reembedding)
        {
            return reembedding;
        }

        var wanted = request.DocumentIds.Distinct().ToList();
        var latest = await Context.Runs.Where(run => run.DatasetId == dataset && wanted.Contains(run.DocumentId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var retried = latest.GroupBy(run => run.DocumentId).Select(group => group.OrderByDescending(run => run.CreatedAt).First())
            .Where(run => run.Status is IngestionRunStatus.Failed or IngestionRunStatus.Cancelled).ToList();
        if (retried.Count == 0)
        {
            return Error.Conflict(IngestionErrorCodes.NotRetryable, "None of the documents has a failed or cancelled run to retry.");
        }

        var now = clock.GetUtcNow();
        foreach (var run in retried)
        {
            run.Requeue();
            recorder.Log(run, "info", run.Stage, "Retry queued.", now);
            jobs.Schedule(Context, IngestionJob.Envelope(run.TenantId, run.Id, _ids));
        }

        await recorder.SaveAsync(retried, DocumentIngestionStatus.Queued, cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<IngestionRunDto>>([.. retried.Select(IngestionViews.ToDto)]);
    }

    private static ValidationError? Validate(IngestionDocumentsRequest request) =>
        request?.DocumentIds is not { Count: > 0 and <= IngestionDocumentsRequest.MaximumDocuments }
            ? new ValidationError([new("documentIds", $"Name between 1 and {IngestionDocumentsRequest.MaximumDocuments} documents.")], IngestionErrorCodes.Invalid)
            : null;

    private static Error Busy(List<DocumentId> documents) =>
        Error.Conflict(IngestionErrorCodes.RunInProgress, $"A run of {(documents.Count == 1 ? "the document" : $"{documents.Count} documents")} has not ended yet.").WithMetadata("documentIds", documents);
}

/// <summary>Reads runs for the ingestion log and the task list (FR-DS-014, FR-ING-011), only of the datasets the caller may read.</summary>
internal sealed class IngestionQueries(IngestionDbContext context, IDocumentLifecycle documents)
{
    public async Task<Result<Page<IngestionRunDto>>> ListAsync(DatasetId? dataset, string? status, DateTimeOffset? from, DateTimeOffset? to, bool activeOnly, PageRequest page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        var runs = context.Runs.AsNoTracking();
        if (dataset is { } named)
        {
            runs = runs.Where(run => run.DatasetId == named);
        }
        else
        {
            var datasets = await context.Runs.Select(run => run.DatasetId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
            var readable = await documents.ReadableDatasetsAsync(datasets, cancellationToken).ConfigureAwait(false);
            runs = runs.Where(run => readable.Contains(run.DatasetId));
        }

        if (status is { Length: > 0 })
        {
            if (!IngestionTransitions.TryParse(status, out var wanted))
            {
                return new ValidationError([new("status", "The status is queued, running, succeeded, failed or cancelled.")]);
            }

            runs = runs.Where(run => run.Status == wanted);
        }
        else if (activeOnly)
        {
            runs = runs.Where(run => run.Status == IngestionRunStatus.Queued || run.Status == IngestionRunStatus.Running);
        }

        if (from is { } since)
        {
            runs = runs.Where(run => run.CreatedAt >= since);
        }

        if (to is { } until)
        {
            runs = runs.Where(run => run.CreatedAt < until);
        }

        var offset = Cursors.Decode(page.Cursor ?? string.Empty) is { } decoded && decoded.StartsWith("at:", StringComparison.Ordinal) && int.TryParse(decoded.AsSpan(3), System.Globalization.CultureInfo.InvariantCulture, out var at) ? at : 0;
        var rows = await runs.OrderByDescending(run => run.CreatedAt).ThenBy(run => run.Id).Skip(offset).Take(page.Limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new Page<IngestionRunDto>(
            [.. rows.Take(page.Limit).Select(IngestionViews.ToDto)],
            rows.Count > page.Limit ? Cursors.Encode("at:" + (offset + page.Limit).ToString(System.Globalization.CultureInfo.InvariantCulture)) : null,
            page.IncludeTotal ? await runs.LongCountAsync(cancellationToken).ConfigureAwait(false) : null);
    }

    public async Task<Result<IngestionRunDetailDto>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var run = await context.Runs.AsNoTracking().Include(candidate => candidate.Stages).FirstOrDefaultAsync(candidate => candidate.Id == id, cancellationToken).ConfigureAwait(false);
        if (run is null || (await documents.ReadableDatasetsAsync([run.DatasetId], cancellationToken).ConfigureAwait(false)).Count == 0)
        {
            return Error.NotFound(IngestionErrorCodes.RunNotFound, "There is no such ingestion run.");
        }

        var messages = await context.Messages.AsNoTracking().Where(message => message.RunId == id).OrderBy(message => message.Sequence).Take(1_000).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new IngestionRunDetailDto(IngestionViews.ToDto(run), [.. run.Stages.OrderBy(stage => stage.Position).Select(IngestionViews.ToDto)], [.. messages.Select(IngestionViews.ToDto)]);
    }

    /// <summary>The runs of a dataset changed after a version, oldest change first, for a progress stream that resumes.</summary>
    public async Task<IReadOnlyList<IngestionRunDto>> ChangedSinceAsync(DatasetId dataset, long version, CancellationToken cancellationToken) =>
        [.. (await context.Runs.AsNoTracking().Where(run => run.DatasetId == dataset && run.Version > version).OrderBy(run => run.Version).Take(500).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(IngestionViews.ToDto)];
}
