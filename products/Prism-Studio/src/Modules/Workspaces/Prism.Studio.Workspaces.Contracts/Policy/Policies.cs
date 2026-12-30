using Prism.Studio.Canvas;

namespace Prism.Studio.Workspaces.Policy;

/// <summary>The deployment's policy (L08, section 4.1): <c>Prism:Studio:Policy</c>, validated at start-up. Every workspace's policy can only
/// narrow it. A null list means "no narrowing at this level"; an empty list means "nothing".</summary>
public sealed record DeploymentPolicy
{
    /// <summary>The section.</summary>
    public const string Section = "Prism:Studio:Policy";

    /// <summary>The models and connections.</summary>
    public ModelPolicy Models { get; init; } = new();

    /// <summary>The tools.</summary>
    public ToolPolicyRules Tools { get; init; } = new();

    /// <summary>Sandboxes.</summary>
    public SandboxPolicyRules Sandbox { get; init; } = new();

    /// <summary>The ceiling of every run's limits.</summary>
    public LimitSettings LimitCeiling { get; init; } = new();

    /// <summary>The approvals no workspace can lift.</summary>
    public ApprovalRules Approvals { get; init; } = new();

    /// <summary>Context layers.</summary>
    public ContextPolicy Context { get; init; } = new();

    /// <summary>Whether a workspace may keep the content of runs.</summary>
    public bool AllowContentCapture { get; init; }

    /// <summary>Whether an app may be open to anyone.</summary>
    public bool AllowAnonymousApps { get; init; } = true;

    /// <summary>Whether a webhook may be unsigned.</summary>
    public bool AllowUnsignedWebhooks { get; init; }

    /// <summary>What every workspace asks of the people who use it: a rule set here holds in every workspace, and none can lift it.</summary>
    public AccessRules Access { get; init; } = new();
}

/// <summary>A workspace's policy (L08, section 4.1), stored in <c>workspace_policies</c>.</summary>
public sealed record WorkspacePolicy
{
    /// <summary>The models and connections.</summary>
    public ModelPolicy Models { get; init; } = new();

    /// <summary>The tools.</summary>
    public ToolPolicyRules Tools { get; init; } = new();

    /// <summary>Sandboxes.</summary>
    public SandboxPolicyRules Sandbox { get; init; } = new();

    /// <summary>The ceiling of every run's limits.</summary>
    public LimitSettings LimitCeiling { get; init; } = new();

    /// <summary>Approval by risk.</summary>
    public ApprovalRules Approvals { get; init; } = new();

    /// <summary>Context layers.</summary>
    public ContextPolicy Context { get; init; } = new();

    /// <summary>How a design goes live.</summary>
    public PublishingRules Publishing { get; init; } = new();

    /// <summary>Whether the content of runs is kept.</summary>
    public bool CaptureContent { get; init; }

    /// <summary>Whether a builder's tests obey the policy.</summary>
    public bool TestsObeyPolicy { get; init; } = true;

    /// <summary>Whether a builder may decide the approvals of their own tests.</summary>
    public bool BuildersMayDecideOwnTests { get; init; } = true;

    /// <summary>What the workspace asks of the people who use it. A policy stored without it asks nothing.</summary>
    public AccessRules Access { get; init; } = new();
}

/// <summary>What a workspace asks of the people who use it, beyond their membership. A rule is false where a level does not ask it; it holds
/// when the deployment or the workspace asks it, so a workspace can add a rule and never lift the deployment's.</summary>
public sealed record AccessRules
{
    /// <summary>Whether a person reaches the workspace only in a session opened with a second factor (an authenticator app's code, a passkey
    /// or a recovery code). Keys and embed tokens are not people and are not asked.</summary>
    public bool RequireSecondFactor { get; init; }
}

/// <summary>The models and connections permitted.</summary>
public sealed record ModelPolicy
{
    /// <summary>The connections, by name; null for every one.</summary>
    public IReadOnlyList<string>? PermittedConnections { get; init; }

    /// <summary>The models, <c>connection/model</c> or <c>connection/*</c>; null for every one.</summary>
    public IReadOnlyList<string>? PermittedModels { get; init; }
}

/// <summary>The tools permitted.</summary>
public sealed record ToolPolicyRules
{
    /// <summary>The highest risk: <c>ReadOnly</c>, <c>StateChanging</c> or <c>Destructive</c>; null for no narrowing.</summary>
    public string? MaxRisk { get; init; }

