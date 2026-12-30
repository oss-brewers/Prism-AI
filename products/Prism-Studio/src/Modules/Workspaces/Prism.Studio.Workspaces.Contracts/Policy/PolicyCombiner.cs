using Prism.Studio.Canvas;

namespace Prism.Studio.Workspaces.Policy;

/// <summary>Combines the deployment's policy and a workspace's into the policy in force (L08, section 4.2). <see cref="Combine"/> is total and
/// monotone: no value of a workspace's policy makes the result wider than the deployment's. <see cref="Exceeds"/> names each rule where a
/// workspace's policy is wider than the deployment's, which is why it is refused.</summary>
public static class PolicyCombiner
{
    /// <summary>The policy in force.</summary>
    public static EffectivePolicy Combine(DeploymentPolicy deployment, WorkspacePolicy workspace, int version)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        ArgumentNullException.ThrowIfNull(workspace);
        return new EffectivePolicy(version)
        {
            PermittedConnections = Intersect(deployment.Models.PermittedConnections, workspace.Models.PermittedConnections),
            PermittedModels = Intersect(deployment.Models.PermittedModels, workspace.Models.PermittedModels),
            MaxRisk = Lower(deployment.Tools.MaxRisk, workspace.Tools.MaxRisk, Risks.All) ?? Risks.Destructive,
            AllowedTools = Intersect(deployment.Tools.AllowedTools, workspace.Tools.AllowedTools),
            AllowedHosts = Intersect(deployment.Tools.AllowedHosts, workspace.Tools.AllowedHosts),
            McpHosts = Intersect(deployment.Tools.McpHosts, workspace.Tools.McpHosts),
            SandboxAllowed = (deployment.Sandbox.Allowed ?? true) && (workspace.Sandbox.Allowed ?? true),
            MinimumIsolation = Higher(deployment.Sandbox.MinimumIsolation, workspace.Sandbox.MinimumIsolation, Isolations.All) ?? Isolations.SharedKernel,
            WidestLimits = Lower(deployment.Sandbox.WidestLimits, workspace.Sandbox.WidestLimits),
            LimitCeiling = Lower(deployment.LimitCeiling, workspace.LimitCeiling),
            Approvals = CombineApprovals(deployment.Approvals, workspace.Approvals),
            ContextAllowed = (deployment.Context.Allowed ?? true) && (workspace.Context.Allowed ?? true),
            AllowedBindings = Intersect(deployment.Context.AllowedBindings, workspace.Context.AllowedBindings),
            Publishing = workspace.Publishing,
            CaptureContent = deployment.AllowContentCapture && workspace.CaptureContent,
            AllowAnonymousApps = deployment.AllowAnonymousApps,
            AllowUnsignedWebhooks = deployment.AllowUnsignedWebhooks,
            TestsObeyPolicy = workspace.TestsObeyPolicy,
            BuildersMayDecideOwnTests = workspace.BuildersMayDecideOwnTests,

            // A rule that asks more of a person holds when either level asks it: a workspace adds to the deployment's and cannot lift it, so a
            // workspace's policy that does not ask it is no excess (it is the stored form of every policy saved before the rule existed).
            RequireSecondFactor = deployment.Access.RequireSecondFactor || workspace.Access.RequireSecondFactor,
        };
    }

    /// <summary>Each rule where the workspace's policy is wider than the deployment's: the rule's name, what the deployment allows, and what the
    /// workspace asked. Empty when the workspace's policy fits.</summary>
    public static IReadOnlyList<PolicyExcess> Exceeds(DeploymentPolicy deployment, WorkspacePolicy workspace)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        ArgumentNullException.ThrowIfNull(workspace);
        var excess = new List<PolicyExcess>();
        void List(string rule, IReadOnlyList<string>? allowed, IReadOnlyList<string>? asked)
        {
            if (allowed is not null && asked is not null && asked.Where(a => !Patterns.Allows(allowed, a)).ToList() is { Count: > 0 } wider)
            {
                excess.Add(new PolicyExcess(rule, string.Join(", ", allowed), string.Join(", ", wider)));
            }
        }

        void Flag(string rule, bool? allowed, bool asked)
        {
            if (allowed == false && asked)
            {
                excess.Add(new PolicyExcess(rule, "false", "true"));
            }
        }

        void Ceiling<T>(string rule, T? allowed, T? asked)
            where T : struct, IComparable<T>
        {
            if (allowed is { } a && asked is { } q && q.CompareTo(a) > 0)
            {
                excess.Add(new PolicyExcess(rule, Format(a), Format(q)));
            }
        }

        List("models.permittedConnections", deployment.Models.PermittedConnections, workspace.Models.PermittedConnections);
        List("models.permittedModels", deployment.Models.PermittedModels, workspace.Models.PermittedModels);
        if (Risks.Rank(deployment.Tools.MaxRisk) is var allowedRisk and >= 0 && Risks.Rank(workspace.Tools.MaxRisk) > allowedRisk)
        {
            excess.Add(new PolicyExcess("tools.maxRisk", deployment.Tools.MaxRisk!, workspace.Tools.MaxRisk!));
        }

        List("tools.allowedTools", deployment.Tools.AllowedTools, workspace.Tools.AllowedTools);
        List("tools.allowedHosts", deployment.Tools.AllowedHosts, workspace.Tools.AllowedHosts);
        List("tools.mcpHosts", deployment.Tools.McpHosts, workspace.Tools.McpHosts);
        Flag("sandbox.allowed", deployment.Sandbox.Allowed, workspace.Sandbox.Allowed == true);
        if (Isolations.Rank(workspace.Sandbox.MinimumIsolation) is var askedIsolation and >= 0 && askedIsolation < Isolations.Rank(deployment.Sandbox.MinimumIsolation))
        {
            excess.Add(new PolicyExcess("sandbox.minimumIsolation", deployment.Sandbox.MinimumIsolation!, workspace.Sandbox.MinimumIsolation!));
        }

        Ceiling("sandbox.widestLimits.processors", deployment.Sandbox.WidestLimits.Processors, workspace.Sandbox.WidestLimits.Processors);
        Ceiling("sandbox.widestLimits.memoryBytes", deployment.Sandbox.WidestLimits.MemoryBytes, workspace.Sandbox.WidestLimits.MemoryBytes);
        Ceiling("sandbox.widestLimits.wallClock", deployment.Sandbox.WidestLimits.WallClock, workspace.Sandbox.WidestLimits.WallClock);
        Ceiling("sandbox.widestLimits.outputBytes", deployment.Sandbox.WidestLimits.OutputBytes, workspace.Sandbox.WidestLimits.OutputBytes);
        Ceiling("limitCeiling.maxSteps", deployment.LimitCeiling.MaxSteps, workspace.LimitCeiling.MaxSteps);
        Ceiling("limitCeiling.maxTokens", deployment.LimitCeiling.MaxTokens, workspace.LimitCeiling.MaxTokens);
        Ceiling("limitCeiling.maxCost", deployment.LimitCeiling.MaxCost, workspace.LimitCeiling.MaxCost);
        Ceiling("limitCeiling.maxActiveTime", deployment.LimitCeiling.MaxActiveTime, workspace.LimitCeiling.MaxActiveTime);
        Ceiling("limitCeiling.maxDepth", deployment.LimitCeiling.MaxDepth, workspace.LimitCeiling.MaxDepth);
        Ceiling("limitCeiling.maxAgents", deployment.LimitCeiling.MaxAgents, workspace.LimitCeiling.MaxAgents);
        foreach (var (risk, floor) in deployment.Approvals.ByRisk)
        {
            if (Find(workspace.Approvals.ByRisk, risk) is not { } rule)
            {
                continue;
            }

            if (floor.Required && !rule.Required)
            {
                excess.Add(new PolicyExcess($"approvals.{risk}.required", "true", "false"));
            }

            if (rule.RequireApprovers < floor.RequireApprovers)
            {
                excess.Add(new PolicyExcess($"approvals.{risk}.requireApprovers", Format(floor.RequireApprovers), Format(rule.RequireApprovers)));
            }

            if (rule.ExpiresAfter > floor.ExpiresAfter)
            {
                excess.Add(new PolicyExcess($"approvals.{risk}.expiresAfter", Format(floor.ExpiresAfter), Format(rule.ExpiresAfter)));
            }
        }

        Flag("context.allowed", deployment.Context.Allowed, workspace.Context.Allowed == true);
        List("context.allowedBindings", deployment.Context.AllowedBindings, workspace.Context.AllowedBindings);
        Flag("captureContent", deployment.AllowContentCapture, workspace.CaptureContent);
        return excess;
    }

    private static string Format<T>(T value)
        where T : struct => value switch
        {
            TimeSpan span => System.Xml.XmlConvert.ToString(span),
            IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };

    private static ApprovalRule? Find(IReadOnlyDictionary<string, ApprovalRule> rules, string risk) =>
        rules.FirstOrDefault(r => string.Equals(r.Key, risk, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>Two lists combined: null ∩ x = x; otherwise what each allows that the other allows too.</summary>
    internal static IReadOnlyList<string>? Intersect(IReadOnlyList<string>? a, IReadOnlyList<string>? b) =>
        a is null ? b : b is null ? a
            : a.Where(x => Patterns.Allows(b, x)).Concat(b.Where(y => Patterns.Allows(a, y))).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    private static string? Lower(string? a, string? b, IReadOnlyList<string> order)
    {
        var ranks = new[] { a, b }.Where(v => v is not null).Select(v => order.ToList().FindIndex(o => string.Equals(o, v, StringComparison.OrdinalIgnoreCase))).Where(r => r >= 0).ToList();
        return ranks.Count == 0 ? null : order[ranks.Min()];
    }

    private static string? Higher(string? a, string? b, IReadOnlyList<string> order)
    {
        var ranks = new[] { a, b }.Where(v => v is not null).Select(v => order.ToList().FindIndex(o => string.Equals(o, v, StringComparison.OrdinalIgnoreCase))).Where(r => r >= 0).ToList();
        return ranks.Count == 0 ? null : order[ranks.Max()];
    }

    private static T? Min<T>(T? a, T? b)
        where T : struct, IComparable<T> => a is null ? b : b is null ? a : a.Value.CompareTo(b.Value) <= 0 ? a : b;

    private static SandboxLimitSettings Lower(SandboxLimitSettings a, SandboxLimitSettings b) => new()
    {
        Processors = Min(a.Processors, b.Processors),
        MemoryBytes = Min(a.MemoryBytes, b.MemoryBytes),
        WallClock = Min(a.WallClock, b.WallClock),
        OutputBytes = Min(a.OutputBytes, b.OutputBytes),
    };

    private static LimitSettings Lower(LimitSettings a, LimitSettings b) => new()
    {
        MaxSteps = Min(a.MaxSteps, b.MaxSteps),
        MaxTokens = Min(a.MaxTokens, b.MaxTokens),
        MaxCost = Min(a.MaxCost, b.MaxCost),
        MaxActiveTime = Min(a.MaxActiveTime, b.MaxActiveTime),
        MaxDepth = Min(a.MaxDepth, b.MaxDepth),
        MaxAgents = Min(a.MaxAgents, b.MaxAgents),
    };

    private static Dictionary<string, ApprovalRule> CombineApprovals(ApprovalRules floors, ApprovalRules rules)
    {
        var combined = new Dictionary<string, ApprovalRule>(StringComparer.Ordinal);
        foreach (var risk in Risks.All)
        {
            var floor = Find(floors.ByRisk, risk);
            var rule = Find(rules.ByRisk, risk);
            if ((floor, rule) is (null, null))
            {
                continue;
            }

            if (floor is null || rule is null)
            {
                combined[risk] = (floor ?? rule)!;
                continue;
            }

            combined[risk] = new ApprovalRule(floor.Required || rule.Required)
            {
                AssignTo = rule.AssignTo.Count > 0 ? rule.AssignTo : floor.AssignTo,
                RequireApprovers = Math.Max(floor.RequireApprovers, rule.RequireApprovers),
                ExpiresAfter = floor.ExpiresAfter <= rule.ExpiresAfter ? floor.ExpiresAfter : rule.ExpiresAfter,
                OnExpiry = floor.OnExpiry == "reject" || rule.OnExpiry == "reject" ? "reject" : rule.OnExpiry,
            };
        }

        return combined;
    }
}

/// <summary>A rule where a workspace's policy is wider than the deployment's.</summary>
/// <param name="Rule">The rule, such as <c>tools.maxRisk</c>.</param>
/// <param name="Allowed">What the deployment allows.</param>
/// <param name="Asked">What the workspace asked, beyond it.</param>
public sealed record PolicyExcess(string Rule, string Allowed, string Asked);

/// <summary>The entries of a policy's lists: exact, <c>prefix/*</c> (a connection's models), or <c>*.domain</c> (a domain's hosts).</summary>
public static class Patterns
{
    /// <summary>Whether a list allows an entry, which may itself be a pattern: it does when an item equals it or covers every value it covers.</summary>
    public static bool Allows(IReadOnlyList<string>? list, string entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return list is null || list.Any(item => Covers(item, entry));
    }

    private static bool Covers(string item, string entry)
    {
        if (string.Equals(item, entry, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (item.EndsWith("/*", StringComparison.Ordinal))
        {
            return entry.StartsWith(item[..^1], StringComparison.OrdinalIgnoreCase);
        }

        return item.StartsWith("*.", StringComparison.Ordinal) && entry.EndsWith(item[1..], StringComparison.OrdinalIgnoreCase);
    }
}
