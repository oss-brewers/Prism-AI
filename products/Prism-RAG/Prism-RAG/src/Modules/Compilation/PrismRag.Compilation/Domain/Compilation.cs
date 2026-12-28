using PrismRag.Abstractions.Access;
using System.Text.Json;
using PrismRag.Compilation.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Domain;

/// <summary>
/// A compiled artifact (table <c>artifacts</c>): its identity is the dataset, the kind and the slug; a document-scope
/// artifact names its document. Its body is JSON, its sources the chunks it was made from, its content hash what decides
/// whether a compile changed it, and a manual one keeps a person's edit until a regeneration is asked for.
/// </summary>
internal sealed class Artifact : ITenantOwned
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; set; }

    public DatasetId DatasetId { get; set; }

    public DocumentId? DocumentId { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string Slug { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public Guid? ParentId { get; set; }

    /// <summary>The body as JSON.</summary>
    public string Body { get; set; } = "{}";

    public string? Summary { get; set; }

    /// <summary>The chunks it was made from, as a JSON array of chunk ids.</summary>
    public string Sources { get; set; } = "[]";

    public string ContentHash { get; set; } = string.Empty;

    public bool IsManual { get; set; }

    public int Generation { get; set; }

    public string? UpdatedReason { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A relation between two artifacts of a dataset (table <c>artifact_edges</c>), such as two entities of a graph.</summary>
internal sealed class ArtifactEdge : ITenantOwned
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; set; }

    public DatasetId DatasetId { get; set; }

    public Guid FromId { get; set; }

    public Guid ToId { get; set; }

    public string Relation { get; set; } = string.Empty;

    public double Weight { get; set; }

    public string Sources { get; set; } = "[]";
}

/// <summary>Why a compilation was queued.</summary>
internal static class BacklogReasons
{
    public const string Added = "added";

    public const string Changed = "changed";

    public const string Removed = "removed";

    public const string Manual = "manual";
}

/// <summary>
/// A change that waits to be compiled at dataset scope (table <c>compile_backlog</c>; design document 05, section
/// 13.1): one item per dataset, kind and document, claimed with a lease by the scheduler that compiles it, and released
/// with a backoff when the compilation fails.
/// </summary>
internal sealed class CompileBacklogItem : ITenantOwned
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; set; }

    public DatasetId DatasetId { get; set; }

    /// <summary>The document that changed; none for a regeneration of the whole dataset.</summary>
    public DocumentId? DocumentId { get; set; }

    public string Kind { get; set; } = string.Empty;

    /// <summary>The compilation template version the change is compiled with; its <c>model</c> is the chat model.</summary>
    public Guid TemplateVersionId { get; set; }

    public string Reason { get; set; } = BacklogReasons.Added;

    public DateTimeOffset EnqueuedAt { get; set; }

    /// <summary>When it may be claimed: its enqueueing, or after a failure, the end of the backoff.</summary>
    public DateTimeOffset AvailableAt { get; set; }

    public int Attempts { get; set; }

    public string? ClaimedBy { get; set; }

    public DateTimeOffset? ClaimedUntil { get; set; }

    /// <summary>True when it changed again while it was being compiled, so that it is compiled once more.</summary>
    public bool Again { get; set; }
}

/// <summary>Where a compile run stands.</summary>
internal static class CompileRunStates
{
    public const string Running = "running";

    public const string Succeeded = "succeeded";

    public const string Failed = "failed";
}

/// <summary>One compilation of a kind of artifact of a dataset (table <c>compile_runs</c>), with its counts and its cost.</summary>
internal sealed class CompileRun : ITenantOwned
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; set; }

    public DatasetId DatasetId { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string Status { get; set; } = CompileRunStates.Running;

    /// <summary>The compilation template version the run compiled with, which a regeneration uses again.</summary>
    public Guid TemplateVersionId { get; set; }

    /// <summary>The counts of the run as JSON: documents, artifacts written and unchanged, input and output tokens.</summary>
    public string Counters { get; set; } = "{}";

    public string? Error { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }
}

/// <summary>What a compiler cached for some content (table <c>compilation_cache</c>), keyed by the compiler, the model and the compiler's key.</summary>
internal sealed class CompilationCacheEntry : ITenantOwned
{
    public TenantId TenantId { get; set; }

    /// <summary>The SHA-256 of the compiler, the model and the compiler's own key, in lower-case hexadecimal.</summary>
    public string Key { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
}
