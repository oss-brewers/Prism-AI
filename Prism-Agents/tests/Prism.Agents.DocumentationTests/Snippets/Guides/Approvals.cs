using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Approvals;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.DocumentationTests.Snippets.Guides;

// The code of docs/guides/approvals-and-questions.md.
internal static class Approvals
{
    public static void Rules(PrismAgentsBuilder agents)
    {
        #region rules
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
        #endregion
    }

    public static async Task DecideAsync(IAgentRunner runner, IRunControl control, ClaimsPrincipal lead, CancellationToken ct)
    {
        #region decide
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
        #endregion
    }

    public static async Task QueueAsync(IApprovalQueue queue, IRunControl control, ClaimsPrincipal lead, CancellationToken ct)
    {
        #region queue
        // The approvals of the caller's tenant that this caller may decide, oldest first.
        foreach (var item in await queue.ListAsync(lead, limit: 20, ct))
        {
            Console.WriteLine($"{item.Tool} for run {item.Run}: {item.Reason}, until {item.ExpiresAt:u}");
            await control.DecideAsync(lead, item.Run, item.RequestId, ApprovalOutcome.Reject("lead", "Ask the customer for a photo first."), ct);
        }
        #endregion
    }

    public static async Task EditAsync(IRunControl control, ClaimsPrincipal lead, RunId run, string requestId, CancellationToken ct)
    {
        #region edit
        // Approve with smaller arguments: the edit is checked against the tool's schema first.
        var edited = JsonSerializer.SerializeToElement(new { order = "42", amount = 20.00m });
        await control.DecideAsync(lead, run, requestId, ApprovalOutcome.ApproveWithEdit("lead", edited, "Partial refund."), ct);
        #endregion
    }

    public static void Inline(PrismAgentsBuilder agents)
    {
        #region inline
        // Decide in your own code, as the request is raised (an approver of your own, such as a rules engine).
        agents.UseInlineApprover((request, ct) => ValueTask.FromResult<ApprovalOutcome?>(
            request.Tool == "refund_order" && request.Arguments.GetProperty("amount").GetDecimal() <= 20m
                ? ApprovalOutcome.Approve("refund-rules", "Small refunds are approved automatically.")
                : null));   // null: leave it to a person
        #endregion
    }

    public static async Task TenantPolicyAsync(ITenantAdministration tenants, ClaimsPrincipal admin, CancellationToken ct)
    {
        #region tenant-policy
        // A tenant's administrator (policy.write) asks for approval of every state-changing call of the tenant's agents.
        await tenants.UpdateApprovalPolicyAsync(admin, new TenantId("acme"), new TenantApprovalPolicy
        {
            Rules =
            [
                new TenantApprovalRule { Subject = "risk:state_changing", Assignees = ["group:acme-admins"] },
                new TenantApprovalRule { Subject = "tool:order_status", Mode = ApprovalOverrideMode.Autonomous },
            ],
        }, ct);
        #endregion
    }

    public static void Ask(PrismAgentsBuilder agents)
    {
        #region ask-user
        agents.AddAgent("booking", agent => agent
            .WithInstructions("You book appointments. Ask the user when a detail is missing.")
            .UseModel("anthropic/claude-sonnet-5-5")
            .AddTool(RuntimeTools.AskUser()));
        #endregion
    }

    public static async Task AnswerAsync(IAgentRunner runner, IRunControl control, ClaimsPrincipal user, CancellationToken ct)
    {
        #region answer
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
        #endregion
    }
}
