using System.Linq.Expressions;
using PrismRag.Abstractions.Access;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Hosting;

/// <summary>What the host's authentication produced for the current request (L01, section 6).</summary>
public interface IPrincipalAccessor
{
    /// <summary>The caller of the current request, or null when it is not authenticated or there is no request.</summary>
    KnowledgePrincipal? Current { get; }
}

/// <summary>
/// Decides what the caller may do on the knowledge side (L01, section 6; L09, section 3). The members are those the
/// knowledge modules use today: a decision that tells forbidden from not found, and the filters of list queries. Until
/// the Access module's authoriser (C3.4) the Identity module implements it over its permission service.
/// </summary>
public interface IKnowledgeAuthorizer
{
    /// <summary>The decision for the caller, with the key scope the endpoint requires, if any.</summary>
    /// <param name="permission">The family of action.</param>
    /// <param name="resource">The resource.</param>
    /// <param name="scope">The key scope the endpoint requires, if any.</param>
    /// <param name="cancellationToken">Cancels the decision.</param>
    ValueTask<PermissionDecision> DecideAsync(Permission permission, ResourceRef resource, string? scope, CancellationToken cancellationToken);

    /// <summary>Whether the caller may.</summary>
    /// <param name="permission">The family of action.</param>
    /// <param name="resource">The resource.</param>
    /// <param name="cancellationToken">Cancels the decision.</param>
    ValueTask<bool> CanAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken);

    /// <summary>Success, or the error to answer with: forbidden, or not found where the caller may not know the resource exists.</summary>
    /// <param name="permission">The family of action.</param>
    /// <param name="resource">The resource.</param>
    /// <param name="cancellationToken">Cancels the decision.</param>
    ValueTask<Result> EnsureAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken);

    /// <summary>The resources of a list query the caller may read: their own, and every one shared with the tenant.</summary>
    /// <param name="source">The query.</param>
    IQueryable<T> FilterReadable<T>(IQueryable<T> source)
        where T : class, IShareable;

    /// <summary>The resources of a list query the caller may read, those granted to the caller or a group of theirs included.</summary>
    /// <param name="source">The query.</param>
    /// <param name="kind">The kind of resource the query lists.</param>
    /// <param name="granted">The test of a resource whose id is among those given.</param>
    /// <param name="cancellationToken">Stops the lookup of the grants.</param>
    ValueTask<IQueryable<T>> FilterReadableAsync<T>(IQueryable<T> source, string kind, Func<IReadOnlyCollection<string>, Expression<Func<T, bool>>> granted, CancellationToken cancellationToken)
        where T : class, IShareable;
}

/// <summary>
/// Maps the principals a source reports on a document (an e-mail address, a group of the source) to the tenant's own
/// subjects and groups (L01, section 6; L09). The default returns what it is given.
/// </summary>
public interface IPrincipalDirectory
{
    /// <summary>The tenant's access principals for the source's principals.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="sourcePrincipals">The principals the source reported.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    ValueTask<IReadOnlyList<string>> ResolveAsync(WorkspaceId tenant, IReadOnlyCollection<string> sourcePrincipals, CancellationToken cancellationToken);
}

/// <summary>
/// Where the knowledge side's audit records go (L01, section 6; L09, section 8): the host's audit store, or the log by
/// default. Records carry no content and no secret.
/// </summary>
public interface IKnowledgeAuditSink
{
    /// <summary>Writes a record.</summary>
    /// <param name="record">The record.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    ValueTask WriteAsync(KnowledgeAuditRecord record, CancellationToken cancellationToken);
}

/// <summary>
/// Records what the knowledge side audits (L09, section 8): a record goes to the outbox as a message of kind <c>audit</c>,
/// and the dispatcher delivers it to the <see cref="IKnowledgeAuditSink"/>, in order for a tenant, retrying until the sink
/// accepts. Code that audits calls this, never the sink.
/// </summary>
public interface IAuditRecorder
{
    /// <summary>Records an audit record.</summary>
    /// <param name="record">The record.</param>
    /// <param name="cancellationToken">Cancels the recording.</param>
    ValueTask RecordAsync(KnowledgeAuditRecord record, CancellationToken cancellationToken);
}

/// <summary>An audit record of the knowledge side, in the suite's shape (L01, section 6).</summary>
/// <param name="Tenant">The tenant it happened in, if any.</param>
/// <param name="ActorKind">The kind of actor: <c>user</c>, <c>key</c>, <c>app</c>, <c>service</c>, <c>system</c>.</param>
/// <param name="ActorId">The actor's subject, if known.</param>
/// <param name="Action">What was done, such as <c>dataset.sharing_change</c>.</param>
/// <param name="TargetKind">The kind of thing it was done to.</param>
/// <param name="TargetId">The thing's identifier.</param>
/// <param name="Outcome"><see cref="Success"/> or <see cref="Failure"/>.</param>
/// <param name="At">When.</param>
public sealed record KnowledgeAuditRecord(WorkspaceId? Tenant, string ActorKind, string? ActorId, string Action, string? TargetKind, string? TargetId, string Outcome, DateTimeOffset At)
{
    /// <summary>The outcome of an action that succeeded.</summary>
    public const string Success = "success";