    /// <summary>The tools, by the name the model calls; null for every one.</summary>
    public IReadOnlyList<string>? AllowedTools { get; init; }

    /// <summary>The hosts a tool may reach, exact or <c>*.domain</c>; null for any public one.</summary>
    public IReadOnlyList<string>? AllowedHosts { get; init; }

    /// <summary>The hosts of MCP servers; null for any.</summary>
    public IReadOnlyList<string>? McpHosts { get; init; }
}

/// <summary>Sandboxes.</summary>
public sealed record SandboxPolicyRules
{
    /// <summary>The least isolation: <c>SharedKernel</c>, <c>UserSpaceKernel</c> or <c>VirtualMachine</c>; null for no narrowing.</summary>
    public string? MinimumIsolation { get; init; }

    /// <summary>The widest limits of one sandbox.</summary>
    public SandboxLimitSettings WidestLimits { get; init; } = new();

    /// <summary>Whether sandboxes may be used; null for no narrowing.</summary>
    public bool? Allowed { get; init; }
}

/// <summary>The limits of one sandbox; a null is "no limit at this level".</summary>
public sealed record SandboxLimitSettings
{
    /// <summary>Processors.</summary>
    public double? Processors { get; init; }

    /// <summary>Memory, in bytes.</summary>
    public long? MemoryBytes { get; init; }

    /// <summary>Wall-clock time of one execution.</summary>
    public TimeSpan? WallClock { get; init; }

    /// <summary>Output, in bytes.</summary>
    public long? OutputBytes { get; init; }
}

/// <summary>Approval by risk class.</summary>
public sealed record ApprovalRules
{
    /// <summary>The rules, by risk: <c>ReadOnly</c>, <c>StateChanging</c>, <c>Destructive</c>. A risk without a rule needs no approval at this
    /// level.</summary>
    public IReadOnlyDictionary<string, ApprovalRule> ByRisk { get; init; } = new Dictionary<string, ApprovalRule>();
}

/// <summary>The approval of the calls of one risk class.</summary>
/// <param name="Required">Whether a call waits for a person.</param>
public sealed record ApprovalRule(bool Required)
{
    /// <summary>Who may decide: <c>user:&lt;id&gt;</c>, <c>group:&lt;name&gt;</c> or <c>role:&lt;role&gt;</c>. Empty for the workspace's deciders.</summary>
    public IReadOnlyList<string> AssignTo { get; init; } = [];

    /// <summary>How many must approve.</summary>
    public int RequireApprovers { get; init; } = 1;

    /// <summary>When an undecided request expires.</summary>
    public TimeSpan ExpiresAfter { get; init; } = TimeSpan.FromHours(24);

    /// <summary>What an expiry means: <c>reject</c> or <c>approve</c>.</summary>
    public string OnExpiry { get; init; } = "reject";
}

/// <summary>Context layers.</summary>
public sealed record ContextPolicy
{
    /// <summary>Whether context layers may be used; null for no narrowing.</summary>
    public bool? Allowed { get; init; }

    /// <summary>The bindings; null for every one.</summary>
    public IReadOnlyList<string>? AllowedBindings { get; init; }
}

/// <summary>How a design goes live.</summary>
public sealed record PublishingRules
{
    /// <summary>Whether publishing a design (T6.6) and setting a version live (T9) need a second person.</summary>
    public bool SecondApprover { get; init; }

    /// <summary>Who may be that person.</summary>
    public IReadOnlyList<string> Approvers { get; init; } = [];
}

/// <summary>The policy in force in a workspace: the deployment's and the workspace's combined (L08, section 4.2). No value is left to a level:
/// a list is null only where neither level narrows it, which means "every one".</summary>
/// <param name="Version">The workspace policy's version; 0 for a workspace that has never saved one.</param>
public sealed record EffectivePolicy(int Version)
{
    /// <summary>The connections; null for every one.</summary>
    public IReadOnlyList<string>? PermittedConnections { get; init; }

    /// <summary>The models; null for every one.</summary>
    public IReadOnlyList<string>? PermittedModels { get; init; }

    /// <summary>The highest tool risk.</summary>
    public string MaxRisk { get; init; } = Risks.Destructive;

