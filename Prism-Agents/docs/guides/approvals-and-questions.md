# Approvals and questions

A run can stop and wait for a person in two ways. An **approval** is a decision on a tool call before it runs: approve it, approve it with
changed arguments, or reject it. A **question** is the agent asking the user for something it needs. While a run waits it is parked: its
status is `WaitingForApproval` or `WaitingForInput`, it holds no thread, and with the [durable run host](run-hosts.md) it holds nothing at all
and survives restarts, upgrades and days of waiting.

## Approval rules

Rules say which calls wait, who may decide, and until when. An agent's author writes them in its definition:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Approvals.cs#rules -->
```csharp
agents.AddAgent("support", agent => agent
    .WithInstructions("You help customers with their orders.")
    .UseModel("anthropic/claude-sonnet-5-5")
    .AddTool(ToolFunctions.Create(Tools.RefundOrder, "refund_order"), ToolRisk.StateChanging)
    .RequireApproval(rule => rule
        .ForTool("refund_order")
        .AssignTo("group:support-leads")
        .WithReason("A refund moves money.")
        .ExpiresAfter(TimeSpan.FromHours(4))
        .OnExpiry(ApprovalExpiryAction.Reject)
        .AllowEdit())
    .RequireApproval(rule => rule
        .ForRisk(ToolRisk.Destructive)
        .AssignTo("group:managers")
        .RequireApprovers(2)
        .SeparateFromRequester()
        .Locked()));
```

| Method | Meaning |
|---|---|
| `ForTool`, `ForRisk` | Which calls the rule covers: tools by name, or every tool of a risk class and above |
| `AssignTo` | Who may decide: users such as `user:ana`, or every holder of a group, `group:<name>`, as your authorizer resolves them |
| `RequireApprovers(n)` | How many different people must approve. Default: one |
| `SeparateFromRequester()` | The user who started the run cannot approve their own call |
| `WithReason` | What the approver is told about why the call waits |
| `ExpiresAfter`, `OnExpiry` | How long it waits (24 hours by default, `Prism:Agents:Approvals:DefaultExpiry`) and what happens then: `Reject`, the default, tells the model the approval expired; `EndRun` ends the run with `approval.expired`; `Approve` runs the call, only if the deployment allows it with `Prism:Agents:Approvals:AllowApproveOnExpiry` |
| `AllowEdit()` | The approver may change the arguments before approving |
| `Locked()` | A tenant's administrator cannot relax this rule |

