using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Domain;

/// <summary>Where an ingestion run stands (design document 05, section 2.2).</summary>
internal enum IngestionRunStatus
{
    Queued = 0,
    Running = 1,
    Succeeded = 2,
    Failed = 3,
    Cancelled = 4,
}

/// <summary>The legal changes of a run's state; anything else is impossible (FR-ING-002).</summary>
internal static class IngestionTransitions
{
    private static readonly Dictionary<IngestionRunStatus, IngestionRunStatus[]> _legal = new()
    {
        // A run that a lost worker held goes back to the queue; a failed or cancelled one is retried from there.
        [IngestionRunStatus.Queued] = [IngestionRunStatus.Running, IngestionRunStatus.Cancelled],
        [IngestionRunStatus.Running] = [IngestionRunStatus.Running, IngestionRunStatus.Queued, IngestionRunStatus.Succeeded, IngestionRunStatus.Failed, IngestionRunStatus.Cancelled],
        [IngestionRunStatus.Failed] = [IngestionRunStatus.Queued],
        [IngestionRunStatus.Cancelled] = [IngestionRunStatus.Queued],
        [IngestionRunStatus.Succeeded] = [],
    };

    public static bool IsLegal(IngestionRunStatus from, IngestionRunStatus to) => _legal[from].Contains(to);

    public static bool IsTerminal(IngestionRunStatus status) => status is IngestionRunStatus.Succeeded or IngestionRunStatus.Failed or IngestionRunStatus.Cancelled;

    /// <summary>The wire name of a state.</summary>
    public static string Name(IngestionRunStatus status) => status switch
    {
        IngestionRunStatus.Queued => "queued",
        IngestionRunStatus.Running => "running",
        IngestionRunStatus.Succeeded => "succeeded",
        IngestionRunStatus.Failed => "failed",
        _ => "cancelled",
    };

    public static bool TryParse(string? text, out IngestionRunStatus status) => Enum.TryParse(text, ignoreCase: true, out status) && Enum.IsDefined(status);
}

/// <summary>The stages of a pipeline, by the node types that make them (design document 05, section 1).</summary>
internal static class IngestionStages
{
    public const string Begin = "begin";
    public const string Parse = "parse";
    public const string Chunk = "chunk";
    public const string Enrich = "enrich";
    public const string Extract = "extract";
    public const string Compile = "compile";
    public const string Index = "index";

    /// <summary>The stage of a node type; the type itself for a type that is not a pipeline stage.</summary>
    public static string Of(string nodeType) => nodeType switch
    {
        "begin" => Begin,
        "parser" => Parse,
        "transformer" => Enrich,
        "extractor" => Extract,
        "compiler" => Compile,
        "indexer" => Index,
        _ when nodeType.StartsWith("chunker", StringComparison.Ordinal) => Chunk,
        _ => nodeType,
    };
}

/// <summary>
/// One ingestion run of one document (design document 02, section 4.4; document 05, section 2): queued by a start,
/// run by a worker through the workflow run service, with its stages, progress and messages; at most one per document
/// has not ended. A failed or cancelled run is retried as itself, with its attempt counted.
/// </summary>
internal sealed class IngestionRun : AggregateRoot<Guid>, IWorkspaceOwned
{
    private readonly List<StageRun> _stages = [];

    private IngestionRun(Guid id)
        : base(id)
    {
    }

    public WorkspaceId WorkspaceId { get; private set; }

    public DocumentId DocumentId { get; private set; }

    public DatasetId DatasetId { get; private set; }

    public string Trigger { get; private set; } = string.Empty;

    public string PipelineRef { get; private set; } = string.Empty;

    public string ConfigHash { get; private set; } = string.Empty;

    public int TargetGeneration { get; private set; }

    public IngestionRunStatus Status { get; private set; }

    public string? Stage { get; private set; }

    public int Progress { get; private set; }

    public int Attempt { get; private set; }

    public bool CancelRequested { get; private set; }

    /// <summary>The job that ran the run last (C3.6: was the id of its workflow run).</summary>
    public string? JobId { get; private set; }

    public string? Error { get; private set; }

    public string Counters { get; private set; } = "{}";

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? StartedAt { get; private set; }

