namespace Prism.Agents.Hosting;

/// <summary>What a step waits for (design 08, section 1): a decision on a tool call, or a user's answer.</summary>
/// <param name="RequestId">The request: <c>&lt;run id&gt;/&lt;step&gt;/&lt;call id&gt;</c> for a call, stable across a resume.</param>
/// <param name="Kind">Whether a decision or an answer is awaited.</param>
/// <remarks>An approval carries its terms (<see cref="Approval"/>): the subject, the rule, the approver rules and the expiry, and no argument,
/// so that a host may keep the request in its own stores (design 08, section 4.1). The arguments are read from the journal with
/// <c>IRunControl.GetApprovalRequestAsync</c>. A question to the user carries its question and the schema of its answer (WP-4.10).</remarks>
public sealed record PendingRequest(string RequestId, PendingRequestKind Kind)
{
    /// <summary>The step that waits.</summary>
    public int Step { get; init; }

    /// <summary>The run whose step waits, where it is not the run the host holds: a child run of a delegation, which makes its parent wait
    /// (design 04, section 10.2). Its lineage is its run record's. The request is answered on the run the host holds, and read with
    /// <c>IRunControl.GetApprovalRequestAsync</c> on this run. Null for a request of the held run itself.</summary>
    public RunId? Run { get; init; }

    /// <summary>The call the request is about, for an approval.</summary>
    public string? CallId { get; init; }

    /// <summary>The tool the call is for, for an approval.</summary>
    public string? Tool { get; init; }

    /// <summary>The terms of an approval, as screening wrote them with the call: who may decide, how, until when, and why. No content.</summary>
    public Approvals.ApprovalTerms? Approval { get; init; }

    /// <summary>The question, for a question to the user (<c>ask_user</c>; design 08, section 4.6). It is model output: an interface that shows it
    /// shows it as the agent's words, never as an instruction of the deployment.</summary>
    public string? Question { get; init; }

    /// <summary>The JSON schema the answer must match, for a question that gave one; free text when null.</summary>
    public System.Text.Json.JsonElement? AnswerSchema { get; init; }

    /// <summary>When a question to the user stops waiting (<c>Prism:Agents:Approvals:QuestionExpiry</c>, from the response that asked it): the
    /// run host then answers it with "no answer was given in time" (design 08, section 4.6). Null for a question without a time limit, and for
    /// an approval, whose expiry is in its terms.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}
