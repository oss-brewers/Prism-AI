using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Plans;

namespace Prism.Studio.Workspaces.Policy;

/// <summary>Checks a plan against the policy in force (L08, section 4.3): one small function for each rule, each returning findings with the
/// rule's own name and values in the arguments, so that a message can say "the workspace allows tools up to StateChanging; this tool is
/// Destructive". Used on a hand-published plan by the development command (T4.4), and from T5.5 as validation pass 6.</summary>
public static partial class PolicyCheck
{
    /// <summary>The codes of the findings, one for each rule.</summary>
    public const string ModelNotPermitted = "policy.model.not_permitted",
        ConnectionNotPermitted = "policy.model.connection_not_permitted",
        ToolRiskExceeds = "policy.tool.risk_exceeds",
        ToolNotAllowed = "policy.tool.not_allowed",
        ToolHostNotAllowed = "policy.tool.host_not_allowed",
        SandboxNotAllowed = "policy.sandbox.not_allowed",
        SandboxIsolationBelow = "policy.sandbox.isolation_below",
        SandboxLimitExceeds = "policy.sandbox.limit_exceeds",
        LimitExceedsCeiling = "policy.limits.exceed_ceiling",
        ContextNotAllowed = "policy.context.not_allowed",
        ContextBindingNotAllowed = "policy.context.binding_not_allowed",
        McpHostNotAllowed = "policy.mcp.host_not_allowed",
        ApprovalRequired = "policy.approval.required";

    /// <summary>Every rule's findings over an agent plan, in the order of the rules.</summary>
    public static IReadOnlyList<Finding> Check(AgentPlan plan, EffectivePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(policy);
        return
        [
            .. Models(plan, policy),
            .. ToolRisk(plan, policy),
            .. ToolNames(plan, policy),
            .. ToolHosts(plan, policy),
            .. Sandbox(plan, policy),
            .. Limits(plan, policy),
            .. Context(plan, policy),
            .. Approvals(plan, policy),
        ];
    }

    /// <summary>Permitted connections and models: a target named as <c>connection/model</c>, and each fallback. A route or a default is resolved
    /// by Prism Gateway, which enforces the same rule at call time.</summary>
    public static IEnumerable<Finding> Models(AgentPlan plan, EffectivePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(policy);
        var models = new[] { ("/model/target", plan.Model.Target) }.Concat(plan.Model.Fallbacks.Select((f, i) => ($"/model/fallbacks/{i}", f)));
        foreach (var (pointer, target) in models)
        {
            if (target.StartsWith("route:", StringComparison.Ordinal) || target.StartsWith("default:", StringComparison.Ordinal) || target.Split('/') is not [var connection, _])
            {
                continue;
            }

            if (!Patterns.Allows(policy.PermittedConnections, connection))
            {
                yield return Found(ConnectionNotPermitted, pointer, ("rule", "models.permittedConnections"), ("connection", connection), ("allowed", Join(policy.PermittedConnections)));
            }
            else if (!Patterns.Allows(policy.PermittedModels, target))
            {
                yield return Found(ModelNotPermitted, pointer, ("rule", "models.permittedModels"), ("model", target), ("allowed", Join(policy.PermittedModels)));
            }
        }
    }

    /// <summary>The tool risk ceiling, over tools and delegates, whose risk is computed at compile time.</summary>
    public static IEnumerable<Finding> ToolRisk(AgentPlan plan, EffectivePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(policy);
        var ceiling = Risks.Rank(policy.MaxRisk);
        foreach (var (tool, i) in plan.Tools.Select((t, i) => (t, i)))
        {
            if (Risks.Rank(tool.Descriptor.Risk) > ceiling)
            {
                yield return Found(ToolRiskExceeds, $"/tools/{i}/descriptor/risk", ("rule", "tools.maxRisk"), ("tool", tool.Descriptor.Name), ("risk", tool.Descriptor.Risk), ("allowed", policy.MaxRisk));
            }
        }

        foreach (var (delegated, i) in plan.Delegates.Select((d, i) => (d, i)))
        {
            if (Risks.Rank(delegated.Risk) > ceiling)
            {
                yield return Found(ToolRiskExceeds, $"/delegates/{i}/risk", ("rule", "tools.maxRisk"), ("tool", delegated.Agent), ("risk", delegated.Risk), ("allowed", policy.MaxRisk));
            }
        }
    }

