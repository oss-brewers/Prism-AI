using System.Text.Json;
using PrismRag.Compilation.Contracts;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Domain;

/// <summary>One template of a group (table <c>compilation_templates</c>): a kind of artifact, its rules and its compiler's settings.</summary>
internal sealed class Template : IWorkspaceOwned
{
    public Guid Id { get; set; }

    public WorkspaceId WorkspaceId { get; set; }

    public Guid GroupId { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string? GlobalRules { get; set; }

    /// <summary>The compiler's settings as JSON, or null for its defaults.</summary>
    public string? Settings { get; set; }

    public TemplateDto ToDto() => new(Kind, GlobalRules, Settings is null ? null : JsonDocument.Parse(Settings).RootElement.Clone());
}

/// <summary>
/// A template group (FR-KC-001; table <c>compilation_template_groups</c>): templates of distinct kinds, which a
/// pipeline's Compiler stage names together with the model to use. Each template's settings are checked against its
/// compiler's schema, and a group holds at most one template of a kind.
/// </summary>
internal sealed class TemplateGroup : AggregateRoot<Guid>, IWorkspaceOwned, IShareable
{
    public const int MaximumNameLength = 128;

    public const int MaximumDescriptionLength = 2000;

    public const int MaximumRulesLength = 4000;

    private readonly List<Template> _templates = [];

    private TemplateGroup(Guid id)
        : base(id)
    {
    }

    public WorkspaceId WorkspaceId { get; private set; }

    public UserId OwnerUserId { get; private set; }

    public SharingScope SharingScope { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public IReadOnlyList<Template> Templates => _templates;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// A new group, or the problems of its request. The schemas are the settings schema of each kind the platform
    /// compiles; a kind not in them is unknown.
    /// </summary>
    public static Result<TemplateGroup> Create(Guid id, WorkspaceId workspace, UserId owner, TemplateGroupRequest request, IReadOnlyDictionary<string, Abstractions.Common.JsonSchemaDocument> schemas, DateTimeOffset now)
    {
        var group = new TemplateGroup(id) { WorkspaceId = workspace, OwnerUserId = owner, CreatedAt = now };
        var applied = group.Apply(request, schemas, now);
        return applied.IsFailure ? applied.Error : group;
    }

    /// <summary>Replaces every setting and template with the request's.</summary>
    public Result Replace(TemplateGroupRequest request, IReadOnlyDictionary<string, Abstractions.Common.JsonSchemaDocument> schemas, DateTimeOffset now) => Apply(request, schemas, now);

    public TemplateGroupDto ToDto() =>
        new(Id, Name, Description, SharingScope.ToWireName(), [.. _templates.OrderBy(template => Order(template.Kind)).Select(template => template.ToDto())], OwnerUserId, CreatedAt, UpdatedAt);

    /// <summary>The template of a kind, or null.</summary>
    public Template? Of(string kind) => _templates.Find(template => string.Equals(template.Kind, kind, StringComparison.Ordinal));

    private static int Order(string kind)
    {
        var index = ArtifactKinds.All.ToList().IndexOf(kind);
        return index < 0 ? int.MaxValue : index;
    }

    private Result Apply(TemplateGroupRequest request, IReadOnlyDictionary<string, Abstractions.Common.JsonSchemaDocument> schemas, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(schemas);
        var failures = new List<KeyValuePair<string, string>>();
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaximumNameLength)
        {
            failures.Add(new("name", $"Give the group a name of at most {MaximumNameLength} characters."));
        }

        if (request.Description is { Length: > MaximumDescriptionLength })
        {
            failures.Add(new("description", $"A description has at most {MaximumDescriptionLength} characters."));
        }

        SharingScope scope = SharingScope.Private;
        if (request.SharingScope is { } named && !SharingScopes.TryParse(named, out scope))
        {
            failures.Add(new("sharingScope", "The sharing scope is private or workspace."));
        }

        var templates = request.Templates ?? [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < templates.Count; index++)
        {
            var template = templates[index];
            var field = $"templates[{index}]";
            if (template is null || string.IsNullOrWhiteSpace(template.Kind))
            {
                failures.Add(new($"{field}.kind", "Name the kind of artifact."));
                continue;
            }

            if (!schemas.TryGetValue(template.Kind, out var schema))
            {
                failures.Add(new($"{field}.kind", $"{template.Kind} is not a kind the platform compiles; it compiles {string.Join(", ", schemas.Keys.Order(StringComparer.Ordinal))}."));
                continue;
            }

            if (!seen.Add(template.Kind))
            {
                failures.Add(new($"{field}.kind", $"The group has a {template.Kind} template already; a group holds one template of a kind."));
            }

            if (template.GlobalRules is { Length: > MaximumRulesLength })
            {
                failures.Add(new($"{field}.globalRules", $"The rules have at most {MaximumRulesLength} characters."));
            }

            if (template.Settings is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } settings)
            {
                foreach (var problem in PrismRag.Abstractions.Agents.JsonSchemaChecker.Check(schema.Root, settings))
                {
                    failures.Add(new($"{field}.settings", problem));
                }
            }
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, CompilationErrors.Invalid);
        }