    /// <summary>The outcome of an action that failed.</summary>
    public const string Failure = "failure";

    /// <summary>The trace the action belongs to, if any.</summary>
    public string? TraceId { get; init; }

    /// <summary>The run the action belongs to, if any.</summary>
    public string? RunId { get; init; }

    /// <summary>The client's address, for a request.</summary>
    public string? SourceAddress { get; init; }

    /// <summary>More about it, as a flat map; never content or a secret.</summary>
    public IReadOnlyDictionary<string, string> Details { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>
/// A request to run a script of a skill (L06, section 5.4): the script reads one JSON value on standard input and writes
/// one on standard output; a non-zero exit is a failure.
/// </summary>
/// <param name="Tenant">The tenant.</param>
/// <param name="Skill">The skill's name.</param>
/// <param name="Version">The skill version.</param>
/// <param name="Path">The script's path in the skill, under <c>scripts/</c>.</param>
/// <param name="Input">The value given on standard input.</param>
public sealed record SkillScriptRequest(WorkspaceId Tenant, string Skill, string Version, string Path, System.Text.Json.Nodes.JsonNode? Input)
{
    /// <summary>Opens a file of the skill version, read-only.</summary>
    public Func<string, CancellationToken, Task<Stream>>? OpenFile { get; init; }

    /// <summary>The longest the script may run.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Runs a skill's script in a sandbox: no network, the skill's files read-only, the host's limits (L06, section 5.4).
/// Prism-RAG ships none; a host that has one, such as over Prism-Agents' sandbox, registers it, and templates may then use
/// scripts as steps (TPL-405).
/// </summary>
public interface ISkillScriptRunner
{
    /// <summary>Runs the script and answers the value it wrote.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    Task<System.Text.Json.Nodes.JsonNode?> RunAsync(SkillScriptRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// The host's agentic retriever (L01, section 6; C5.7): an agent that searches, reads and navigates the datasets with the
/// retrieval toolset under the caller's principal, within the effort level's limits and the deadline, and answers with the
/// passages it read and, when asked, an answer. Prism-RAG ships none and builds no agent; a host that has one, such as
/// Prism-Agents, registers it, and the strategy <c>agentic</c> is then available.
/// </summary>
public interface IAgenticRetriever
{
    /// <summary>Runs the retrieval.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    Task<Result<AgenticResult>> RetrieveAsync(AgenticRequest request, CancellationToken cancellationToken);
}

/// <summary>A request to the host's agentic retriever (L01, section 6).</summary>
/// <param name="Question">The question.</param>
/// <param name="Principal">The caller, under whom every tool runs.</param>
/// <param name="Datasets">The datasets in scope, after the read rule; access lists are applied by each tool.</param>
public sealed record AgenticRequest(string Question, KnowledgePrincipal Principal, IReadOnlyList<DatasetId> Datasets)
{
    /// <summary>The conversation before the question.</summary>
    public IReadOnlyList<Retrieval.RetrievalTurn> History { get; init; } = [];

    /// <summary>The effort level, which the retriever enforces as its run's limits: <c>low</c>, <c>medium</c>, <c>high</c> or <c>ultra</c> (L08, section 6).</summary>
    public string Effort { get; init; } = "medium";

    /// <summary>Whether an answer is wanted beside the passages.</summary>
    public bool WantAnswer { get; init; }

    /// <summary>Whether the retriever may search the web.</summary>
    public bool AllowWebSearch { get; init; }

    /// <summary>When the run must end; it caps the effort level's time.</summary>
    public required DateTimeOffset Deadline { get; init; }

    /// <summary>The run it belongs to, for the trace.</summary>
    public string? RunId { get; init; }

    /// <summary>The session it belongs to, for the trace.</summary>
    public string? SessionId { get; init; }
}

/// <summary>What the host's agentic retriever answers (L01, section 6).</summary>
/// <param name="Read">The passages it read and relied on, best first.</param>
/// <param name="Answer">Its answer, with markers that cite the passages by their order from 1, when one was wanted.</param>
/// <param name="Completeness">Whether its limits or the deadline ended it early.</param>
/// <param name="Trace">What it did.</param>
public sealed record AgenticResult(IReadOnlyList<Retrieval.RankedChunk> Read, string? Answer, Retrieval.Completeness Completeness, Retrieval.RetrievalTrace Trace);

