using System.Collections.Frozen;
using Prism.Studio.Kernel;

namespace Prism.Studio.Workspaces;

/// <summary>What Studio asks of each component on behalf of a role (L08, section 3.3): one static table. A principal carries the union of its
/// role's permissions in every component, which never collide (Prism Gateway's start with <c>gateway.</c>, Prism AI Workflow's with
/// <c>prism.workflow.</c>, Prism-RAG's are its roles), and a plane gives each component only its own.</summary>
public static class PermissionMap
{
    /// <summary>The components by the name a plane uses.</summary>
    public const string Agents = "prism-agents", Gateway = "prism-gateway", Workflow = "prism-workflow", Rag = "prism-rag";

    private static readonly string[] AgentsViewer = ["runs.start", "runs.read", "runs.answer", "approvals.decide"];
    private static readonly string[] AgentsBuilder = [.. AgentsViewer, "runs.read_content", "runs.cancel"];
    private static readonly string[] AgentsAdmin = [.. AgentsBuilder, "runs.suspend", "sessions.continue_any", "settings.read", "settings.write", "policy.write", "data.delete", "audit.read", "audit.export", "audit.verify"];
    private static readonly string[] AgentsOwner = [.. AgentsAdmin, "tenants.export"];

    private static readonly string[] GatewayBuilder = ["gateway.usage.read"];
    private static readonly string[] GatewayAdmin = [.. GatewayBuilder, "gateway.settings.read", "gateway.settings.write", "gateway.connections.check"];
    private static readonly string[] GatewayOwner = [.. GatewayAdmin, "gateway.tenants.export"];

    // Prism AI Workflow authorises starting, reading and controlling in process by the tenant its caller passes; of its permissions, Studio
    // maps the two it checks on a principal.
    private static readonly string[] WorkflowAdmin = ["prism.workflow.approve", "prism.workflow.erase"];

