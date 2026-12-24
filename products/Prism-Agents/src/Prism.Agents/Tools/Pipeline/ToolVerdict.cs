using System.Text.Json;

namespace Prism.Agents.Tools.Pipeline;

/// <summary>What screening decides for a call (design 06, section 2): it may run, perhaps with changed arguments; its arguments do not match the
/// schema; it is refused; it waits for a person's approval; or it waits for the user's answer. Screening decides once, and the verdict is
/// written with the step's response (T1), so that execution, in this process or another, reads it instead of deciding again.</summary>
internal abstract record ToolVerdict
{
    private ToolVerdict()
    {
    }

    /// <summary>The call may run.</summary>
    /// <param name="ChangedArguments">The arguments a stage replaced the model's with; the arguments as they were when null.</param>
    public sealed record Allow(JsonElement? ChangedArguments = null) : ToolVerdict
    {
        /// <summary>The call may run as it is.</summary>
        public static Allow Unchanged { get; } = new();
    }

    /// <summary>The arguments do not match the tool's schema (TOOL-2).</summary>
    /// <param name="Errors">What is wrong, each fault with its path.</param>
    public sealed record Invalid(IReadOnlyList<string> Errors) : ToolVerdict;

    /// <summary>The call is refused: by the allow-list, the policy, a guardrail or a hook, or because a stage could not be evaluated.</summary>
    /// <param name="Code">The code of the catalogue, such as <c>tool.not_available</c> or <c>policy.unavailable</c>.</param>
    /// <param name="Reason">What the model is told: what was wrong, with no internal detail and no policy text.</param>
    public sealed record Deny(string Code, string Reason) : ToolVerdict;

    /// <summary>The call waits for a person's approval (HIL-1).</summary>
    /// <param name="Request">The rule that asked, who may approve, and why.</param>
    public sealed record NeedsApproval(ApprovalNeed Request) : ToolVerdict;

    /// <summary>The call waits for the user's answer: the verdict of the built-in <c>ask_user</c> (HIL-4).</summary>
    /// <param name="Request">The question.</param>
    public sealed record NeedsInput(InputRequestSpec Request) : ToolVerdict;
}

/// <summary>What an approval of a call asks for (design 08, section 4.1): the rule that asked, who may approve and how, and why it is needed.
/// The journal keeps it with the call as <see cref="Approvals.ApprovalTerms"/>, with the moment the request expires.</summary>
/// <param name="Rule">The rule that asked: <c>deployment:&lt;n&gt;</c>, <c>agent:&lt;n&gt;</c>, <c>tenant:&lt;subject&gt;</c> or
/// <c>guardrail:&lt;id&gt;</c>.</param>
/// <param name="Approvers">Who may approve, and how; an expiry of null is the deployment's default.</param>
/// <param name="Reason">Why the call needs approval.</param>
internal sealed record ApprovalNeed(string Rule, Approvals.ApproverRules Approvers, string Reason)
{
    /// <summary>A need with assignees and an expiry alone, as a stage of a test or a seam asks.</summary>
    /// <param name="approvers">Who may approve.</param>
    /// <param name="expiry">How long the request waits; the deployment's default when null.</param>
    /// <param name="reason">Why.</param>
    public ApprovalNeed(IReadOnlyList<string> approvers, TimeSpan? expiry, string reason)
        : this("stage", new Approvals.ApproverRules { Assignees = approvers, ExpiresAfter = expiry }, reason)
    {
    }
}

/// <summary>What a question to the user asks (design 08, section 4.6). The input request of WP-4.10 grows from it.</summary>
/// <param name="Question">The question.</param>
/// <param name="AnswerSchema">The JSON schema the answer must match, where the model gave one (WP-2.9); free text when null.</param>
internal sealed record InputRequestSpec(string Question, JsonElement? AnswerSchema = null);