        Name = name;
        Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        SharingScope = scope;
        _templates.Clear();
        _templates.AddRange(templates.Select(template => new Template
        {
            Id = IdFactory.System.NewGuid(),
            WorkspaceId = WorkspaceId,
            GroupId = Id,
            Kind = template.Kind,
            GlobalRules = string.IsNullOrWhiteSpace(template.GlobalRules) ? null : template.GlobalRules.Trim(),
            Settings = template.Settings is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } given ? given.GetRawText() : null,
        }));
        UpdatedAt = now;
        return Result.Success();
    }
}

/// <summary>
/// A compiled artifact (table <c>artifacts</c>): its identity is the dataset, the kind and the slug; a document-scope
/// artifact names its document. Its body is JSON, its sources the chunks it was made from, its content hash what decides
/// whether a compile changed it, and a manual one keeps a person's edit until a regeneration is asked for.
/// </summary>
internal sealed class Artifact : IWorkspaceOwned
{
    public Guid Id { get; set; }

    public WorkspaceId WorkspaceId { get; set; }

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
internal sealed class ArtifactEdge : IWorkspaceOwned
{
    public Guid Id { get; set; }

    public WorkspaceId WorkspaceId { get; set; }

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
internal sealed class CompileBacklogItem : IWorkspaceOwned
{
    public Guid Id { get; set; }

    public WorkspaceId WorkspaceId { get; set; }

    public DatasetId DatasetId { get; set; }

    /// <summary>The document that changed; none for a regeneration of the whole dataset.</summary>
    public DocumentId? DocumentId { get; set; }

    public string Kind { get; set; } = string.Empty;

    public Guid TemplateGroupId { get; set; }

    public string Reason { get; set; } = BacklogReasons.Added;

    public string? ChatModel { get; set; }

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
internal sealed class CompileRun : IWorkspaceOwned
{
    public Guid Id { get; set; }

    public WorkspaceId WorkspaceId { get; set; }

    public DatasetId DatasetId { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string Status { get; set; } = CompileRunStates.Running;

    /// <summary>The template group the run compiled with, which a regeneration uses again.</summary>
    public Guid TemplateGroupId { get; set; }

    /// <summary>The chat model the run used, <c>model@instance@provider</c>; the workspace's default when null.</summary>
    public string? ChatModel { get; set; }

    /// <summary>The counts of the run as JSON: documents, artifacts written and unchanged, input and output tokens.</summary>
    public string Counters { get; set; } = "{}";

    public string? Error { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }
}

/// <summary>What a compiler cached for some content (table <c>compilation_cache</c>), keyed by the compiler, the model and the compiler's key.</summary>
internal sealed class CompilationCacheEntry : IWorkspaceOwned
{
    public WorkspaceId WorkspaceId { get; set; }

    /// <summary>The SHA-256 of the compiler, the model and the compiler's own key, in lower-case hexadecimal.</summary>
    public string Key { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
}
