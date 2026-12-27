using System.Text.Json;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Plans;

namespace Prism.Studio.Workspaces.Policy;

/// <summary>The policy in force as validation pass 6 asks it (T5.5; L03, section 3.1): each question is answered by the rule of
/// <see cref="PolicyCheck"/> that judges a published plan, over a plan that holds only what the question names, so that a draft and its plan
/// are judged by one function.</summary>
/// <param name="policy">The policy in force.</param>
/// <param name="requiredGuardrails">The guardrails the workspace requires on every agent (the Catalogue module's).</param>
public sealed class PolicyJudge(EffectivePolicy policy, IReadOnlyList<string>? requiredGuardrails = null) : IPolicyJudge
{
    private static readonly JsonElement NoParameters = JsonElement.Parse("""{"type":"object"}""");

    private static readonly AgentPlan Empty = new() { Name = "draft", Instructions = string.Empty, Model = new ModelPlan("default:chat") };

    /// <inheritdoc />
    public IReadOnlyList<string> RequiredGuardrails { get; } = requiredGuardrails ?? [];

    /// <inheritdoc />
    public IReadOnlyList<Finding> Model(string target) => [.. PolicyCheck.Models(Empty with { Model = new ModelPlan(target) }, policy)];

    /// <inheritdoc />
    public IReadOnlyList<Finding> Tool(string name, string risk)
    {
        var plan = Empty with { Tools = [Plan(name, risk, new ToolSourcePlan("catalogue"))] };
        return [.. PolicyCheck.ToolRisk(plan, policy), .. PolicyCheck.ToolNames(plan, policy)];
    }

    /// <inheritdoc />
    public IReadOnlyList<Finding> McpServer(string host) => [.. PolicyCheck.McpHost(host, policy)];

    /// <inheritdoc />
    public IReadOnlyList<Finding> Sandbox(string profile, string isolation, JsonElement limits) =>
        [.. PolicyCheck.Sandbox(Empty with { Sandbox = new SandboxPlan(profile, "draft") { Isolation = isolation, Limits = limits } }, policy)];

    /// <inheritdoc />
    public IReadOnlyList<Finding> Limits(LimitSettings limits) => [.. PolicyCheck.Limits(Empty with { Limits = limits }, policy)];

    /// <inheritdoc />
    public IReadOnlyList<Finding> Context(string binding) => [.. PolicyCheck.Context(Empty with { Context = [new ContextBindingPlan("context", binding)] }, policy)];

    /// <inheritdoc />
    public IReadOnlyList<Finding> Host(string host)
    {
        var source = new ToolSourcePlan("http") { Settings = JsonSerializer.SerializeToElement(new { url = $"https://{host}/" }) };
        return [.. PolicyCheck.ToolHosts(Empty with { Tools = [Plan(host, "ReadOnly", source)] }, policy)];
    }

    private static ToolPlan Plan(string name, string risk, ToolSourcePlan source) => new(name, "draft")
    {
        Source = source,
        Descriptor = new ToolDescriptorPlan { Name = name, Description = name, ParameterSchema = NoParameters, Risk = risk },
    };
}
