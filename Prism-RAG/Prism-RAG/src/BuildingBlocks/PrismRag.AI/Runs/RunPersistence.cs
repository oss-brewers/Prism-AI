using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PrismRag.Abstractions.Agents;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Runs;

/// <summary>The persistence module of the AI runtime: its history table is <c>__migrations_ai</c>.</summary>
internal sealed class AiRuntimePersistence : IPersistenceModule
{
    public static string Name => "ai";
}

/// <summary>
/// The run tables of design document 02, section 4.7: <c>runs</c>, <c>run_events</c>, <c>pending_requests</c> and
/// <c>workflow_checkpoints</c>. The service owns the run as a resource; the built-in host owns the lease columns of
/// <c>runs</c>, the events and the pending requests (ADR-028).
/// </summary>
internal sealed class AiRuntimeDbContext(DbContextOptions<AiRuntimeDbContext> options) : ModuleDbContext<AiRuntimePersistence>(options)
{
    public DbSet<Run> Runs => Set<Run>();

    public DbSet<RunEventRow> RunEvents => Set<RunEventRow>();

    public DbSet<PendingRequestRow> PendingRequests => Set<PendingRequestRow>();

    public DbSet<WorkflowCheckpointRow> Checkpoints => Set<WorkflowCheckpointRow>();

    public DbSet<RunEffectRow> RunEffects => Set<RunEffectRow>();
}

/// <summary>
/// One workflow run (table <c>runs</c>): what it runs, for whom, where it stands and what it produced. The service writes
/// it as a projection of what the host reports; the lease and host columns are the built-in host's, which it writes
/// with statements of its own.
/// </summary>
public sealed class Run : AggregateRoot<RunId>, IWorkspaceOwned
{
    private Run(RunId id, WorkspaceId workspaceId, RunKind kind, string definitionRef, string definitionHash, string inputs, RunStatus status, DateTimeOffset createdAt)
        : base(id)
    {
        WorkspaceId = workspaceId;
        Kind = kind;
        DefinitionRef = definitionRef;
        DefinitionHash = definitionHash;
        Inputs = inputs;
        Status = status;
        CreatedAt = createdAt;
    }

    /// <inheritdoc />
    public WorkspaceId WorkspaceId { get; private set; }

    /// <summary>What kind of workflow it runs.</summary>
    public RunKind Kind { get; private set; }

    /// <summary>The definition it runs.</summary>
    public string DefinitionRef { get; private set; }

    /// <summary>The definition hash of the version it runs.</summary>
    public string DefinitionHash { get; private set; }

    /// <summary>The agent session, for an agent run.</summary>
    public Guid? SessionId { get; private set; }

    /// <summary>The run that started it, for a child run.</summary>
    public RunId? ParentRunId { get; private set; }

    /// <summary>Where it stands.</summary>
    public RunStatus Status { get; private set; }

    /// <summary>Its input, as JSON.</summary>
    public string Inputs { get; private set; }

    /// <summary>Its outputs, as a JSON array, once it succeeded.</summary>
    public string? Outputs { get; private set; }

    /// <summary>What it used, as JSON.</summary>
    public string? Usage { get; private set; }

    /// <summary>Why it failed, as problem details in JSON.</summary>
    public string? Error { get; private set; }

    /// <summary>How many nodes it executed.</summary>
    public int StepCount { get; private set; }

    /// <summary>How deep it is among child runs: 0 for a run started on its own, one more than its parent's for a child.</summary>
    public int Depth { get; private set; }

    /// <summary>When it last came to rest suspended, while it is; the suspension limit is counted from it.</summary>
    public DateTimeOffset? SuspendedAt { get; private set; }

    /// <summary>The replica of the built-in host that holds it. Written by the host only.</summary>
    public string? LeaseOwner { get; private set; }

    /// <summary>Until when the replica holds it. Written by the host only.</summary>
    public DateTimeOffset? LeaseUntil { get; private set; }

    /// <summary>Where the built-in host has it, which is authoritative while it runs. Written by the host only.</summary>
    public string? HostState { get; private set; }

    /// <summary>Whether a cancel was asked for. Written by the host only.</summary>
    public bool CancelRequested { get; private set; }

