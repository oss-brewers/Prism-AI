using Prism.Studio.Canvas;
using Prism.Studio.Catalogue;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Workspaces.Lifecycle;

/// <summary>What a workspace's tables say a component must have (L06, section 5): a pure function of Studio's own data, so that it can be applied
/// again to a newer document of the component and tested by a table of policies.</summary>
public static class Desired
{
    /// <summary>The approval subjects of Prism-Agents, by Studio's risk class.</summary>
    public static IReadOnlyDictionary<string, string> RiskSubjects { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [Risks.ReadOnly] = "risk:read_only",
        [Risks.StateChanging] = "risk:state_changing",
        [Risks.Destructive] = "risk:destructive",
    };

    /// <summary>The group a rule assigns to when the policy names nobody: every member who may decide (T3.5).</summary>
    public const string DefaultAssignee = "group:studio-deciders";

    /// <summary>The fields of Prism-Agents' tenant settings that the policy decides (target <c>agents</c>): the tools allowed, the risk ceiling and
    /// the hosts of <c>http_fetch</c>; the sandbox's least isolation and widest limits; the ceiling of every run's limits; content capture. The
    /// least isolation is left unset where the policy does not raise it above the lowest, so that the deployment's applies; so is a ceiling with
    /// no limit. The sandbox profiles (T8.5) and the MCP servers (T8.3) join with their tables: every enabled server an administrator accepted,
    /// with its accepted hash, replaces the tenant's list; without the catalogue's reader the tenant's list is left as it is. The context binding
    /// (T10) joins with its table.</summary>
    public static AgentsProjection Agents(EffectivePolicy policy, SandboxCeiling? sandboxes = null, IReadOnlyList<AgentMcpServer>? mcpServers = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var ceiling = policy.LimitCeiling;

        // The sandbox ceiling is the profiles' (T8.5), within the policy's: the higher least isolation, and for each limit the lower, a null being
        // no limit at that level. Without a profile, the policy's alone.
        var isolation = sandboxes is null || Isolations.Rank(policy.MinimumIsolation) >= Isolations.Rank(sandboxes.MinimumIsolation) ? policy.MinimumIsolation : sandboxes.MinimumIsolation;
        var limits = sandboxes is null ? policy.WidestLimits : new SandboxLimitSettings
        {
            Processors = Lower(policy.WidestLimits.Processors, sandboxes.Processors),
            MemoryBytes = Lower(policy.WidestLimits.MemoryBytes, sandboxes.MemoryBytes),
            WallClock = Lower(policy.WidestLimits.WallClock, sandboxes.WallClock),
            OutputBytes = Lower(policy.WidestLimits.OutputBytes, sandboxes.OutputBytes),
        };
        return new AgentsProjection
        {
            AllowedTools = policy.AllowedTools,
            MaxRisk = policy.MaxRisk,
            HttpFetchHosts = policy.AllowedHosts,
            MinimumIsolation = Isolations.Rank(isolation) > 0 ? isolation : null,
            SandboxLimits = limits,
            LimitCeiling = ceiling is { MaxSteps: null, MaxTokens: null, MaxCost: null, MaxActiveTime: null, MaxDepth: null, MaxAgents: null } ? null : ceiling,
            CaptureContent = policy.CaptureContent,
            McpServers = mcpServers,
        };
    }

    private static T? Lower<T>(T? a, T? b)
        where T : struct, IComparable<T> => a is null ? b : b is null ? a : a.Value.CompareTo(b.Value) <= 0 ? a : b;

    /// <summary>The tenant's approval policy (target <c>agents-approvals</c>): a rule for each risk class whose calls the policy says wait for a
    /// person, assigned as the policy says or to the workspace's deciders, with its quorum and expiry. A class without a rule is left to the
    /// agent's own rules. A role the policy assigns, <c>role:&lt;role&gt;</c>, is the group its members carry, <c>group:role:&lt;role&gt;</c>, which
    /// Prism-Agents matches by the caller's role claims.</summary>
    public static AgentApprovalPolicy Approvals(EffectivePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return new AgentApprovalPolicy
        {
            Rules = [.. Risks.All
                .Select(risk => (Risk: risk, Rule: policy.Approvals.FirstOrDefault(r => string.Equals(r.Key, risk, StringComparison.OrdinalIgnoreCase)).Value))
                .Where(r => r.Rule is { Required: true })
                .Select(r => new AgentApprovalRule(RiskSubjects[r.Risk])
                {
                    Mode = "RequireApproval",
                    Assignees = r.Rule!.AssignTo.Count > 0 ? [.. r.Rule.AssignTo.Select(Kernel.WorkspaceRoles.ToComponentAssignee)] : [DefaultAssignee],
                    RequiredApprovers = r.Rule.RequireApprovers,
                    ExpiresAfter = r.Rule.ExpiresAfter,
                })],
        };
    }