    /// <summary>The tools; null for every one.</summary>
    public IReadOnlyList<string>? AllowedTools { get; init; }

    /// <summary>The hosts; null for any public one.</summary>
    public IReadOnlyList<string>? AllowedHosts { get; init; }

    /// <summary>The hosts of MCP servers; null for any.</summary>
    public IReadOnlyList<string>? McpHosts { get; init; }

    /// <summary>Whether sandboxes may be used.</summary>
    public bool SandboxAllowed { get; init; } = true;

    /// <summary>The least isolation.</summary>
    public string MinimumIsolation { get; init; } = Isolations.SharedKernel;

    /// <summary>The widest limits of one sandbox.</summary>
    public SandboxLimitSettings WidestLimits { get; init; } = new();

    /// <summary>The ceiling of every run's limits.</summary>
    public LimitSettings LimitCeiling { get; init; } = new();

    /// <summary>Approval by risk.</summary>
    public IReadOnlyDictionary<string, ApprovalRule> Approvals { get; init; } = new Dictionary<string, ApprovalRule>();

    /// <summary>Whether context layers may be used.</summary>
    public bool ContextAllowed { get; init; } = true;

    /// <summary>The bindings; null for every one.</summary>
    public IReadOnlyList<string>? AllowedBindings { get; init; }

    /// <summary>How a design goes live.</summary>
    public PublishingRules Publishing { get; init; } = new();

    /// <summary>Whether the content of runs is kept.</summary>
    public bool CaptureContent { get; init; }

    /// <summary>Whether an app may be open to anyone.</summary>
    public bool AllowAnonymousApps { get; init; } = true;

    /// <summary>Whether a webhook may be unsigned.</summary>
    public bool AllowUnsignedWebhooks { get; init; }

    /// <summary>Whether a builder's tests obey the policy.</summary>
    public bool TestsObeyPolicy { get; init; } = true;

    /// <summary>Whether a builder may decide the approvals of their own tests.</summary>
    public bool BuildersMayDecideOwnTests { get; init; } = true;

    /// <summary>Whether a person reaches the workspace only in a session opened with a second factor: the deployment asks it, or the workspace
    /// does. In the deployment's bounds it is true where the deployment asks it of every workspace, which none can lift.</summary>
    public bool RequireSecondFactor { get; init; }
}

/// <summary>The tool risk classes, lowest first.</summary>
public static class Risks
{
    /// <summary>Reads only.</summary>
    public const string ReadOnly = "ReadOnly";

    /// <summary>Changes state that can be changed back.</summary>
    public const string StateChanging = "StateChanging";

    /// <summary>Changes state for good.</summary>
    public const string Destructive = "Destructive";

    /// <summary>The classes, lowest first.</summary>
    public static IReadOnlyList<string> All { get; } = [ReadOnly, StateChanging, Destructive];

    /// <summary>The rank of a class; -1 when it is none.</summary>
    public static int Rank(string? risk) => risk is null ? -1 : All.ToList().FindIndex(r => string.Equals(r, risk, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The sandbox isolation levels, weakest first.</summary>
public static class Isolations
{
    /// <summary>A container on the host's kernel.</summary>
    public const string SharedKernel = "SharedKernel";

    /// <summary>A kernel in user space.</summary>
    public const string UserSpaceKernel = "UserSpaceKernel";

    /// <summary>A virtual machine.</summary>
    public const string VirtualMachine = "VirtualMachine";

    /// <summary>The levels, weakest first.</summary>
    public static IReadOnlyList<string> All { get; } = [SharedKernel, UserSpaceKernel, VirtualMachine];

    /// <summary>The rank of a level; -1 when it is none.</summary>
    public static int Rank(string? isolation) => isolation is null ? -1 : All.ToList().FindIndex(r => string.Equals(r, isolation, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Reads the policy in force in the ambient workspace.</summary>
public interface IPolicyReader
{
    /// <summary>The workspace's own policy and its version; the default policy at version 0 when it has never saved one.</summary>
    ValueTask<(WorkspacePolicy Policy, int Version)> GetWorkspacePolicyAsync(CancellationToken ct);

    /// <summary>The policy in force: the deployment's and the workspace's combined.</summary>
    ValueTask<EffectivePolicy> GetEffectiveAsync(CancellationToken ct);
}