    /// <summary>The tools allowed by name.</summary>
    public static IEnumerable<Finding> ToolNames(AgentPlan plan, EffectivePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(policy);
        foreach (var (tool, i) in plan.Tools.Select((t, i) => (t, i)))
        {
            if (!Patterns.Allows(policy.AllowedTools, tool.Descriptor.Name))
            {
                yield return Found(ToolNotAllowed, $"/tools/{i}", ("rule", "tools.allowedTools"), ("tool", tool.Descriptor.Name), ("allowed", Join(policy.AllowedTools)));
            }
        }
    }

    /// <summary>The hosts an HTTP tool reaches.</summary>
    public static IEnumerable<Finding> ToolHosts(AgentPlan plan, EffectivePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(policy);
        foreach (var (tool, i) in plan.Tools.Select((t, i) => (t, i)))
        {
            if (tool.Source.Kind == "http" && HostOf(tool.Source.Settings) is { } host && !Patterns.Allows(policy.AllowedHosts, host))
            {
                yield return Found(ToolHostNotAllowed, $"/tools/{i}/source/settings/url", ("rule", "tools.allowedHosts"), ("tool", tool.Descriptor.Name), ("host", host), ("allowed", Join(policy.AllowedHosts)));
            }
        }
    }

    /// <summary>Sandboxes: whether one may be used, its isolation and its limits.</summary>
    public static IEnumerable<Finding> Sandbox(AgentPlan plan, EffectivePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(policy);
        if (plan.Sandbox is not { } sandbox)
        {
            yield break;
        }

        if (!policy.SandboxAllowed)
        {
            yield return Found(SandboxNotAllowed, "/sandbox", ("rule", "sandbox.allowed"), ("profile", sandbox.Profile));
            yield break;
        }

        if (Isolations.Rank(sandbox.Isolation) < Isolations.Rank(policy.MinimumIsolation))
        {
            yield return Found(SandboxIsolationBelow, "/sandbox/isolation", ("rule", "sandbox.minimumIsolation"), ("profile", sandbox.Profile), ("isolation", sandbox.Isolation), ("allowed", policy.MinimumIsolation));
        }

        var limits = sandbox.Limits;
        var widest = policy.WidestLimits;
        foreach (var (name, asked, allowed) in new (string, double?, double?)[]
                 {
                     ("processors", Number(limits, "processors"), widest.Processors),
                     ("memoryBytes", Number(limits, "memoryBytes"), widest.MemoryBytes),
                     ("wallClock", Duration(limits, "wallClock")?.TotalSeconds, widest.WallClock?.TotalSeconds),
                     ("outputBytes", Number(limits, "outputBytes"), widest.OutputBytes),
                 })
        {
            if (asked is { } a && allowed is { } w && a > w)
            {
                yield return Found(SandboxLimitExceeds, $"/sandbox/limits/{name}", ("rule", $"sandbox.widestLimits.{name}"), ("profile", sandbox.Profile), ("value", Text(a)), ("allowed", Text(w)));
            }
        }
    }