    /// <summary>What started it.</summary>
    public string? Trigger { get; private set; }

    /// <summary>When it was created.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>When it began to execute.</summary>
    public DateTimeOffset? StartedAt { get; private set; }

    /// <summary>When it came to its end.</summary>
    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>
    /// The W3C trace context of the request or job that started it, which every segment of its execution continues,
    /// on whichever replica (NFR-OBS-002, WP-9.8).
    /// </summary>
    public string? TraceParent { get; private set; }

    /// <summary>Whether it has come to its end.</summary>
    public bool IsFinished => IsTerminal(Status);

    /// <summary>A run of a request, created running for an interactive start or queued for a detached one.</summary>
    public static Run Create(RunId id, RunRequest request, bool interactive, DateTimeOffset now, string? traceParent = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var run = new Run(id, request.Workspace, request.Workflow.Kind, request.Workflow.DefinitionId, request.Workflow.VersionHash, request.Input.GetRawText(), interactive ? RunStatus.Running : RunStatus.Queued, now)
        {
            SessionId = request.Session,
            ParentRunId = request.ParentRun,
            Depth = request.Depth,
            Trigger = request.Trigger,
            StartedAt = interactive ? now : null,
            TraceParent = traceParent is { Length: <= MaximumTraceParentLength } ? traceParent : null,
        };
        return run;
    }

    /// <summary>The longest trace context kept.</summary>
    public const int MaximumTraceParentLength = 100;

    /// <summary>Whether a status ends a run.</summary>
    public static bool IsTerminal(RunStatus status) => status is RunStatus.Succeeded or RunStatus.Failed or RunStatus.Cancelled or RunStatus.Expired;

    /// <summary>The run executes again, after a reply.</summary>
    /// <exception cref="InvalidOperationException">The run has ended.</exception>
    public void Resume(DateTimeOffset now)
    {
        Refuse(RunStatus.Running);
        Status = RunStatus.Running;
        StartedAt ??= now;
        SuspendedAt = null;
    }

    /// <summary>
    /// The run came to rest as the host reports it. Telling it the status it has already changes nothing, so that the
    /// host may report a rest more than once; an end is recorded once, with <see cref="RunFinished"/>.
    /// </summary>
    /// <returns>True when the run changed.</returns>
    /// <exception cref="InvalidOperationException">The run has ended in another status.</exception>
    public bool Rest(RunStatus status, string? outputs, string? error, int stepCount, DateTimeOffset now, string? usage = null)
    {
        if (status == Status)
        {
            return false;
        }

        Refuse(status);
        Status = status;
        StartedAt ??= now;
        StepCount = Math.Max(StepCount, stepCount);
        SuspendedAt = status == RunStatus.Suspended ? now : null;
        Usage = usage ?? Usage;
        if (IsTerminal(status))
        {
            Outputs = outputs;
            Error = error;
            FinishedAt = now;
            AddDomainEvent(new RunFinished(Id, WorkspaceId, Kind, DefinitionRef, status, now));
        }
        else if (status == RunStatus.Suspended)
        {
            AddDomainEvent(new RunWentToSleep(Id, WorkspaceId, Kind, DefinitionRef, now));
        }

        return true;
    }

    private void Refuse(RunStatus next)
    {
        if (IsTerminal(Status))
        {
            throw new InvalidOperationException($"The run {Id} ended {Status}; it cannot become {next}.");
        }
    }
}

