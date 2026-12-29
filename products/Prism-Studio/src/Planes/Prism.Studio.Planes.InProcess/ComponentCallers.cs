using System.Collections.Frozen;
using System.Reflection;
using System.Security.Claims;

namespace Prism.Studio.Planes.InProcess;

/// <summary>The caller a component is given for a principal (L06, section 2.1): the workspace as <c>tenant_id</c>, the subject, its kind, its
/// groups (also as roles, which Prism AI Workflow checks an assignee <c>group:</c> by), and only the permissions that belong to that component.</summary>
public static class ComponentCallers
{
    /// <summary>The claim of the tenant.</summary>
    public const string TenantClaim = "tenant_id";

    /// <summary>The claim of a permission, as Studio's authorisers read it.</summary>
    public const string PermissionClaim = "prism_permission";

    /// <summary>The claim of the principal's kind.</summary>
    public const string KindClaim = "prism_principal_kind";

    /// <summary>The claim of a group, which is also the role claim of the identity.</summary>
    public const string GroupsClaim = "groups";

    /// <summary>The group of the principals that may decide approvals in a workspace (the runtime's <c>AgentPlanBuilderV1.DecidersGroup</c>).</summary>
    public const string DecidersGroup = "studio-deciders";

    /// <summary>The claim of a group as Prism-Agents reads it.</summary>
    public const string AgentsRoleClaim = "role";

    /// <summary>The authentication type of every caller Studio makes.</summary>
    public const string AuthenticationType = "prism-studio";

    /// <summary>The caller for a component.</summary>
    public static ClaimsPrincipal For(Principal principal, string component)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var own = ComponentPermissions.Of(component);
        var permissions = principal.Permissions.Where(own.Contains).ToList();
        var claims = new List<Claim>
        {
            new(TenantClaim, principal.Workspace.Value),
            new("sub", principal.Subject),
            new(KindClaim, principal.Kind.ToString().ToLowerInvariant()),
        };
        claims.AddRange(principal.Groups.Select(g => new Claim(GroupsClaim, g)));

        // Prism-Agents reads a decider's groups from claims of the literal type "role" (its ApprovalQueue.Groups), not from the identity's role
        // claim type, which Prism AI Workflow's IsInRole reads.
        claims.AddRange(principal.Groups.Select(g => new Claim(AgentsRoleClaim, g)));

        // Whoever may decide approvals in the workspace is one of the deciders of a tool marked "always", which the runtime assigns to this group.
        if (component == ComponentPermissions.Agents && principal.Permissions.Contains("approvals.decide"))
        {
            claims.Add(new Claim(GroupsClaim, DecidersGroup));
            claims.Add(new Claim(AgentsRoleClaim, DecidersGroup));
        }
        claims.AddRange(permissions.Select(p => new Claim(PermissionClaim, p)));
        if (component == ComponentPermissions.Workflow)
        {
            // Prism AI Workflow reads a permission from a "permission" claim (its HoldsPermission).
            claims.AddRange(permissions.Select(p => new Claim("permission", p)));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, AuthenticationType, "sub", GroupsClaim));
    }
}

/// <summary>Each component's own permissions, read from its constants where it has them (L08, section 3.3).</summary>
public static class ComponentPermissions
{
    /// <summary>The components.</summary>
    public const string Agents = "prism-agents", Gateway = "prism-gateway", Workflow = "prism-workflow", Rag = "prism-rag";

    private static readonly FrozenDictionary<string, FrozenSet<string>> All = new Dictionary<string, FrozenSet<string>>
    {
        [Agents] = typeof(Prism.Agents.Security.Permissions).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).ToFrozenSet(StringComparer.Ordinal),
        [Gateway] = Prism.Gateway.Management.GatewayPermissions.All.ToFrozenSet(StringComparer.Ordinal),
        // Prism AI Workflow has no constants of its permissions: they are its options' defaults (ApprovalOptions.ApproverPermission,
        // WorkflowApiOptions.ErasePermission and .TenantErasePermission).
        [Workflow] = new[] { "prism.workflow.approve", "prism.workflow.erase", "prism.workflow.erase-tenant" }.ToFrozenSet(StringComparer.Ordinal),
        // Prism-RAG's tenant-wide permissions (its RagPermissions; its design, L09, section 3), in the suite's form rag.<resource>.<action>.
        [Rag] = new[] { "rag.knowledge.read", "rag.knowledge.write", "rag.knowledge.create", "rag.templates.publish", "rag.sources.manage", "rag.admin.manage" }
            .ToFrozenSet(StringComparer.Ordinal),
    }.ToFrozenDictionary();

    /// <summary>A component's permissions.</summary>
    public static IReadOnlySet<string> Of(string component) =>
        All.TryGetValue(component, out var set) ? set : throw new ArgumentException($"'{component}' is not a component of the suite.", nameof(component));
}