    /// <summary>The limit ceiling over the agent's own limits.</summary>
    public static IEnumerable<Finding> Limits(AgentPlan plan, EffectivePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(policy);
        var own = plan.Limits;
        var ceiling = policy.LimitCeiling;
        foreach (var (name, asked, allowed) in new (string, decimal?, decimal?)[]
                 {
                     ("maxSteps", own.MaxSteps, ceiling.MaxSteps),
                     ("maxTokens", own.MaxTokens, ceiling.MaxTokens),
                     ("maxCost", own.MaxCost, ceiling.MaxCost),
                     ("maxActiveTime", (decimal?)own.MaxActiveTime?.TotalSeconds, (decimal?)ceiling.MaxActiveTime?.TotalSeconds),
                     ("maxDepth", own.MaxDepth, ceiling.MaxDepth),
                     ("maxAgents", own.MaxAgents, ceiling.MaxAgents),
                 })
        {
            if (asked is { } a && allowed is { } c && a > c)
            {
                yield return Found(LimitExceedsCeiling, $"/limits/{name}", ("rule", $"limitCeiling.{name}"), ("value", a.ToString(CultureInfo.InvariantCulture)), ("allowed", c.ToString(CultureInfo.InvariantCulture)));
            }
        }
    }

    /// <summary>Context layers: whether one may be used, and which bindings.</summary>
    public static IEnumerable<Finding> Context(AgentPlan plan, EffectivePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(policy);
        foreach (var (binding, i) in plan.Context.Select((c, i) => (c, i)))
        {
            if (!policy.ContextAllowed)
            {
                yield return Found(ContextNotAllowed, $"/context/{i}", ("rule", "context.allowed"), ("binding", binding.Binding));
            }
            else if (!Patterns.Allows(policy.AllowedBindings, binding.Binding))
            {
                yield return Found(ContextBindingNotAllowed, $"/context/{i}/binding", ("rule", "context.allowedBindings"), ("binding", binding.Binding), ("allowed", Join(policy.AllowedBindings)));
            }
        }
    }

    /// <summary>The hosts of MCP servers: a server a design attaches is on one the policy allows (T5.5, validation pass 6).</summary>
    public static IEnumerable<Finding> McpHost(string host, EffectivePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(policy);
        if (!Patterns.Allows(policy.McpHosts, host))
        {
            yield return Found(McpHostNotAllowed, "/mcp", ("rule", "mcp.hosts"), ("host", host), ("allowed", Join(policy.McpHosts)));
        }
    }

    /// <summary>Approval by risk: not a breach, but a tool whose calls will wait for a person is told, for information.</summary>
    public static IEnumerable<Finding> Approvals(AgentPlan plan, EffectivePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(policy);
        foreach (var (tool, i) in plan.Tools.Select((t, i) => (t, i)))
        {
            var rule = policy.Approvals.FirstOrDefault(r => string.Equals(r.Key, tool.Descriptor.Risk, StringComparison.OrdinalIgnoreCase)).Value;
            if (rule is { Required: true })
            {
                yield return Found(ApprovalRequired, $"/tools/{i}", FindingSeverity.Info, ("rule", $"approvals.{tool.Descriptor.Risk}"), ("tool", tool.Descriptor.Name),
                    ("approvers", rule.RequireApprovers.ToString(CultureInfo.InvariantCulture)));
            }
        }
    }

    /// <summary>The host of an HTTP tool's address, with its placeholders filled.</summary>
    internal static string? HostOf(JsonElement settings) =>
        settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String
        && Uri.TryCreate(Placeholder().Replace(url.GetString()!, "x"), UriKind.Absolute, out var parsed) ? parsed.Host : null;

    private static double? Number(JsonElement limits, string name) =>
        limits.ValueKind == JsonValueKind.Object && limits.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    private static TimeSpan? Duration(JsonElement limits, string name) =>
        limits.ValueKind == JsonValueKind.Object && limits.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
        && TimeSpan.TryParse(value.GetString(), CultureInfo.InvariantCulture, out var span) ? span : null;

    private static string Text(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Join(IReadOnlyList<string>? list) => list is null ? "*" : string.Join(", ", list);

    private static Finding Found(string code, string pointer, params (string Key, string Value)[] arguments) => Found(code, pointer, FindingSeverity.Error, arguments);

    private static Finding Found(string code, string pointer, FindingSeverity severity, params (string Key, string Value)[] arguments) =>
        new(code, severity, NodeId: null, pointer, code) { Arguments = arguments.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal) };

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex Placeholder();
}