/// <summary>A run suspended, to wait for input or an approval.</summary>
internal sealed record RunWentToSleep(RunId Run, WorkspaceId Workspace, RunKind Kind, string DefinitionId, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A run came to its end.</summary>
internal sealed record RunFinished(RunId Run, WorkspaceId Workspace, RunKind Kind, string DefinitionId, RunStatus Status, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>Publishes <see cref="RunCompleted"/> when a run ends.</summary>
internal sealed class RunEventMapper : IIntegrationEventMapper
{
    public IEnumerable<OutgoingEvent> Map(IDomainEvent domainEvent)
    {
        if (domainEvent is RunFinished finished)
        {
            yield return OutgoingEvent.Of(new RunCompleted(finished.Run, finished.Workspace, finished.Kind, finished.DefinitionId, finished.Status), finished.Workspace);
        }

        if (domainEvent is RunWentToSleep suspended)
        {
            yield return OutgoingEvent.Of(new RunSuspended(suspended.Run, suspended.Workspace, suspended.Kind, suspended.DefinitionId), suspended.Workspace);
        }
    }
}

/// <summary>An event the built-in host stored (table <c>run_events</c>, partitioned by month). Written once.</summary>
[AppendOnlyRow]
internal sealed class RunEventRow : IWorkspaceOwned
{
    public WorkspaceId WorkspaceId { get; set; }

    public RunId RunId { get; set; }

    public long Seq { get; set; }

    public string Type { get; set; } = string.Empty;

    public string? ExecutorId { get; set; }

    public DateTimeOffset At { get; set; }

    public string Data { get; set; } = "{}";
}

/// <summary>A request a run waits for, and its answer once it has one (table <c>pending_requests</c>).</summary>
internal sealed class PendingRequestRow : IWorkspaceOwned
{
    public WorkspaceId WorkspaceId { get; set; }

    public RunId RunId { get; set; }

    public string RequestId { get; set; } = string.Empty;

    public string PortId { get; set; } = string.Empty;

    public string Kind { get; set; } = "input";

    public string Payload { get; set; } = "{}";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? AnsweredAt { get; set; }

    public string? Answer { get; set; }
}

/// <summary>A checkpoint of a run (table <c>workflow_checkpoints</c>; design document 02, section 4.8). Written once.</summary>
[AppendOnlyRow]
internal sealed class WorkflowCheckpointRow : IWorkspaceOwned
{
    public WorkspaceId WorkspaceId { get; set; }

    public RunId RunId { get; set; }

    public Guid CheckpointId { get; set; }

    public Guid? ParentCheckpointId { get; set; }

    /// <summary>The order checkpoints were made in, which their times and ids cannot tell within one millisecond.</summary>
    public long Position { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public string Envelope { get; set; } = "{}";

    public byte[] Payload { get; set; } = [];
}

/// <summary>
/// An effect a node began or finished in a run (table <c>run_effects</c>; design document 04, section 6.4), by its
/// idempotency key. A node whose effect cannot be repeated asks for confirmation when it finds its key here, since the
/// effect may have happened before the run was recovered.
/// </summary>
internal sealed class RunEffectRow : IWorkspaceOwned
{
    public WorkspaceId WorkspaceId { get; set; }

    public RunId RunId { get; set; }

    public string EffectKey { get; set; } = string.Empty;

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>The text an enumeration is stored as: its name in snake case, such as <c>iteration_child</c>.</summary>
internal static class EnumText
{
    public static PropertyBuilder<TEnum> AsSnakeText<TEnum>(this PropertyBuilder<TEnum> property, int maxLength = 20)
        where TEnum : struct, Enum =>
        property.HasConversion(value => SnakeCase.Of(value.ToString()), text => Parse<TEnum>(text)).HasMaxLength(maxLength);

    public static TEnum Parse<TEnum>(string text)
        where TEnum : struct, Enum =>
        Enum.TryParse<TEnum>(text.Replace("_", string.Empty, StringComparison.Ordinal), ignoreCase: true, out var value)
            ? value
            : throw new InvalidOperationException($"'{text}' is not a {typeof(TEnum).Name}.");
}

[EntityConfigurationFor(typeof(AiRuntimeDbContext))]
internal sealed class RunConfiguration : IEntityTypeConfiguration<Run>
{
    public void Configure(EntityTypeBuilder<Run> builder)
    {
        builder.ToTable("runs");
        builder.HasKey(run => run.Id);
        builder.Property(run => run.Id).ValueGeneratedNever();
        builder.Ignore(run => run.DomainEvents);
        builder.Ignore(run => run.IsFinished);
        builder.Property(run => run.Kind).AsSnakeText();
        builder.Property(run => run.Status).AsSnakeText();
        builder.Property(run => run.DefinitionRef).HasMaxLength(200);
        builder.Property(run => run.DefinitionHash).HasMaxLength(128);
        builder.Property(run => run.Inputs).HasColumnType("jsonb");
        builder.Property(run => run.Outputs).HasColumnType("jsonb");
        builder.Property(run => run.Usage).HasColumnType("jsonb");
        builder.Property(run => run.Error).HasColumnType("jsonb");
        builder.Property(run => run.LeaseOwner).HasMaxLength(200);
        builder.Property(run => run.HostState).HasMaxLength(20);
        builder.Property(run => run.Trigger).HasMaxLength(50);
        builder.Property(run => run.TraceParent).HasMaxLength(Run.MaximumTraceParentLength);
        builder.HasIndex(run => new { run.WorkspaceId, run.CreatedAt });
        builder.HasIndex(run => new { run.WorkspaceId, run.Kind, run.DefinitionRef, run.CreatedAt });
        builder.HasIndex(run => run.ParentRunId).HasFilter("parent_run_id IS NOT NULL");

        // What the suspension expiry looks for: runs that wait, oldest first.
        builder.HasIndex(run => run.SuspendedAt).HasFilter("status = 'suspended'").HasDatabaseName("ix_runs_suspended");

        // What a replica with the runs role looks for: runs not taken yet, and runs whose lease ran out.
        builder.HasIndex(run => new { run.HostState, run.LeaseUntil }).HasFilter("host_state IN ('pending', 'running')").HasDatabaseName("ix_runs_recoverable");
    }
}

[EntityConfigurationFor(typeof(AiRuntimeDbContext))]
internal sealed class RunEventConfiguration : IEntityTypeConfiguration<RunEventRow>
{
    public void Configure(EntityTypeBuilder<RunEventRow> builder)
    {
        // Partitioned by month on "at" (design document 02, section 3), so the partition key is part of the key.
        builder.ToTable("run_events");
        builder.HasKey(row => new { row.RunId, row.Seq, row.At });
        builder.Property(row => row.Type).HasMaxLength(50);
        builder.Property(row => row.ExecutorId).HasMaxLength(300);
        builder.Property(row => row.Data).HasColumnType("jsonb");
    }
}

[EntityConfigurationFor(typeof(AiRuntimeDbContext))]
internal sealed class PendingRequestConfiguration : IEntityTypeConfiguration<PendingRequestRow>
{
    public void Configure(EntityTypeBuilder<PendingRequestRow> builder)
    {
        builder.ToTable("pending_requests");
        builder.HasKey(row => new { row.RunId, row.RequestId });
        builder.Property(row => row.RequestId).HasMaxLength(200);
        builder.Property(row => row.PortId).HasMaxLength(200);
        builder.Property(row => row.Kind).HasMaxLength(20);
        builder.Property(row => row.Payload).HasColumnType("jsonb");
        builder.Property(row => row.Answer).HasColumnType("jsonb");
        builder.HasOne<Run>().WithMany().HasForeignKey(row => row.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

[EntityConfigurationFor(typeof(AiRuntimeDbContext))]
internal sealed class WorkflowCheckpointConfiguration : IEntityTypeConfiguration<WorkflowCheckpointRow>
{
    public void Configure(EntityTypeBuilder<WorkflowCheckpointRow> builder)
    {
        builder.ToTable("workflow_checkpoints");
        builder.HasKey(row => new { row.RunId, row.CheckpointId });
        builder.Property(row => row.Envelope).HasColumnType("jsonb");
        builder.Property(row => row.Position).UseIdentityAlwaysColumn();
        builder.HasIndex(row => new { row.WorkspaceId, row.RunId, row.CreatedAt }).IsDescending(false, false, true);
        builder.HasIndex(row => new { row.RunId, row.Position });
    }
}

[EntityConfigurationFor(typeof(AiRuntimeDbContext))]
internal sealed class RunEffectConfiguration : IEntityTypeConfiguration<RunEffectRow>
{
    public void Configure(EntityTypeBuilder<RunEffectRow> builder)
    {
        builder.ToTable("run_effects");
        builder.HasKey(row => new { row.RunId, row.EffectKey });
        builder.Property(row => row.EffectKey).HasMaxLength(300);
        builder.HasOne<Run>().WithMany().HasForeignKey(row => row.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}
