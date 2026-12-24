using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.Definition;
using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using Prism.Gateway;
using Prism.Gateway.Testing;

namespace Prism.Agents.DurabilityTests.Scenarios;

/// <summary>The reference scenarios of plan 05, WP-4.13, each a user's first message to the agent <c>support</c>: text only; a tool call; two
/// tool calls in one response; an approval; a question to the user; a delegation (phase 7); a handoff (phase 7). A context compaction (phase 5)
/// is not among them yet (STATUS.md, section 4). Every process of a rig holds the same agents, with tools that write to the
/// <see cref="SideEffectLedger"/> and a model that answers from the conversation (<see cref="ScenarioModel"/>).</summary>
public static class ReferenceScenarios
{
    public const string TextOnly = "Say hello.";
    public const string OneTool = "Where is order 42?";
    public const string TwoTools = "Where are orders 42 and 43?";
    public const string Approval = "Refund order 42.";
    public const string Question = "Refund my order.";
    public const string Delegation = "Ask the researcher to refund order 42.";
    public const string Handoff = "I have a question about an invoice.";

    /// <summary>Not a reference scenario: an order looked up, then refunded with an approval, so that the run parks at its second step, with a
    /// checkpoint before the one it parks on (<c>CorruptCheckpointOnPostgreSqlTests</c>).</summary>
    public const string LookUpThenRefund = "Look order 42 up, then refund it.";

    public const string SupportInstructions = "You resolve order problems.";
    public const string ResearcherInstructions = "You find sources and issue refunds.";
    public const string BillingInstructions = "You handle billing.";

    /// <summary>The approver of <c>refund_order</c>.</summary>
    public const string Approver = "lead";

    /// <summary>The user who starts every run, and answers its questions.</summary>
    public const string User = "cust-1";

    public static TenantId Tenant { get; } = new("tenant-dur");

    /// <summary>Every scenario, by name.</summary>
    public static IReadOnlyList<string> All { get; } = [TextOnly, OneTool, TwoTools, Approval, Question, Delegation, Handoff];

    /// <summary>A short name of a scenario, for the list of enumerated writes and the test output.</summary>
    public static string ShortName(string scenario) => scenario switch
    {
        TextOnly => "text-only",
        OneTool => "a-tool-call",
        TwoTools => "two-parallel-tool-calls",
        Approval => "an-approval",
        Question => "a-question",
        Delegation => "a-delegation",
        Handoff => "a-handoff",
        _ => scenario,
    };

    /// <summary>Composes a process of a scenario rig: the agents, a model gateway of the process's own over the shared model, and an authorizer
    /// by claims. <paramref name="gateways"/> collects the gateways, which the caller disposes.</summary>
    public static Task<Action<DurableProcessOptions>> ProcessAsync(ScenarioModel model, SideEffectLedger ledger, List<IAsyncDisposable> gateways) =>
        ProcessAsync(model, ledger, gateways, supportVersions: []);

    /// <summary>Composes a process of a scenario rig whose build holds the named versions of <c>support</c>, the last the current one, each version
    /// after the first with instructions of its own (WP-9.3, <c>RollingUpgradeTests</c>: an old build and a new one); with none, the agent as
    /// <see cref="ProcessAsync(ScenarioModel, SideEffectLedger, List{IAsyncDisposable})"/> registers it.</summary>
    public static async Task<Action<DurableProcessOptions>> ProcessAsync(ScenarioModel model, SideEffectLedger ledger, List<IAsyncDisposable> gateways,
        IReadOnlyList<string> supportVersions)
    {
        var client = model.Client();
        var models = await GatewayTestHost.Create().WithTenant(Tenant.Value).StartingAt(DateTimeOffset.UtcNow).WithModels(p =>
        {
            p.AddChatModel("conversation");
            p.SetChatClient("conversation", client, ModelCapabilities.Tools | ModelCapabilities.Streaming);
        }).BuildAsync();
        gateways.Add(models);
        return o =>
        {
            o.Agents = a =>
            {
                a.Tenancy.SingleTenant(Tenant.Value);
                a.Approvals.DefaultExpiry = TimeSpan.FromHours(1);
            };
            o.AgentsBuilder = (agents, processGate) =>
            {
                IReadOnlyList<string?> versions = supportVersions.Count == 0 ? new string?[] { null } : [.. supportVersions];
                foreach (var version in versions)
                {
                    agents.AddAgent("support", a =>
                    {
                        if (version is not null)
                        {
                            a.WithVersion(version);
                        }

                        a.WithInstructions(version is null || version == supportVersions[0] ? SupportInstructions : $"{SupportInstructions} (version {version})")
                            .UseModel("scripted/conversation")
                            .AddTool(ledger.Tool("find_order", "Finds an order.", "shipped", processGate), ToolRisk.ReadOnly)
                            .AddTool(ledger.Tool("refund_order", "Refunds an order.", "refunded", processGate), ToolRisk.StateChanging)
                            .AddTool(RuntimeTools.AskUser())
                            .RequireApproval(r => r.ForTool("refund_order").AssignTo("user:" + Approver))
                            .DelegateTo("researcher", "Finds sources and issues refunds.")
                            .HandOffTo("billing");
                    });
                }

                agents.AddAgent("researcher", a => a.WithDescription("finds sources and issues refunds.").WithInstructions(ResearcherInstructions)
                    .UseModel("scripted/conversation").AddTool(ledger.Tool("issue_refund", "Issues a refund.", "refund issued", processGate), ToolRisk.StateChanging));
                agents.AddAgent("billing", a => a.WithDescription("handles invoices.").WithInstructions(BillingInstructions)
                    .UseModel("scripted/conversation").AddTool(ledger.Tool("open_invoice", "Opens an invoice.", "paid", processGate), ToolRisk.ReadOnly));
            };
            o.Services = (s, processGate) =>
            {
                s.AddSingleton<IModelGateway>(new ProcessGateway(models.Gateway, processGate));
                s.AddSingleton(models.Catalogue);
                s.Replace(ServiceDescriptor.Singleton<IPermissionAuthorizer>(new ClaimsAuthorizer()));
            };
        };
    }
}

/// <summary>Callers of the run controls: a name, and the permissions its claims grant (<see cref="ClaimsAuthorizer"/>).</summary>
public static class Callers
{
    public static ClaimsPrincipal Of(string name, IEnumerable<string>? permissions = null)
    {
        var claims = new List<Claim> { new("sub", name), new(ClaimTypes.Name, name) };
        claims.AddRange((permissions ?? [Permissions.ApprovalsDecide, Permissions.RunsReadContent, Permissions.RunsAnswer]).Select(p => new Claim("permission", p)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }
}

/// <summary>Grants a caller the permissions its <c>permission</c> claims name.</summary>
public sealed class ClaimsAuthorizer : IPermissionAuthorizer
{
    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
        ValueTask.FromResult(caller.HasClaim("permission", permission));
}