    public DateTimeOffset? FinishedAt { get; private set; }

    public IReadOnlyList<StageRun> Stages => _stages;

    public bool IsTerminal => IngestionTransitions.IsTerminal(Status);

    /// <summary>A queued run of a document.</summary>
    public static IngestionRun Queue(Guid id, WorkspaceId workspace, DatasetId dataset, DocumentId document, string trigger, string pipelineRef, string configHash, int targetGeneration, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trigger);
        var run = new IngestionRun(id)
        {
            WorkspaceId = workspace,
            DatasetId = dataset,
            DocumentId = document,
            Trigger = trigger,
            PipelineRef = pipelineRef,
            ConfigHash = configHash,
            TargetGeneration = targetGeneration,
            Status = IngestionRunStatus.Queued,
            CreatedAt = now,
        };
        return run;
    }

    /// <summary>A worker begins the run, or begins it again after it lost the previous worker or failed for a passing reason.</summary>
    public Result Begin(string? job, string pipelineRef, string configHash, DateTimeOffset now)
    {
        var moved = Move(IngestionRunStatus.Running);
        if (moved.IsFailure)
        {
            return moved;
        }

        JobId = job;
        PipelineRef = pipelineRef;
        ConfigHash = configHash;
        Attempt++;
        StartedAt = now;
        Error = null;
        return Result.Success();
    }

    /// <summary>A stage began.</summary>
    public void StageStarted(string stage, DateTimeOffset at)
    {
        Stage = stage;
        var existing = _stages.FindLast(run => run.Stage == stage);
        if (existing is { Status: StageRunStatus.Running })
        {
            return;
        }

        _stages.Add(StageRun.Start(Id, WorkspaceId, stage, _stages.Count, at));
    }

    /// <summary>A stage finished; the progress is the share of the pipeline's stages that have, and never goes back.</summary>
    public void StageCompleted(string stage, long durationMs, int totalStages, DateTimeOffset at, string? stageKey = null, bool skipped = false)
    {
        var run = _stages.FindLast(candidate => candidate.Stage == stage) ?? Started(stage, at);
        if (skipped)
        {
            run.Skip(durationMs, at, stageKey);
        }
        else
        {
            run.Complete(durationMs, at, stageKey);
        }

        var done = _stages.Where(candidate => candidate.Status is StageRunStatus.Succeeded or StageRunStatus.Skipped).Select(candidate => candidate.Stage).Distinct(StringComparer.Ordinal).Count();
        Progress = Math.Max(Progress, totalStages <= 0 ? 0 : Math.Min(99, done * 100 / totalStages));
    }

    /// <summary>A stage failed.</summary>
    public void StageFailed(string stage, string error, long durationMs, DateTimeOffset at)
    {
        Stage = stage;
        (_stages.FindLast(run => run.Stage == stage) ?? Started(stage, at)).Fail(error, durationMs, at);
    }

    /// <summary>The run succeeded; its document's new generation is the one search uses.</summary>
    public Result Succeed(DateTimeOffset now)
    {
        var moved = Move(IngestionRunStatus.Succeeded);
        if (moved.IsSuccess)
        {
            Progress = 100;
            Stage = null;
            FinishedAt = now;
            AddDomainEvent(new IngestionRunEnded(this, now));
        }

        return moved;
    }

    /// <summary>The run failed, at its current stage.</summary>
    public Result Fail(string error, DateTimeOffset now)
    {
        var moved = Move(IngestionRunStatus.Failed);
        if (moved.IsSuccess)
        {
            Error = error;
            FinishedAt = now;
            AddDomainEvent(new IngestionRunEnded(this, now));
        }

        return moved;
    }

    /// <summary>A cancel was asked for: a queued run ends at once, a running one when its worker sees the request.</summary>
    public Result RequestCancel(DateTimeOffset now)
    {
        if (IsTerminal)
        {
            return Illegal(IngestionRunStatus.Cancelled);
        }

        CancelRequested = true;
        return Status == IngestionRunStatus.Queued ? Cancel(now) : Result.Success();
    }

    /// <summary>Takes a cancel request that was made while a worker held the run.</summary>
    public void AdoptCancelRequest()
    {
        if (!IsTerminal)
        {
            CancelRequested = true;
        }
    }

    /// <summary>The run stopped because a cancel was asked for.</summary>
    public Result Cancel(DateTimeOffset now)
    {
        var moved = Move(IngestionRunStatus.Cancelled);
        if (moved.IsSuccess)
        {
            FinishedAt = now;
            AddDomainEvent(new IngestionRunEnded(this, now));
        }

        return moved;
    }

    /// <summary>The run goes back to the queue: its worker was lost, or a failed or cancelled run is retried.</summary>
    public Result Requeue()
    {
        var moved = Move(IngestionRunStatus.Queued);
        if (moved.IsSuccess)
        {
            CancelRequested = false;
            FinishedAt = null;
        }

        return moved;
    }

    /// <summary>Marks a change, with a number that grows across every run, so that a progress stream can resume after it.</summary>
    public void Touch(long version) => Version = Math.Max(Version, version);

    private StageRun Started(string stage, DateTimeOffset at)
    {
        StageStarted(stage, at);
        return _stages[^1];
    }

    private Result Move(IngestionRunStatus target)
    {
        if (!IngestionTransitions.IsLegal(Status, target))
        {
            return Illegal(target);
        }

        Status = target;
        return Result.Success();
    }

    private Error Illegal(IngestionRunStatus target) =>
        SharedKernel.Error.Conflict("ingestion.illegal_transition", $"The run is {IngestionTransitions.Name(Status)}; it cannot become {IngestionTransitions.Name(target)}.");
}

