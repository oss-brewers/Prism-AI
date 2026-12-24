using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Definition;
using Prism.Agents.Protocols.A2A;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.DocumentationTests.Snippets.Guides;

// The code of docs/guides/a2a-preview.md.
internal static class A2A
{
    public static void Serve(WebApplication app)
    {
        #region serve
        // POST /a2a/support (JSON-RPC) and /a2a/support/.well-known/agent-card.json, behind your own authentication.
        app.MapA2AJsonRpc("support", "/a2a/support", o =>
        {
            o.Description = "Answers customers about their orders.";
            o.MaxWait = TimeSpan.FromSeconds(30);
        }).RequireAuthorization();
        #endregion
    }

    #region call-source
    // Gives the agent "planner" a remote agent as the tool "remote_pricing".
    internal sealed class PlannerSource(IServiceProvider services) : IAgentDefinitionSource
    {
        private static readonly A2AAgentRegistration Pricing = new()
        {
            Name = "remote_pricing",
            Url = new Uri("https://pricing.example.com/a2a/pricing"),
            Headers = new Dictionary<string, string> { ["Authorization"] = "pricing-a2a-token" },
            Risk = ToolRisk.ReadOnly,
            Timeout = TimeSpan.FromMinutes(1),
            MaxCostPerCall = 0.10m,
        };

        public async ValueTask<AgentDefinition?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct)
        {
            if (name != "planner")
            {
                return null;
            }

            var remote = await A2AAgentToolProvider.CreateAsync(Pricing, services, tenant, ct);
            return new AgentBuilder("planner")
                .WithInstructions("You plan orders. Ask remote_pricing for prices.")
                .UseModel("anthropic/claude-sonnet-5-5")
                .AddTools(remote)
                .Build();
        }
    }
    #endregion

    public static void Register(IServiceCollection services)
    {
        #region call-register
        services.AddSingleton<IAgentDefinitionSource, PlannerSource>();
        #endregion
    }
}