    private static readonly FrozenDictionary<(WorkspaceRole, string), FrozenSet<string>> Table = new Dictionary<(WorkspaceRole, string), FrozenSet<string>>
    {
        [(WorkspaceRole.Viewer, Agents)] = Set(AgentsViewer),
        [(WorkspaceRole.Builder, Agents)] = Set(AgentsBuilder),
        [(WorkspaceRole.Admin, Agents)] = Set(AgentsAdmin),
        [(WorkspaceRole.Owner, Agents)] = Set(AgentsOwner),
        [(WorkspaceRole.Viewer, Gateway)] = Set([]),
        [(WorkspaceRole.Builder, Gateway)] = Set(GatewayBuilder),
        [(WorkspaceRole.Admin, Gateway)] = Set(GatewayAdmin),
        [(WorkspaceRole.Owner, Gateway)] = Set(GatewayOwner),
        [(WorkspaceRole.Viewer, Workflow)] = Set([]),
        [(WorkspaceRole.Builder, Workflow)] = Set([]),
        [(WorkspaceRole.Admin, Workflow)] = Set(WorkflowAdmin),
        [(WorkspaceRole.Owner, Workflow)] = Set(WorkflowAdmin),
        [(WorkspaceRole.Viewer, Rag)] = Set(["reader"]),
        [(WorkspaceRole.Builder, Rag)] = Set(["editor"]),
        [(WorkspaceRole.Admin, Rag)] = Set(["owner"]),
        [(WorkspaceRole.Owner, Rag)] = Set(["owner"]),
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, FrozenDictionary<string, FrozenSet<string>>> Systems = new Dictionary<string, FrozenDictionary<string, FrozenSet<string>>>
    {
        ["offboarding"] = new Dictionary<string, FrozenSet<string>>
        {
            [Agents] = Set(["tenants.manage", "data.delete"]),
            [Gateway] = Set(["gateway.tenants.delete"]),
            [Workflow] = Set(["prism.workflow.erase-tenant"]),
            [Rag] = Set(["owner"]),
        }.ToFrozenDictionary(),
        ["provisioning"] = new Dictionary<string, FrozenSet<string>>
        {
            [Agents] = Set(["tenants.manage", "settings.read", "settings.write", "policy.write"]),
            [Gateway] = Set(["gateway.settings.read", "gateway.settings.write"]),
            [Workflow] = Set([]),
            [Rag] = Set(["owner"]),
        }.ToFrozenDictionary(),
        ["scheduler"] = new Dictionary<string, FrozenSet<string>>
        {
            [Agents] = Set(["runs.start", "runs.read", "runs.cancel"]),
            [Gateway] = Set([]),
            [Workflow] = Set([]),
            [Rag] = Set([]),
        }.ToFrozenDictionary(),
        // The names a builder picks a model by (T8.1): the connections, routes and defaults of the gateway's settings, which only an
        // administrator may read whole. The catalogue's routes answer the names alone, never a connection's endpoint or secret.
        ["catalogue"] = new Dictionary<string, FrozenSet<string>>
        {
            [Agents] = Set([]),
            [Gateway] = Set(["gateway.settings.read"]),
            [Workflow] = Set([]),
            [Rag] = Set([]),
        }.ToFrozenDictionary(),
        // The deployment's operator reading usage across workspaces (T11.3): Prism Gateway's sum across tenants, which it audits.
        ["operator"] = new Dictionary<string, FrozenSet<string>>
        {
            [Agents] = Set([]),
            [Gateway] = Set(["gateway.usage.read_all_tenants"]),
            [Workflow] = Set([]),
            [Rag] = Set([]),
        }.ToFrozenDictionary(),
        ["retention"] = new Dictionary<string, FrozenSet<string>>
        {
            [Agents] = Set(["data.delete"]),
            [Gateway] = Set([]),
            [Workflow] = Set(["prism.workflow.erase"]),
            [Rag] = Set([]),
        }.ToFrozenDictionary(),
        // The cases of an evaluation (T11.5): runs started, read with their content and cancelled for the person who started the evaluation, whose
        // subject the runs carry, and no more than that.
        ["evaluation"] = new Dictionary<string, FrozenSet<string>>
        {
            [Agents] = Set(["runs.start", "runs.read", "runs.read_content", "runs.cancel"]),
            [Gateway] = Set([]),
            [Workflow] = Set([]),
            [Rag] = Set([]),
        }.ToFrozenDictionary(),
    }.ToFrozenDictionary();

    /// <summary>The components.</summary>
    public static IReadOnlyList<string> Components { get; } = [Agents, Gateway, Workflow, Rag];

    /// <summary>A role's permissions in one component.</summary>
    public static IReadOnlySet<string> For(WorkspaceRole role, string component) =>
        Table.TryGetValue((role, component), out var set) ? set : throw new ArgumentException($"'{component}' is not a component of the suite.", nameof(component));

    /// <summary>A role's permissions in every component, as one set.</summary>
    public static IReadOnlySet<string> For(WorkspaceRole role) => Components.SelectMany(c => For(role, c)).ToFrozenSet(StringComparer.Ordinal);

    /// <summary>An app's permissions in one component: the least that running needs (L07, section 8).</summary>
    public static IReadOnlySet<string> ForApp(string component) => component switch
    {
        // The content of the runs it starts, which an API app returns to its caller (T3.6).
        Agents => Set(["runs.start", "runs.read", "runs.read_content", "runs.answer"]),
        Rag => Set(["reader"]),
        Gateway or Workflow => Set([]),
        _ => throw new ArgumentException($"'{component}' is not a component of the suite.", nameof(component)),
    };

    /// <summary>A system call's permissions in one component, by its reason: <c>provisioning</c>, <c>offboarding</c>, <c>scheduler</c>, <c>retention</c>,
    /// <c>catalogue</c>, <c>operator</c>, <c>evaluation</c>.</summary>
    public static IReadOnlySet<string> ForSystem(string reason, string component) =>
        Systems.TryGetValue(reason, out var byComponent) && byComponent.TryGetValue(component, out var set)
            ? set
            : throw new ArgumentException($"There is no system reason '{reason}' for '{component}'.", nameof(reason));

    /// <summary>The system reasons.</summary>
    public static IReadOnlyCollection<string> SystemReasons => Systems.Keys;

    private static FrozenSet<string> Set(string[] values) => values.ToFrozenSet(StringComparer.Ordinal);
}
