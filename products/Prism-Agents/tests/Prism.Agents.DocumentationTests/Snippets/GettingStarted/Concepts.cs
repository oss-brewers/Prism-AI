using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents.Runs;

namespace Prism.Agents.DocumentationTests.Snippets.GettingStarted;

// The code of docs/getting-started/concepts.md. Each region is shown on the page; the documentation build compares them.
internal static class Concepts
{
    public static async Task<RunResult> RunOnceAsync(IHost host, CancellationToken ct)
    {
        #region run-once
        var runner = host.Services.GetRequiredService<IAgentRunner>();
        var result = await runner.RunAsync(new RunRequest
        {
            Agent = "helper",
            Input = [new(ChatRole.User, "What is the weather in Pune?")],
        }, ct);
        Console.WriteLine($"{result.Status}: {result.Output}");
        #endregion
        return result;
    }
}
