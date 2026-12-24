// Durable approvals on Prism AI Workflow (design 08, sections 3 and 4). Each run is an instance of Prism AI Workflow; a call of refund_order
// parks it in Prism AI Workflow's approval store, so the wait outlives the process that started it, and any process of the deployment can
// decide it: a reviewer reads the tenant's approval queue and decides through IRunControl, which checks approvals.decide.
//
//   dotnet run                                       in memory, one process: start, park, decide from the queue, finish
//   dotnet run -- migrate --owner "<owner conn>"     on PostgreSQL: create the schemas prism_agents and prism_workflow
//   dotnet run -- start --connection "<app conn>"    a first process starts a run and stops while it waits
//   dotnet run -- decide --connection "<app conn>"   a second process approves it from the queue, and the run finishes there
//
// With no key a scripted model answers (Offline.cs); across two processes each answers its own part of the conversation.
using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents;
using Prism.Agents.Approvals;
using Prism.Agents.Hosting;
using Prism.Agents.PrismWorkflow;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Tools;
using Prism.Gateway;
using Prism.Gateway.Testing;
using Prism.Workflows.Messaging.PostgreSql;
using Prism.Workflows.Stores.PostgreSql;

var command = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal)) ?? "demo";
var lead = ClaimsAuthorizer.Caller("lead", Permissions.ApprovalsDecide, Permissions.RunsRead, Permissions.RunsReadContent);
using var patience = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var ct = patience.Token;

switch (command)
{
    case "demo":
        {
            using var host = await StartHostAsync(args, null, Offline.Call("refund_order", new { order = "42", amount = 25.00 }), Offline.Answer($"Order 42: {Offline.ToolResult}"));
            await StartRunAsync(host);
            await DecideAsync(host);
            await host.StopAsync(ct);
            return 0;
        }

    case "migrate":
        {
            var owner = Option(args, "--owner");
            // A local database without TLS is allowed as the host's setting allows it (design 09, section 11).
            var agents = await MigrationRunner.MigrateAsync(owner, DateTimeOffset.UtcNow, upTo: null, allowInsecureTransport: args.Contains("--allow-insecure-transport"), ct);
            Console.WriteLine($"prism_agents: {agents.Applied.Count} script(s) applied, schema {agents.Version}");
            // Prism AI Workflow's schema, through the run host's migration seam, as `prism-agents migrate` runs it for a host's composition.
            var services = new ServiceCollection();
            services.AddPrismAgents().UsePrismWorkflowHost(h => h.MigrateSchemaWith(async (connection, token) => (await new WorkflowMigrator(connection).MigrateAsync(token)).Applied));
            await using var provider = services.BuildServiceProvider();
            foreach (var migration in provider.GetServices<ISchemaMigration>())
            {
                Console.WriteLine($"{migration.Component}: {(await migration.MigrateAsync(owner, ct)).Count} script(s) applied");
            }

            return 0;
        }

    case "start":
        {
            using var host = await StartHostAsync(args, Option(args, "--connection"), Offline.Call("refund_order", new { order = "42", amount = 25.00 }));
            await StartRunAsync(host);
            await host.StopAsync(ct);
            Console.WriteLine("This process has stopped; the run waits in the database.");
            return 0;
        }

    case "decide":
        {
            using var host = await StartHostAsync(args, Option(args, "--connection"), Offline.Answer($"Order 42: {Offline.ToolResult}"));
            await DecideAsync(host);
            await host.StopAsync(ct);
            return 0;
        }

    default:
        Console.Error.WriteLine($"Unknown command '{command}': use migrate, start or decide, or none for the in-memory demonstration.");
        return 2;
}

// The application: the agent and its tool, Prism AI Workflow as the run host, and PostgreSQL for both when a connection is given.
async Task<IHost> StartHostAsync(string[] arguments, string? connection, params ScriptedResponse[] script)
{
    var builder = Host.CreateApplicationBuilder(arguments);
    builder.Services.AddPrismGateway(builder.Configuration).AddAnthropic().UseScriptedModelWhenNoKey(builder.Configuration, "claude-sonnet-5-5", script);
    builder.Services.AddSingleton<IPermissionAuthorizer, ClaimsAuthorizer>();
    var agents = builder.Services.AddPrismAgents(builder.Configuration, o => o.Tenancy.SingleTenant())
        .AddAgent("support", agent => agent
            .UseModel("anthropic/claude-sonnet-5-5")
            .WithInstructions("You refund orders when the customer asks. Call refund_order once per request.")
            .AddTool(AIFunctionFactory.Create(Refund, "refund_order"), ToolRisk.StateChanging)
            .RequireApproval(rule => rule.ForTool("refund_order").AssignTo("user:lead").ExpiresAfter(TimeSpan.FromDays(2))));
    if (connection is null)
    {
        agents.UsePrismWorkflowHost(builder.Configuration);
    }
    else
    {
        agents.AddPostgreSqlStores(builder.Configuration, o => o.ConnectionString = connection);
        agents.UsePrismWorkflowHost(builder.Configuration, h => h.ConfigureServices(s => s.AddPostgreSqlStores(connection).AddPostgreSqlMessaging()));
    }

    var host = builder.Build();
    await host.StartAsync(ct);
    return host;
}

// A customer asks for a refund; the run parks at the call that needs a lead's approval.
async Task StartRunAsync(IHost host)
{
    var runner = host.Services.GetRequiredService<IAgentRunner>();
    var handle = await runner.StartAsync(new RunRequest { Agent = "support", Input = [new(ChatRole.User, "Please refund order 42; it arrived broken.")] }, ct);
    var runHost = host.Services.GetRequiredService<IRunHost>();
    while (await runHost.GetStateAsync(handle.Tenant, handle.Id, ct) is not { Status: RunStatus.WaitingForApproval, Pending.Count: > 0 })
    {
        await Task.Delay(100, ct);
    }

    Console.WriteLine($"Run {handle.Id} waits for a lead's approval.");
}

// A lead reads the tenant's approval queue and approves each request; each run then finishes in this process.
async Task DecideAsync(IHost host)
{
    var queue = host.Services.GetRequiredService<IApprovalQueue>();
    var control = host.Services.GetRequiredService<IRunControl>();
    var runner = host.Services.GetRequiredService<IAgentRunner>();
    IReadOnlyList<ApprovalQueueItem> pending;
    while ((pending = await queue.ListAsync(lead, 20, ct)).Count == 0)
    {
        await Task.Delay(100, ct);
    }

    foreach (var item in pending)
    {
        var spec = await control.GetApprovalRequestAsync(lead, item.Run, item.RequestId, ct);
        Console.WriteLine($"In the queue: {item.Tool} {JsonSerializer.Serialize(spec!.Arguments)} for run {item.Run}, assigned to {string.Join(", ", item.Assignees)}");
        await control.DecideAsync(lead, item.Run, item.RequestId, ApprovalOutcome.Approve("lead"), ct);
        Console.WriteLine("  approved by lead");
        var result = await (await runner.AttachAsync(item.Tenant, item.Run, ct)).WaitAsync(ct);
        Console.WriteLine($"  {result.Status}: {result.Output}");
    }
}

static string Option(string[] arguments, string name)
{
    var at = Array.IndexOf(arguments, name);
    return at >= 0 && at + 1 < arguments.Length ? arguments[at + 1] : throw new ArgumentException($"The command needs {name} \"<connection string>\".");
}

[Description("Refunds an order.")]
static string Refund([Description("The order number.")] string order, [Description("The amount.")] decimal amount) => $"refunded {amount:0.00}.";
