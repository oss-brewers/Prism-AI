using System.ComponentModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Agents.Definition;
using Prism.Agents.Mcp;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.DocumentationTests.Snippets.Guides;

// The code of docs/guides/tools.md.
internal static class Tools
{
    #region host-function
    [Description("Refunds an order, in full or in part.")]
    public static string RefundOrder(
        [Description("The order number.")] string order,
        [Description("The amount to refund.")] decimal amount,
        ToolContext context)
    {
        // The model never sees or fills the context: the runtime passes it.
        context.Logger.LogInformation("Run {Run} refunds order {Order}.", context.Run, order);
        if (amount <= 0)
        {
            // The model reads this message as the call's result, and can try again.
            throw new ToolException("The amount must be more than zero.");
        }

        return $"Refunded {amount:0.00} on order {order} for {context.User?.Id.ToString() ?? "an anonymous user"}.";
    }
    #endregion

    public static void Register(PrismAgentsBuilder agents)
    {
        #region add-tools
        agents.AddAgent("support", agent => agent
            .WithInstructions("You help customers with their orders.")
            .UseModel("anthropic/claude-sonnet-5-5")
            .AddTool(ToolFunctions.Create(OrderStatus, "order_status"), ToolRisk.ReadOnly)
            .AddTool(ToolFunctions.Create(RefundOrder, "refund_order"), ToolRisk.StateChanging, tool =>
            {
                tool.Timeout = TimeSpan.FromSeconds(20);
                tool.ErrorsEndRun = false;
                tool.MaxResultBytes = 16 * 1024;
            }));
        #endregion
    }

    public static void BuiltIn(PrismAgentsBuilder agents)
    {
        #region built-in
        var builtIn = BuiltInTools.Create(t => t
            .AddHttpFetch(o => o.AllowedHosts.Add("docs.example.com"))
            .AddFileTools());

        agents.AddAgent("researcher", agent => agent
            .WithInstructions("You answer from the product documentation at docs.example.com.")
            .UseModel("anthropic/claude-sonnet-5-5")
            .AddTools(builtIn, BuiltInTools.HttpFetch, BuiltInTools.FileRead));
        #endregion
    }

    public static void Hosted(PrismAgentsBuilder agents)
    {
        #region hosted
        agents.AddAgent("analyst", agent => agent
            .WithInstructions("You look things up on the web when you need to.")
            .UseModel("anthropic/claude-sonnet-5-5")
            .EnableHostedTool(new HostedWebSearchTool()));
        #endregion
    }

    public static void Mcp(HostApplicationBuilder builder)
    {
        #region mcp-register
        builder.Services.AddPrismAgents(builder.Configuration)
            .AddMcpTools(builder.Configuration);
        builder.Services.AddSingleton<IAgentDefinitionSource, OrdersAgentSource>();
        #endregion
    }

    #region mcp-source
    // Builds the agent "orders" with the tools of the MCP server "orders" when the agent is looked up.
    internal sealed class OrdersAgentSource(McpConnectionPool pool) : IAgentDefinitionSource
    {
        private static readonly McpServerRegistration Orders = new()
        {
            Name = "orders",
            Transport = McpTransportKind.StreamableHttp,
            Url = new Uri("https://mcp.example.com/orders"),
            Headers = new Dictionary<string, string> { ["Authorization"] = "orders-mcp-token" },
            DefaultRisk = ToolRisk.ReadOnly,
            Tools = new Dictionary<string, McpToolSettings>
            {
                ["cancel_order"] = new(Risk: ToolRisk.Destructive, Timeout: TimeSpan.FromSeconds(30)),
            },
            PinnedToolsHash = "sha256:<the hash you reviewed>",
        };

        public async ValueTask<AgentDefinition?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct)
        {
            if (name != "orders")
            {
                return null;
            }

            var tools = await McpToolProvider.CreateAsync(Orders, pool, tenant, ct);
            return new AgentBuilder("orders")
                .WithInstructions("You look up and change orders with the orders tools.")
                .UseModel("anthropic/claude-sonnet-5-5")
                .AddTools(tools)
                .Build();
        }
    }
    #endregion

    public static string PinOf(McpToolProvider tools)
    {
        #region mcp-pin
        // The hash of the list the server gives now: review the tools, then store it as PinnedToolsHash.
        string pin = tools.ToolsHash;
        bool withheld = tools.Withheld; // true when the list differs from the stored pin
        #endregion
        return withheld ? string.Empty : pin;
    }

    [Description("Gets the status of an order.")]
    private static string OrderStatus([Description("The order number.")] string order) => $"Order {order} is on its way.";
}
