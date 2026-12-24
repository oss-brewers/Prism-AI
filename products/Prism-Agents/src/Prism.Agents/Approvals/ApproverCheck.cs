namespace Prism.Agents.Approvals;

/// <summary>Whether approver rules admit a decision (design 08, sections 4.3 and 4.7; HIL-7): the decider is one of the assignees (by name, with
/// or without the <c>user:</c> prefix) or holds the group of a <c>group:&lt;name&gt;</c> assignee; the escalation assignees count once the
/// request has escalated; the user the run acts for is refused where the rules separate duties; and an edit of the arguments is refused where
/// the rules do not allow one. A host that enforces the approver rules asks it before a decision counts.</summary>
internal static class ApproverCheck
{
    /// <summary>Why a decision is refused, or null when it is admitted.</summary>
    /// <param name="rules">The approver rules.</param>
    /// <param name="escalated">Whether the request has escalated, so that its escalation assignees may decide.</param>
    /// <param name="decider">Who decided, as the caller named them.</param>
    /// <param name="groups">The groups the decider holds, as the caller vouches; null when the caller said nothing of them, so that a group assignee
    /// is taken on the caller's word.</param>
    /// <param name="requester">The user the run acts for.</param>
    /// <param name="edited">Whether the decision edits the arguments.</param>
    /// <returns>The reason for a refusal, or null.</returns>
    public static string? Refusal(ApproverRules rules, bool escalated, string decider, IReadOnlyList<string>? groups, string? requester, bool edited)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentException.ThrowIfNullOrWhiteSpace(decider);
        var assignees = escalated ? rules.Assignees.Concat(rules.EscalationAssignees) : rules.Assignees;
        if (!assignees.Any(a => Admits(a, decider, groups)))
        {
            return $"'{decider}' is not one of the approvers of this request ({string.Join(", ", rules.Assignees)}).";
        }

        if (rules.SeparateFromRequester && requester is not null && string.Equals(Principal(decider), Principal(requester), StringComparison.Ordinal))
        {
            return $"'{decider}' is the user the run acts for, and this request separates the approver from the requester.";
        }

        return edited && !rules.AllowEdit ? "This request does not allow an approver to edit the arguments." : null;
    }

    private static bool Admits(string assignee, string decider, IReadOnlyList<string>? groups) =>
        assignee.StartsWith("group:", StringComparison.Ordinal)
            ? groups is null || groups.Contains(assignee["group:".Length..], StringComparer.Ordinal) || string.Equals(assignee, decider, StringComparison.Ordinal)
            : string.Equals(Principal(assignee), Principal(decider), StringComparison.Ordinal);

    /// <summary>The person a decider's name names: the name without its <c>user:</c> prefix, so that <c>user:ana</c> and <c>ana</c> are one
    /// person, as for an assignee.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The person.</returns>
    public static string Person(string name) => Principal(name);

    private static string Principal(string name) => name.StartsWith("user:", StringComparison.Ordinal) ? name["user:".Length..] : name;
}