Rules come from three places, applied in this order: the **deployment's** rules in `Prism:Agents:Approvals:Rules`, which apply to every
agent and are always locked; the **author's** rules in the definition; and the **tenant's** policy, which can ask for approval where the
author did not, change who decides, or remove an approval the author asked for where that rule is not locked
([a tenant's policy](#a-tenants-policy)). With `Prism:Agents:Approvals:LockAuthorRules`, every author's rule is locked too.

A [guardrail](guardrails-and-hooks.md) can also send one call to a person, with an `Escalate` verdict.

## Deciding

The approver reads the request — the tool, its arguments, the reason, who may decide and until when — and decides through `IRunControl`, as
themselves:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Approvals.cs#decide -->
```csharp
var handle = await runner.StartAsync(new RunRequest
{
    Agent = "support",
    Input = [new(ChatRole.User, "Please refund order 42; it arrived broken.")],
}, ct);

await foreach (var e in handle.Events.WithCancellation(ct))
{
    if (e is ApprovalRequestedEvent asked)
    {
        // What the approver is shown: the tool, its arguments, the reason, who may decide and until when.
        var request = await control.GetApprovalRequestAsync(lead, handle.Id, asked.RequestId, ct);
        Console.WriteLine($"{request!.Tool} {JsonSerializer.Serialize(request.Arguments)}: {request.Reason}");

        await control.DecideAsync(lead, handle.Id, asked.RequestId, ApprovalOutcome.Approve("lead"), ct);
        break;
    }
}

Console.WriteLine((await handle.WaitAsync(ct)).Output);
```

Every decision is checked before it is applied: the caller needs the permission `approvals.decide`, must be one of the rule's assignees, must
not be the requester where the rule separates them, and the request must not have expired or already been decided. A refused decision is an
error `approval.decision_refused` and an `approval.decision_refused` record in the audit trail; every decision is audited as
`approval.decision`.

With an edit, the new arguments are checked against the tool's schema first, and the call runs with them:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Approvals.cs#edit -->
```csharp
// Approve with smaller arguments: the edit is checked against the tool's schema first.
var edited = JsonSerializer.SerializeToElement(new { order = "42", amount = 20.00m });
await control.DecideAsync(lead, run, requestId, ApprovalOutcome.ApproveWithEdit("lead", edited, "Partial refund."), ct);
```

### The queue

With the durable run host, pending approvals are kept in a queue that any process can read. `IApprovalQueue` lists those of the caller's
tenant that the caller may decide, oldest first:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Approvals.cs#queue -->
```csharp
// The approvals of the caller's tenant that this caller may decide, oldest first.
foreach (var item in await queue.ListAsync(lead, limit: 20, ct))
{
    Console.WriteLine($"{item.Tool} for run {item.Run}: {item.Reason}, until {item.ExpiresAt:u}");
    await control.DecideAsync(lead, item.Run, item.RequestId, ApprovalOutcome.Reject("lead", "Ask the customer for a photo first."), ct);
}
```

The in-process host keeps no queue: decide from the run's events, as above, or from the request's id. Over HTTP, the same operations are
routes of the server package ([the HTTP interface](../operations/http-api.md)), and [the operator console](../operations/operator-console.md)
is a ready-made screen for them.

### Deciding in code

For tests, samples and a policy of your own, an inline approver decides as the request is raised. It returns `null` to leave the request to a
person. Only the in-process host asks it.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Approvals.cs#inline -->
```csharp
// Decide in your own code, as the request is raised (an approver of your own, such as a rules engine).
agents.UseInlineApprover((request, ct) => ValueTask.FromResult<ApprovalOutcome?>(
    request.Tool == "refund_order" && request.Arguments.GetProperty("amount").GetDecimal() <= 20m
        ? ApprovalOutcome.Approve("refund-rules", "Small refunds are approved automatically.")
        : null));   // null: leave it to a person
```

## A tenant's policy

A tenant's administrator, with the permission `policy.write`, sets the tenant's own approval policy for its tools and risk classes. A rule's
subject is `tool:<name>` or `risk:<class>` (`risk:read_only`, `risk:state_changing`, `risk:destructive`), and its mode is
`RequireApproval` or `Autonomous`:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Approvals.cs#tenant-policy -->
```csharp
// A tenant's administrator (policy.write) asks for approval of every state-changing call of the tenant's agents.
await tenants.UpdateApprovalPolicyAsync(admin, new TenantId("acme"), new TenantApprovalPolicy
{
    Rules =
    [
        new TenantApprovalRule { Subject = "risk:state_changing", Assignees = ["group:acme-admins"] },
        new TenantApprovalRule { Subject = "tool:order_status", Mode = ApprovalOverrideMode.Autonomous },
    ],
}, ct);
```

`Autonomous` removes an approval only where no locked rule asks for it. A policy that cannot be read makes every covered call wait and
refuses any other, rather than letting it through. Changes are audited as `policy.change`. See [tenancy](../security/tenancy.md).

## Questions

An agent asks the user with the runtime's `ask_user` tool:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Approvals.cs#ask-user -->
```csharp
agents.AddAgent("booking", agent => agent
    .WithInstructions("You book appointments. Ask the user when a detail is missing.")
    .UseModel("anthropic/claude-sonnet-5-5")
    .AddTool(RuntimeTools.AskUser()));
```

The run parks with an `InputRequestedEvent` that carries the question and, if the model gave one, the schema of the answer. The run's own
user answers it, or anyone with `runs.answer`; the answer is checked against the schema and the model reads it as the tool's result:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Approvals.cs#answer -->
```csharp
var handle = await runner.StartAsync(new RunRequest
{
    Agent = "booking",
    Input = [new(ChatRole.User, "Book me a haircut next week.")],
}, ct);

await foreach (var e in handle.Events.WithCancellation(ct))
{
    if (e is InputRequestedEvent question)
    {
        Console.WriteLine(question.Question);   // such as "Which day suits you?"
        await control.AnswerAsync(user, handle.Id, question.RequestId, JsonSerializer.SerializeToElement("Tuesday afternoon"), ct);
        break;
    }
}
```

A question waits until it is answered or the run ends. With `Prism:Agents:Approvals:QuestionExpiry` set, an unanswered question is answered
"no answer was given in time" when it passes, and the run goes on.

## See also

- The [Approvals](../../samples/Approvals) and [DurableApprovals](../../samples/DurableApprovals) samples.
- [Permissions](../reference/permissions.md): `approvals.decide`, `runs.answer`, `policy.write`.
- [The audit trail](../security/audit-trail.md): what is recorded of every request and decision.
