using Prism.Agents.Tools;

namespace Prism.Agents.Definition;

/// <summary>Writes an approval rule (design 04, section 2), such as <c>rule =&gt; rule.ForRisk(ToolRisk.Destructive).AssignTo("group:support-leads")</c>.</summary>
public sealed class ApprovalRuleBuilder
{
    private readonly List<string> _tools = [];
    private readonly List<string> _approvers = [];
    private ToolRisk? _minimumRisk;
    private TimeSpan? _expiry;

    /// <summary>Covers tools by name.</summary>
    /// <param name="tools">The tools' names.</param>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder ForTool(params string[] tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        _tools.AddRange(tools);
        return this;
    }

    /// <summary>Covers every tool of a risk class or above.</summary>
    /// <param name="minimum">The lowest risk class covered.</param>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder ForRisk(ToolRisk minimum)
    {
        _minimumRisk = minimum;
        return this;
    }

    /// <summary>Names who may approve.</summary>
    /// <param name="approvers">The approvers, such as <c>group:support-leads</c>.</param>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder AssignTo(params string[] approvers)
    {
        ArgumentNullException.ThrowIfNull(approvers);
        _approvers.AddRange(approvers);
        return this;
    }

    /// <summary>Sets how long a request waits for a decision.</summary>
    /// <param name="expiry">The wait.</param>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder ExpiresAfter(TimeSpan expiry)
    {
        _expiry = expiry;
        return this;
    }

    internal ApprovalRule Build() => new() { Tools = _tools, MinimumRisk = _minimumRisk, Approvers = _approvers, Expiry = _expiry };
}
