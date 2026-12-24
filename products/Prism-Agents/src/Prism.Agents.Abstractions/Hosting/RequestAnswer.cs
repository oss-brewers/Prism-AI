using System.Text.Json;

namespace Prism.Agents.Hosting;

/// <summary>The answer to a pending request, as the run host hands it to the step it resumes (design 08, section 1).</summary>
/// <param name="RequestId">The request answered.</param>
/// <param name="Approval">The decision, for an approval.</param>
/// <param name="Input">The answer, for a question.</param>
/// <param name="AnsweredBy">Who answered.</param>
/// <param name="AnsweredAt">When.</param>
public sealed record RequestAnswer(string RequestId, ApprovalOutcome? Approval, JsonElement? Input, string AnsweredBy, DateTimeOffset AnsweredAt)
{
    private readonly IReadOnlyList<string>? _groups;

    /// <summary>The groups the decider holds, as the caller vouches for them: a host that enforces the approver rules (design 08, section 4.7)
    /// admits a decider for a <c>group:&lt;name&gt;</c> assignee when the group is among them. Null when the caller said nothing of the decider's
    /// groups, which the host then cannot know: it checks the named assignees, the separation from the requester and the quorum, and admits the
    /// decider for a group assignee on the caller's word (<c>IRunControl</c> always passes the caller's roles).</summary>
    public IReadOnlyList<string>? DeciderGroups { get => _groups; init => _groups = value is null ? null : Internal.Frozen.List(value); }
}
