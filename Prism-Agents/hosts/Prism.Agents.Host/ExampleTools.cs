using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.AI;
using Prism.Agents.Tools;

namespace Prism.Agents.Host;

/// <summary>The tools of the example agent of deploy/config/appsettings.Production.json: registered by name, so that configuration can name them
/// (design 06; WP-8.8: configuration names code, it never defines it). They answer from nothing but their arguments: they show the shape of a
/// read-only tool and of one that changes state behind an approval, not a real order system. A deployment replaces them with its own.</summary>
public static class ExampleTools
{
    /// <summary>The read-only tool's name.</summary>
    public const string OrderStatus = "order_status";

    /// <summary>The state-changing tool's name; the example agent's approval rule names it.</summary>
    public const string RefundOrder = "refund_order";

    /// <summary>Registers both tools by name.</summary>
    /// <param name="agents">The builder of <c>AddPrismAgents</c>.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddExampleTools(this PrismAgentsBuilder agents) => agents
        .AddNamedTool(AIFunctionFactory.Create(Status, OrderStatus), ToolRisk.ReadOnly)
        .AddNamedTool(AIFunctionFactory.Create(Refund, RefundOrder), ToolRisk.StateChanging);

    [Description("Tells where an order is.")]
    private static string Status([Description("The order's number.")] string order) =>
        $"Order {order} left the warehouse on Monday and arrives within three working days.";

    [Description("Refunds an amount of an order to the customer.")]
    private static string Refund([Description("The order's number.")] string order, [Description("The amount to refund.")] decimal amount) =>
        string.Create(CultureInfo.InvariantCulture, $"refunded {amount:0.00} for order {order}");
}
