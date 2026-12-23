using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Definition;

namespace Prism.Agents.Tests.Definition;

/// <summary>Definitions and tools that the tests of WP-1.1 and WP-1.2 share.</summary>
internal static class Agents
{
    public static AIFunction FindOrder { get; } = AIFunctionFactory.Create(([Description("The order number.")] string number) => $"order {number}", "find_order", "Finds an order by its number.");

    public static AIFunction Refund { get; } = AIFunctionFactory.Create((string number, decimal amount) => "refunded", "refund_order", "Refunds an order.");

    public static AgentBuilder Support(string name = "support") =>
        new AgentBuilder(name).WithInstructions("You resolve order problems. Be brief.").UseModel("scripted/helper");

    public static AIFunction WithSchema(string name, string schema) => new SchemaFunction(name, JsonElement.Parse(schema));

    public static AIFunction Declaring(string name, object? risk)
    {
        var function = new SchemaFunction(name, JsonElement.Parse("""{"type":"object","properties":{}}"""));
        if (risk is not null)
        {
            function.Properties[Tools.ToolDescriptor.RiskProperty] = risk;
        }

        return function;
    }

    private sealed class SchemaFunction(string name, JsonElement schema) : AIFunction
    {
        public Dictionary<string, object?> Properties { get; } = [];

        public override string Name => name;

        public override string Description => $"The tool {name}.";

        public override JsonElement JsonSchema => schema;

        public override IReadOnlyDictionary<string, object?> AdditionalProperties => Properties;

        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) => ValueTask.FromResult<object?>("ok");
    }
}