    /// <summary>The component's document with the projected fields replaced and every other field kept as the component has it.</summary>
    public static AgentTenantSettings Merge(AgentTenantSettings current, AgentsProjection desired)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(desired);
        return current with
        {
            Tools = current.Tools with
            {
                Allowed = desired.AllowedTools,
                MaxRisk = desired.MaxRisk,
                HttpFetchHosts = desired.HttpFetchHosts,
                McpServers = desired.McpServers ?? current.Tools.McpServers,
            },
            Sandbox = current.Sandbox with
            {
                MinimumIsolation = desired.MinimumIsolation,
                Processors = desired.SandboxLimits.Processors,
                MemoryBytes = desired.SandboxLimits.MemoryBytes,
                WallClock = desired.SandboxLimits.WallClock,
                OutputBytes = desired.SandboxLimits.OutputBytes,
            },
            LimitCeiling = desired.LimitCeiling,
            CaptureContent = desired.CaptureContent,
            Retention = desired.Retention ?? current.Retention,
        };
    }

    /// <summary>The tenant's limits in a binding's Prism-RAG (target <c>context:&lt;binding&gt;</c>; L06, section 5). The policy has no limits of a
    /// context layer yet, so that none is set and Prism-RAG's deployment's apply; the target exists so that they are written where they belong.</summary>
    public static ContextLimits Context() => new();

    /// <summary>The runs and sessions Prism-Agents keeps, as long as the workspace keeps their links and sessions (T11.6); null for the
    /// component's own when the workspace keeps them until they are deleted.</summary>
    public static AgentRetention? Retention(RetentionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings is { RunsDays: null, SessionsDays: null }
            ? null
            : new AgentRetention(settings.RunsDays is { } runs ? TimeSpan.FromDays(runs) : null, settings.SessionsDays is { } sessions ? TimeSpan.FromDays(sessions) : null);
    }
}

/// <summary>The fields of Prism-Agents' tenant settings that Studio's policy decides.</summary>
public sealed record AgentsProjection
{
    /// <summary>The tools allowed by name; null for all.</summary>
    public IReadOnlyList<string>? AllowedTools { get; init; }

    /// <summary>The highest risk.</summary>
    public string MaxRisk { get; init; } = Risks.Destructive;

    /// <summary>The hosts of <c>http_fetch</c>; null for any public one.</summary>
    public IReadOnlyList<string>? HttpFetchHosts { get; init; }

    /// <summary>The least isolation; null for the deployment's.</summary>
    public string? MinimumIsolation { get; init; }

    /// <summary>The widest limits of a sandbox.</summary>
    public SandboxLimitSettings SandboxLimits { get; init; } = new();

    /// <summary>The ceiling of every run's limits; null for the deployment's.</summary>
    public LimitSettings? LimitCeiling { get; init; }

    /// <summary>Whether content is kept.</summary>
    public bool CaptureContent { get; init; }

    /// <summary>The tenant's MCP servers (T8.3); null to leave the tenant's list as it is.</summary>
    public IReadOnlyList<AgentMcpServer>? McpServers { get; init; }

    /// <summary>How long runs and sessions are kept (T11.6); null to leave the tenant's as it is.</summary>
    public AgentRetention? Retention { get; init; }
}

/// <summary>Projects a workspace's settings into the components (L06, section 5), target by target, and creates them in the first place (L06,
/// section 6): the gateway's document; Prism-Agents' tenant and then its projected fields, by an edit of the versioned document that keeps every
/// field Studio does not project; the tenant's approval policy, replaced; and Prism AI Workflow's gate overrides, which have nothing to carry until
/// flows are live (T7). Each read of what is desired is in its own transaction of Studio's tables.</summary>
public sealed class SettingsProjector(IAgentPlane agents, IModelPlane models, PostgreSqlPolicyStore policies, IEnumerable<ISandboxCeilingReader>? sandboxes = null,
    IEnumerable<IMcpServerProjectionReader>? mcpServers = null, Retention.RetentionStore? retention = null, IContextPlane? context = null)
    : IProvisioningApplier
{
    private readonly ComponentProvisioningApplier _creation = new(agents, models, context);

    /// <inheritdoc />
    public async ValueTask<int?> ApplyAsync(WorkspaceId workspace, string target, CancellationToken ct)
    {
        var by = WorkspaceSaga.SystemPrincipal(workspace, "provisioning");
        switch (target)
        {
            case ProvisioningTargets.Agents:
                {
                    await agents.EnsureTenantAsync(by, ct);
                    var ceiling = sandboxes?.FirstOrDefault() is { } reader ? await reader.ReadAsync(workspace, ct) : null;
                    var servers = mcpServers?.FirstOrDefault() is { } mcp ? await mcp.ReadAsync(workspace, ct) : null;
                    var desired = Desired.Agents(await policies.GetEffectiveAsync(workspace, ct), ceiling, servers) with
                    {
                        Retention = retention is null ? null : Desired.Retention(await retention.GetAsync(workspace, ct)),
                    };
                    var edited = await SettingsEdit.EditAsync(
                        async c => (Versioned<AgentTenantSettings>?)await agents.GetTenantSettingsAsync(by, c),
                        async (settings, version, c) => await agents.UpdateTenantSettingsAsync(by, settings, version, c),
                        current => Result.Success(Desired.Merge(current, desired)),
                        new AgentTenantSettings(),
                        ct);
                    return edited.IsSuccess ? edited.Value.Version : throw new PlaneException(edited.Error!);
                }

            case ProvisioningTargets.AgentsApprovals:
                await agents.EnsureTenantAsync(by, ct);
                await agents.UpdateApprovalPolicyAsync(by, Desired.Approvals(await policies.GetEffectiveAsync(workspace, ct)), ct);
                return (await agents.GetTenantSettingsAsync(by, ct)).Version;

            default:
                return await _creation.ApplyAsync(workspace, target, ct);
        }
    }
}