/// <summary>Where a stage of a run stands.</summary>
internal enum StageRunStatus
{
    Running = 0,
    Succeeded = 1,
    Failed = 2,

    /// <summary>The stage found its result stored under its key, and did not do its work again (C1.4).</summary>
    Skipped = 3,
}

/// <summary>One stage of one attempt of a run (table <c>ingestion_stage_runs</c>), with its timings.</summary>
internal sealed class StageRun : IWorkspaceOwned
{
    private StageRun()
    {
    }

    public Guid RunId { get; private set; }

    public int Position { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public string Stage { get; private set; } = string.Empty;

    public StageRunStatus Status { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }

    public DateTimeOffset? FinishedAt { get; private set; }

    public long? DurationMs { get; private set; }

    public string Counters { get; private set; } = "{}";

    public string? ResultBlob { get; private set; }

    /// <summary>The key of the stage's result (L05, section 2), by which a later run finds it; null for a stage that stores none.</summary>
    public string? StageKey { get; private set; }

    public string Warnings { get; private set; } = "[]";

    public string? Error { get; private set; }

    public static StageRun Start(Guid run, WorkspaceId workspace, string stage, int position, DateTimeOffset at) =>
        new() { RunId = run, WorkspaceId = workspace, Stage = stage, Position = position, Status = StageRunStatus.Running, StartedAt = at };

    public void Complete(long durationMs, DateTimeOffset at, string? stageKey = null)
    {
        Status = StageRunStatus.Succeeded;
        DurationMs = durationMs;
        FinishedAt = at;
        StageKey = stageKey ?? StageKey;
    }

    /// <summary>Marks the stage as skipped: its result was found stored under its key.</summary>
    public void Skip(long durationMs, DateTimeOffset at, string? stageKey)
    {
        Status = StageRunStatus.Skipped;
        DurationMs = durationMs;
        FinishedAt = at;
        StageKey = stageKey ?? StageKey;
    }

    public void Fail(string error, long durationMs, DateTimeOffset at)
    {
        Status = StageRunStatus.Failed;
        Error = error;
        DurationMs = durationMs;
        FinishedAt = at;
    }
}

/// <summary>A run ended: it succeeded, failed or was cancelled.</summary>
internal sealed record IngestionRunEnded(Guid Run, WorkspaceId Workspace, DatasetId Dataset, DocumentId Document, IngestionRunStatus Status, string? Stage, string? Error, int Generation, DateTimeOffset OccurredAt) : IDomainEvent
{
    public IngestionRunEnded(IngestionRun run, DateTimeOffset at)
        : this(run.Id, run.WorkspaceId, run.DatasetId, run.DocumentId, run.Status, run.Stage, run.Error, run.TargetGeneration, at)
    {
    }
}
