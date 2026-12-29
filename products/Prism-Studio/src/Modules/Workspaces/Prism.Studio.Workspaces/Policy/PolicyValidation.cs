using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Prism.Studio.Canvas;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Workspaces.Policy;

/// <summary>The form of a policy as stored and as the API carries it: camel case, a null left out, which reads back as null.</summary>
public static class PolicyJson
{
    /// <summary>The options.</summary>
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}

/// <summary>Checks the values of a policy: the names of risks and isolations, and numbers that cannot be negative.</summary>
public static class PolicyValidation
{
    /// <summary>The problems of a workspace's policy, each with its field.</summary>
    public static IReadOnlyList<FieldError> Validate(WorkspacePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var errors = new List<FieldError>();
        Common(errors, policy.Tools, policy.Sandbox, policy.LimitCeiling, policy.Approvals);
        return errors;
    }

    /// <summary>The problems of the deployment's policy, each with its field.</summary>
    public static IReadOnlyList<FieldError> Validate(DeploymentPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var errors = new List<FieldError>();
        Common(errors, policy.Tools, policy.Sandbox, policy.LimitCeiling, policy.Approvals);
        return errors;
    }

    private static void Common(List<FieldError> errors, ToolPolicyRules tools, SandboxPolicyRules sandbox, LimitSettings limits, ApprovalRules approvals)
    {
        void Invalid(string field, string message) => errors.Add(new FieldError(field, "invalid", message));
        if (tools.MaxRisk is { } risk && Risks.Rank(risk) < 0)
        {
            Invalid("tools.maxRisk", $"'{risk}' is not a risk: {string.Join(", ", Risks.All)}.");
        }

        if (sandbox.MinimumIsolation is { } isolation && Isolations.Rank(isolation) < 0)
        {
            Invalid("sandbox.minimumIsolation", $"'{isolation}' is not an isolation level: {string.Join(", ", Isolations.All)}.");
        }

        foreach (var (field, value) in new (string, decimal?)[]
                 {
                     ("sandbox.widestLimits.processors", (decimal?)sandbox.WidestLimits.Processors), ("sandbox.widestLimits.memoryBytes", sandbox.WidestLimits.MemoryBytes),
                     ("sandbox.widestLimits.wallClock", (decimal?)sandbox.WidestLimits.WallClock?.TotalSeconds), ("sandbox.widestLimits.outputBytes", sandbox.WidestLimits.OutputBytes),
                     ("limitCeiling.maxSteps", limits.MaxSteps), ("limitCeiling.maxTokens", limits.MaxTokens), ("limitCeiling.maxCost", limits.MaxCost),
                     ("limitCeiling.maxActiveTime", (decimal?)limits.MaxActiveTime?.TotalSeconds), ("limitCeiling.maxDepth", limits.MaxDepth), ("limitCeiling.maxAgents", limits.MaxAgents),
                 })
        {
            if (value is <= 0)
            {
                Invalid(field, "A limit is greater than zero.");
            }
        }

        foreach (var (key, rule) in approvals.ByRisk)
        {
            if (Risks.Rank(key) < 0)
            {
                Invalid($"approvals.byRisk.{key}", $"'{key}' is not a risk: {string.Join(", ", Risks.All)}.");
            }

            if (rule.RequireApprovers is < 1 or > 10)
            {
                Invalid($"approvals.byRisk.{key}.requireApprovers", "Between 1 and 10 people approve.");
            }

            if (rule.ExpiresAfter <= TimeSpan.Zero || rule.ExpiresAfter > TimeSpan.FromDays(30))
            {
                Invalid($"approvals.byRisk.{key}.expiresAfter", "A request expires after more than nothing and at most 30 days.");
            }

            if (rule.OnExpiry is not ("reject" or "approve"))
            {
                Invalid($"approvals.byRisk.{key}.onExpiry", "An expired request is 'reject'ed or 'approve'd.");
            }
        }
    }

    /// <summary>Reads the deployment's policy from <c>Prism:Studio:Policy</c> and returns the problems, each naming its key. An absent section is the
    /// default policy, which narrows nothing.</summary>
    public static (DeploymentPolicy Policy, IReadOnlyList<string> Problems) Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(DeploymentPolicy.Section);
        if (!section.Exists())
        {
            return (new DeploymentPolicy(), []);
        }

        DeploymentPolicy policy;
        try
        {
            policy = section.Get<DeploymentPolicy>(o => o.ErrorOnUnknownConfiguration = true) ?? new DeploymentPolicy();
        }
        catch (InvalidOperationException exception)
        {
            return (new DeploymentPolicy(), [$"'{DeploymentPolicy.Section}' cannot be read: {exception.Message}"]);
        }

        return (policy, Validate(policy).Select(e => $"'{DeploymentPolicy.Section}:{string.Join(':', e.Field.Split('.').Select(Pascal))}': {e.Message}").ToList());
    }

    private static string Pascal(string part) => part.Length == 0 ? part : char.ToUpperInvariant(part[0]) + part[1..];
}
