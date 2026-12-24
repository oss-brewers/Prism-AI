using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents.Definition;
using Prism.Agents.Runs;
using Prism.Agents.Tools;
using Prism.Gateway;

namespace Prism.Agents.DocumentationTests.Snippets.Guides;

// The code of docs/guides/defining-agents.md.
internal static class DefiningAgents
{
    public static void InCode(HostApplicationBuilder builder)
    {
        #region in-code
        builder.Services.AddPrismGateway(builder.Configuration).AddAnthropic();
        builder.Services.AddPrismAgents(builder.Configuration)
            .AddAgent("support", agent => agent
                .WithDescription("Answers customers about their orders.")
                .WithInstructions("You help customers with their orders. Answer briefly and politely.")
                .UseModel("anthropic/claude-sonnet-5-5")
                .WithFallback("anthropic/claude-haiku-5-5")
                .WithParameters(p => p with { Temperature = 0.2f, MaxOutputTokens = 800 })
                .WithLimits(l => l with { MaxSteps = 10, MaxCost = 0.50m, MaxActiveTime = TimeSpan.FromMinutes(2) })
                .AddTool(ToolFunctions.Create(OrderStatus, "order_status"), ToolRisk.ReadOnly));
        #endregion
    }

    public static AgentDefinition Built()
    {
        #region built
        var definition = new AgentBuilder("support")
            .WithInstructions("You help customers with their orders.")
            .UseModel("anthropic/claude-sonnet-5-5")
            .WithVersion("2026-12-01")
            .Build();
        #endregion
        return definition;
    }

    public static void Structured(PrismAgentsBuilder agents)
    {
        #region structured
        agents.AddAgent("triage", agent => agent
            .WithInstructions("Classify the customer's message.")
            .UseModel("anthropic/claude-sonnet-5-5")
            .WithOutput<Triage>());
        #endregion
    }

    #region structured-type
    public sealed record Triage(
        [property: Description("One of: billing, delivery, other.")] string Category,
        [property: Description("How urgent it is, from 1 to 5.")] int Urgency);
    #endregion

    public static async Task<Triage?> ReadStructuredAsync(IAgentRunner runner, CancellationToken ct)
    {
        #region structured-read
        var result = await runner.RunAsync(new RunRequest
        {
            Agent = "triage",
            Input = [new(ChatRole.User, "My parcel is three weeks late and nobody answers.")],
        }, ct);
        var triage = result.StructuredOutput?.Deserialize<Triage>();
        #endregion
        return triage;
    }

    public static void Declarative(HostApplicationBuilder builder)
    {
        #region declarative
        builder.Services.AddPrismAgents(builder.Configuration)
            .AddNamedTool(ToolFunctions.Create(OrderStatus, "order_status"), ToolRisk.ReadOnly)
            .AddDeclarativeAgents();
        #endregion
    }

    public static async Task<RunResult> OverrideAsync(IAgentRunner runner, CancellationToken ct)
    {
        #region per-run
        var result = await runner.RunAsync(new RunRequest
        {
            Agent = "support",
            AgentVersion = "2026-12-01",
            Input = [new(ChatRole.User, "Where is order 42?")],
            Parameters = new ModelParameters { Temperature = 0 },
            Limits = RunLimits.Default with { MaxSteps = 5 },
        }, ct);
        #endregion
        return result;
    }

    [Description("Gets the status of an order.")]
    private static string OrderStatus([Description("The order number.")] string order) => $"Order {order} is on its way.";

}
