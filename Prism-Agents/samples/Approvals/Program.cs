// Approvals on the in-process host (design 08, section 4): refund_order changes state, so each call waits for a lead's decision. The run
// parks with the call journalled; a reviewer reads the request and decides through IRunControl, which checks approvals.decide; an approved
// call runs, and a rejected one is a result the model reads. With no key a scripted model answers (Offline.cs).
using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Security;
using Prism.Agents.Tools;
using Prism.Gateway;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddPrismGateway(builder.Configuration).AddAnthropic().UseScriptedModelWhenNoKey(builder.Configuration, "claude-sonnet-5-5",
    Offline.Call("refund_order", new { order = "42", amount = 25.00 }), Offline.Answer($"Order 42: {Offline.ToolResult}"),
    Offline.Call("refund_order", new { order = "43", amount = 900.00 }), Offline.Answer("I could not refund order 43: a lead declined it."));
builder.Services.AddSingleton<IPermissionAuthorizer, ClaimsAuthorizer>();
builder.Services.AddPrismAgents(builder.Configuration, o => o.Tenancy.SingleTenant())
    .AddAgent("support", agent => agent
        .UseModel("anthropic/claude-sonnet-5-5")
        .WithInstructions("You refund orders when the customer asks. Call refund_order once per request.")
        .AddTool(AIFunctionFactory.Create(Refund, "refund_order"), ToolRisk.StateChanging)
        .RequireApproval(rule => rule.ForTool("refund_order").AssignTo("user:lead").WithReason("A refund moves money.")));

using var host = builder.Build();
await host.StartAsync();
var runner = host.Services.GetRequiredService<IAgentRunner>();
var control = host.Services.GetRequiredService<IRunControl>();
var lead = ClaimsAuthorizer.Caller("lead", Permissions.ApprovalsDecide, Permissions.RunsReadContent);

await RefundAsync("Please refund order 42; it arrived broken.", approve: true);
await RefundAsync("Refund order 43 in full.", approve: false);
await host.StopAsync();
return 0;

async Task RefundAsync(string request, bool approve)
{
    var handle = await runner.StartAsync(new RunRequest { Agent = "support", Input = [new(ChatRole.User, request)] }, default);
    await foreach (var e in handle.Events)
    {
        if (e is ApprovalRequestedEvent asked)
        {
            // The reviewer sees what the call would do, and who may decide it.
            var spec = await control.GetApprovalRequestAsync(lead, handle.Id, asked.RequestId, default);
            Console.WriteLine($"Waiting for approval: {spec!.Tool} {JsonSerializer.Serialize(spec.Arguments)} ({spec.Reason}; approvers: {string.Join(", ", asked.Approvers)})");
            var outcome = approve ? ApprovalOutcome.Approve("lead") : ApprovalOutcome.Reject("lead", "Too large to refund without a manager.");
            await control.DecideAsync(lead, handle.Id, asked.RequestId, outcome, default);
            Console.WriteLine(approve ? "  approved by lead" : "  rejected by lead");
            break;
        }
    }

    var result = await handle.WaitAsync(default);
    Console.WriteLine($"  {result.Status}: {result.Output}");
}

[Description("Refunds an order.")]
static string Refund([Description("The order number.")] string order, [Description("The amount.")] decimal amount) => $"refunded {amount:0.00}.";
