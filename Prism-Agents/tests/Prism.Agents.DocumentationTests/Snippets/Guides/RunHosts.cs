using System.Security.Claims;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents.Events;
using Prism.Agents.PrismWorkflow;
using Prism.Agents.Runs;
using Prism.Agents.Stores.PostgreSql;

namespace Prism.Agents.DocumentationTests.Snippets.Guides;

// The code of docs/guides/run-hosts.md.
internal static class RunHosts
{
    public static void InProcess(HostApplicationBuilder builder)
    {
        #region in-process
        // The in-process host is the default: nothing to add.
        builder.Services.AddPrismAgents(builder.Configuration, o => o.Tenancy.SingleTenant());
        #endregion
    }

    public static void Durable(HostApplicationBuilder builder, Action<IServiceCollection> workflowStores)
    {
        #region durable
        builder.Services.AddPrismAgents(builder.Configuration)
            .AddPostgreSqlStores(builder.Configuration)
            .UsePrismWorkflowHost(builder.Configuration, host => host
                .ConfigureServices(workflowStores)
                .RunBackgroundServices(RunHostRole.All));
        #endregion
    }

    public static async Task StreamAsync(IAgentRunner runner, CancellationToken ct)
    {
        #region stream
        await foreach (var e in runner.RunStreamingAsync(new RunRequest
        {
            Agent = "support",
            Input = [new(ChatRole.User, "Where is order 42?")],
        }, ct))
        {
            switch (e)
            {
                case ContentDeltaEvent delta:
                    Console.Write(delta.Text);
                    break;
                case ToolStartedEvent tool:
                    Console.WriteLine($"[calling {tool.Tool}]");
                    break;
                case RunEndedEvent ended:
                    Console.WriteLine($"[{ended.Status}, {ended.Usage.TotalTokens} tokens, cost {ended.Cost} {ended.Currency}]");
                    break;
            }
        }
        #endregion
    }

    public static async Task<RunResult> HandleAsync(IAgentRunner runner, CancellationToken ct)
    {
        #region handle
        var handle = await runner.StartAsync(new RunRequest
        {
            Agent = "support",
            Input = [new(ChatRole.User, "Summarise last month's tickets.")],
            IdempotencyKey = "summary-2026-11",
        }, ct);

        // Later, or in another request: attach to the run by its id and read its events from a sequence.
        var again = await runner.AttachAsync(handle.Tenant, handle.Id, ct);
        await foreach (var e in again.ReadEventsAsync(afterSequence: 0, ct))
        {
            Console.WriteLine($"{e.Sequence} {e.Type}");
        }

        var result = await again.WaitAsync(ct);
        #endregion
        return result;
    }

    public static async Task ControlAsync(IRunControl control, ClaimsPrincipal caller, RunId run, CancellationToken ct)
    {
        #region control
        await control.SuspendAsync(caller, run, "Paused for maintenance.", ct);   // needs runs.suspend
        await control.ResumeAsync(caller, run, "Maintenance done.", ct);          // needs runs.suspend
        await control.CancelAsync(caller, run, "No longer needed.", ct);          // needs runs.cancel
        #endregion
    }
}
