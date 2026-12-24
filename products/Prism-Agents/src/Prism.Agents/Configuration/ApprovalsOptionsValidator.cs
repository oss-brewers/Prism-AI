using System.Globalization;
using Prism.Agents.Approvals;
using static Prism.Agents.Configuration.ConfigurationErrors;

namespace Prism.Agents.Configuration;

/// <summary>Validates <c>Prism:Agents:Approvals</c> (design 08, sections 4.1 and 4.4; HIL-5): the default expiry is positive; each of the
/// deployment's rules covers a tool or a risk class, names an approver, has a reachable quorum and a positive expiry; and no rule approves on
/// expiry unless <c>AllowApproveOnExpiry</c> is set. The same rule on approval at expiry holds for an agent's rules when its definition is
/// checked at start (<see cref="CheckAgent"/>).</summary>
internal static class ApprovalsOptionsValidator
{
    public const string Section = PrismAgentsOptions.SectionName + ":Approvals";

    public static IEnumerable<ConfigurationError> Collect(ApprovalsOptions? options, string prefix)
    {
        if (options is null)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, prefix, "The section is empty.", "Remove the null value, or give the section its settings.");
            yield break;
        }

        if (options.DefaultExpiry <= TimeSpan.Zero)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.DefaultExpiry)), $"The expiry is {Show(options.DefaultExpiry)}, which is not positive.",
                "Set it above zero, such as 1.00:00:00.");
        }

        if (options.QuestionExpiry is { } question && question <= TimeSpan.Zero)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.QuestionExpiry)), $"The time limit is {Show(question)}, which is not positive.",
                "Set it above zero, such as 1.00:00:00, or remove it so that a question waits until it is answered.");
        }

        if (options.Rules is null)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.Rules)), "The list is empty.", "Remove the null value, or list the rules.");
            yield break;
        }

        for (var i = 0; i < options.Rules.Count; i++)
        {
            var key = Key(Key(prefix, nameof(options.Rules)), i.ToString(CultureInfo.InvariantCulture));
            if (options.Rules[i] is not { } rule)
            {
                yield return new(AgentErrorCodes.ApprovalRuleInvalid, key, "The rule is empty.", "Remove it, or give it its tools and approvers.");
                continue;
            }

            if ((rule.Tools?.Count ?? 0) == 0 && rule.MinimumRisk is null)
            {
                yield return new(AgentErrorCodes.ApprovalRuleInvalid, key, "The rule covers no tool.", "Set Tools to the tools' names, or MinimumRisk to a risk class.");
            }

            if (rule.Approvers is not { Count: > 0 } approvers || approvers.Any(string.IsNullOrWhiteSpace))
            {
                yield return new(AgentErrorCodes.ApprovalRuleInvalid, Key(key, nameof(rule.Approvers)), "The rule names no approver.", "Name who may approve, such as group:security.");
            }

            if (rule.RequiredApprovers < 1)
            {
                yield return new(AgentErrorCodes.ApprovalRuleInvalid, Key(key, nameof(rule.RequiredApprovers)), $"The quorum is {Show(rule.RequiredApprovers)}.", "Set it to one or more.");
            }

            if (rule.Expiry is { } expiry && expiry <= TimeSpan.Zero)
            {
                yield return new(AgentErrorCodes.ApprovalRuleInvalid, Key(key, nameof(rule.Expiry)), $"The expiry is {Show(expiry)}, which is not positive.",
                    "Set it above zero, or remove it for the default.");
            }

            if (rule.OnExpiry == ApprovalExpiryAction.Approve && !options.AllowApproveOnExpiry)
            {
                yield return ApproveOnExpiry(Key(key, nameof(rule.OnExpiry)));
            }
        }
    }

    /// <summary>The errors of an agent whose rules approve on expiry where the deployment does not allow it (HIL-5).</summary>
    /// <param name="definition">The agent's definition.</param>
    /// <param name="options">The deployment's approval settings.</param>
    /// <returns>The errors.</returns>
    public static IEnumerable<ConfigurationError> CheckAgent(AgentDefinition definition, ApprovalsOptions options)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(options);
        if (options.AllowApproveOnExpiry)
        {
            yield break;
        }

        for (var i = 0; i < definition.Approvals.Rules.Count; i++)
        {
            if (definition.Approvals.Rules[i].OnExpiry == ApprovalExpiryAction.Approve)
            {
                yield return ApproveOnExpiry($"Approvals.Rules[{i}].OnExpiry");
            }
        }

        foreach (var (id, rule) in definition.Guardrails.Escalations)
        {
            if (rule.OnExpiry == ApprovalExpiryAction.Approve)
            {
                yield return ApproveOnExpiry($"Guardrails.Escalations[{id}].OnExpiry");
            }
        }
    }

    private static ConfigurationError ApproveOnExpiry(string key) =>
        new(AgentErrorCodes.ApprovalRuleInvalid, key, "The rule approves a call when nobody decides in time, which the deployment does not allow.",
            $"Reject on expiry, or set {Section}:AllowApproveOnExpiry to true.");
}
