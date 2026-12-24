using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents.Runs;
using Prism.Gateway;
using Prism.Gateway.Providers;
using Prism.Gateway.Testing;

namespace Prism.Agents.DocumentationTests.Snippets.Guides;

// The code of docs/guides/models.md.
internal static class Models
{
    public static void Gateway(HostApplicationBuilder builder)
    {
        #region gateway
        // Prism Gateway in the same process, with the Anthropic provider and its connection "anthropic".
        builder.Services.AddPrismGateway(builder.Configuration).AddAnthropic();
        builder.Services.AddPrismAgents(builder.Configuration)
            .AddAgent("support", agent => agent
                .WithInstructions("You help customers with their orders.")
                .UseModel("anthropic/claude-sonnet-5-5")
                .WithFallback("anthropic/claude-haiku-5-5"));
        #endregion
    }

    public static void Route(PrismAgentsBuilder agents)
    {
        #region route
        // A route that the operator, or a tenant, defines in Prism Gateway: the gateway picks the model.
        agents.AddAgent("summariser", agent => agent
            .WithInstructions("You summarise documents.")
            .UseRoute("summaries"));
        #endregion
    }

    public static void Usage(RunResult result)
    {
        #region usage
        Console.WriteLine($"{result.Usage.InputTokens} in, {result.Usage.OutputTokens} out, {result.EstimatedCost} {result.Currency}");
        foreach (var call in result.ModelCalls)
        {
            Console.WriteLine($"step {call.Step}: {call.Model}, {call.Attempts} attempt(s)");
        }
        #endregion
    }

    public static void Scripted(HostApplicationBuilder builder)
    {
        #region scripted
        // A scripted model under the same connection and model names: no key, no network.
        var script = new ScriptedChatClient();
        script.Enqueue(ScriptedResponse.WithText("Order 42 is on its way."));
        var provider = new ScriptedModelProvider("anthropic");
        provider.SetChatClient("claude-sonnet-5-5", script);

        builder.Services.AddPrismGateway(builder.Configuration).AddModelProvider(provider);
        #endregion
    }
}
