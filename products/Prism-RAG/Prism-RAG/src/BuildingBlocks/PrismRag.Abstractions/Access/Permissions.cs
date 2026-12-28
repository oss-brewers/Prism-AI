using System.Collections.Frozen;

namespace PrismRag.Abstractions.Access;

/// <summary>
/// The tenant-wide permissions of the context layer (L09, section 3), in the suite's form <c>rag.&lt;resource&gt;.&lt;action&gt;</c>.
/// A credential may carry a permission in this form or in its older name for one major version; <see cref="Normalise"/>
/// reads both and answers the suite form, which is the only form Prism-RAG keeps and shows.
/// </summary>
public static class RagPermissions
{
    /// <summary>Read every dataset, memory, template and skill of the tenant. Older name: <c>knowledge.read_all</c>.</summary>
    public const string KnowledgeRead = "rag.knowledge.read";

    /// <summary>Change every dataset, memory, template and skill of the tenant. Older name: <c>knowledge.write_all</c>.</summary>
    public const string KnowledgeWrite = "rag.knowledge.write";

    /// <summary>Create datasets, memories, templates and skills. Older name: <c>knowledge.create</c>.</summary>
    public const string KnowledgeCreate = "rag.knowledge.create";

    /// <summary>Publish and retire templates. Older name: <c>templates.publish</c>.</summary>
    public const string TemplatesPublish = "rag.templates.publish";

    /// <summary>Manage the sources of the tenant. Older name: <c>sources.manage</c>.</summary>
    public const string SourcesManage = "rag.sources.manage";

    /// <summary>Administer the tenant: keys, limits, erasure, export, index maintenance, webhooks. Older name: <c>knowledge.admin</c>.</summary>
    public const string AdminManage = "rag.admin.manage";

    private static readonly FrozenDictionary<string, string> _older = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["knowledge.read_all"] = KnowledgeRead,
        ["knowledge.write_all"] = KnowledgeWrite,
        ["knowledge.create"] = KnowledgeCreate,
        ["templates.publish"] = TemplatesPublish,
        ["sources.manage"] = SourcesManage,
        ["knowledge.admin"] = AdminManage,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Every permission, in the suite form.</summary>
    public static IReadOnlyList<string> All { get; } = [KnowledgeRead, KnowledgeWrite, KnowledgeCreate, TemplatesPublish, SourcesManage, AdminManage];

    /// <summary>The older names and the suite form each maps to, kept for one major version.</summary>
    public static IReadOnlyDictionary<string, string> OlderNames => _older;

    /// <summary>The suite form of a permission given in either form, or null when the text names no permission.</summary>
    /// <param name="permission">A permission, in the suite form or its older name.</param>
    public static string? Normalise(string? permission)
    {
        var text = permission?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        return All.Contains(text, StringComparer.Ordinal) ? text : _older.GetValueOrDefault(text);
    }

    /// <summary>The suite forms of the permissions given, each once, in order; names that are no permission are left out.</summary>
    /// <param name="permissions">Permissions in either form.</param>
    public static IReadOnlySet<string> NormaliseAll(IEnumerable<string?> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        return permissions.Select(Normalise).OfType<string>().ToFrozenSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// The role of the platform's role matrix that the permissions amount to, while the authoriser still decides by that
    /// matrix: <c>owner</c> for <see cref="AdminManage"/>, <c>admin</c> for <see cref="KnowledgeWrite"/>, <c>editor</c> for
    /// <see cref="KnowledgeCreate"/>, <c>viewer</c> for any other permission; none without a permission.
    /// </summary>
    /// <param name="permissions">Permissions in the suite form.</param>
    public static SharedKernel.WorkspaceRole? RoleOf(IReadOnlySet<string> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        return permissions.Contains(AdminManage) ? SharedKernel.WorkspaceRole.Owner
            : permissions.Contains(KnowledgeWrite) ? SharedKernel.WorkspaceRole.Admin
            : permissions.Contains(KnowledgeCreate) ? SharedKernel.WorkspaceRole.Editor
            : permissions.Count > 0 ? SharedKernel.WorkspaceRole.Viewer
            : null;
    }

    /// <summary>The permissions a role of the platform's role matrix holds: the reverse of <see cref="RoleOf"/>, for an API key made with a role.</summary>
    /// <param name="role">The role.</param>
    public static IReadOnlySet<string> Of(SharedKernel.WorkspaceRole role) => role switch
    {
        SharedKernel.WorkspaceRole.Owner => All.ToFrozenSet(StringComparer.Ordinal),
        SharedKernel.WorkspaceRole.Admin => new[] { KnowledgeRead, KnowledgeWrite, KnowledgeCreate, TemplatesPublish, SourcesManage }.ToFrozenSet(StringComparer.Ordinal),
        SharedKernel.WorkspaceRole.Editor => new[] { KnowledgeRead, KnowledgeCreate }.ToFrozenSet(StringComparer.Ordinal),
        _ => new[] { KnowledgeRead }.ToFrozenSet(StringComparer.Ordinal),
    };
}

/// <summary>The subjects of principals: owners and actors are recorded by the subject the caller's credential names.</summary>
public static class Subjects
{
    /// <summary>The longest subject Prism-RAG accepts and records.</summary>
    public const int MaximumLength = 200;

    /// <summary>Whether the text is a subject Prism-RAG accepts: 1 to 200 characters, none of them a control character.</summary>
    /// <param name="subject">The subject.</param>
    public static bool IsValid(string? subject) =>
        !string.IsNullOrWhiteSpace(subject) && subject.Length <= MaximumLength && !subject.Any(char.IsControl);
}

/// <summary>The wire names of <see cref="PrincipalKind"/>, as the claim <c>prism_principal_kind</c> and the API write them.</summary>
public static class PrincipalKinds
{
    /// <summary>The claim of a token that names its principal's kind; a token without it is a user's.</summary>
    public const string Claim = "prism_principal_kind";

    /// <summary>The wire name of a kind: <c>user</c>, <c>app</c>, <c>key</c>, <c>service</c> or <c>system</c>.</summary>
    /// <param name="kind">The kind.</param>
    public static string ToWireName(this PrincipalKind kind) => kind switch
    {
        PrincipalKind.App => "app",
        PrincipalKind.Key => "key",
        PrincipalKind.Service => "service",
        PrincipalKind.System => "system",
        _ => "user",
    };

    /// <summary>
    /// The kind a token's claim names. A token may name <c>user</c>, <c>app</c> or <c>service</c>; it may not make itself
    /// a key or the system, and an unknown or missing value is a user.
    /// </summary>
    /// <param name="text">The claim's value.</param>
    public static PrincipalKind FromTokenClaim(string? text) => text?.Trim().ToUpperInvariant() switch
    {
        "APP" => PrincipalKind.App,
        "SERVICE" => PrincipalKind.Service,
        _ => PrincipalKind.User,
    };

    /// <summary>The kind a wire name names, or null.</summary>
    /// <param name="text">A wire name.</param>
    public static PrincipalKind? Parse(string? text) => text switch
    {
        "user" => PrincipalKind.User,
        "app" => PrincipalKind.App,
        "key" => PrincipalKind.Key,
        "service" => PrincipalKind.Service,
        "system" => PrincipalKind.System,
        _ => null,
    };
}
