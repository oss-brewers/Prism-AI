using System.Collections.Frozen;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.AI.Agents;
using PrismRag.AI.Canvas;

namespace PrismRag.Plugins.Nodes;

/// <summary>
/// The trivial built-in tools (FR-TOOL-001): <c>current_time</c>, the date and time in a time zone, and
/// <c>calculator</c>, the value of an arithmetic expression.
/// </summary>
/// <param name="timeProvider">The clock.</param>
public sealed class BuiltInToolProvider(TimeProvider timeProvider) : IAgentToolProvider
{
    /// <summary>The time tool's name.</summary>
    public const string TimeTool = "current_time";

    /// <summary>The calculator's name.</summary>
    public const string CalculatorTool = "calculator";

    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() =>
    [
        new ToolDescriptor
        {
            Name = TimeTool,
            Description = "Gives the current date and time, in UTC or in a time zone such as Europe/Paris.",
            ParameterSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"timeZone":{"type":"string","description":"An IANA time zone; UTC when none is given."}}}"""),
        },
        new ToolDescriptor
        {
            Name = CalculatorTool,
            Description = "Works out an arithmetic expression with + - * / % ^ and parentheses.",
            ParameterSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"expression":{"type":"string"}},"required":["expression"]}"""),
        },
    ];

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken) => new(
    [
        AIFunctionFactory.Create(([Description("An IANA time zone; UTC when none is given.")] string? timeZone) => Now(timeZone), new AIFunctionFactoryOptions { Name = TimeTool, Description = "Gives the current date and time, in UTC or in a time zone such as Europe/Paris." }),
        AIFunctionFactory.Create(([Description("The expression.")] string expression) => Calculate(expression), new AIFunctionFactoryOptions { Name = CalculatorTool, Description = "Works out an arithmetic expression with + - * / % ^ and parentheses." }),
    ]);

    /// <summary>The current time in a time zone, as ISO 8601 with its offset, or why the zone is not known.</summary>
    public string Now(string? timeZone)
    {
        var now = timeProvider.GetUtcNow();
        if (string.IsNullOrWhiteSpace(timeZone))
        {
            return now.ToString("O", CultureInfo.InvariantCulture);
        }

        return TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? TimeZoneInfo.ConvertTime(now, zone).ToString("O", CultureInfo.InvariantCulture)
            : $"'{timeZone}' is not a time zone this host knows.";
    }

    /// <summary>The value of an arithmetic expression, or why it has none.</summary>
    public static string Calculate(string expression)
    {
        try
        {
            var value = new Calculator(expression ?? string.Empty).Evaluate();
            return double.IsFinite(value) ? value.ToString("G15", CultureInfo.InvariantCulture) : "The expression has no finite value.";
        }
        catch (FormatException failure)
        {
            return failure.Message;
        }
    }

    // A recursive-descent reader of + - * / % ^, unary signs, parentheses and decimal numbers.
    private sealed class Calculator(string text)
    {
        private int _at;

        public double Evaluate()
        {
            var value = Sum();
            Skip();
            return _at == text.Length ? value : throw new FormatException($"Unexpected '{text[_at]}' at {_at + 1}.");
        }

        private double Sum()
        {
            var value = Product();
            while (Next('+', '-') is { } op)
            {
                value = op == '+' ? value + Product() : value - Product();
            }

            return value;
        }

        private double Product()
        {
            var value = Power();
            while (Next('*', '/', '%') is { } op)
            {
                var right = Power();
                value = op switch
                {
                    '*' => value * right,
                    '/' => right == 0 ? throw new FormatException("Division by zero.") : value / right,
                    _ => right == 0 ? throw new FormatException("Division by zero.") : value % right,
                };
            }

            return value;
        }

        private double Power()
        {
            var value = Unary();
            return Next('^') is not null ? Math.Pow(value, Power()) : value;
        }

        private double Unary() => Next('+', '-') is { } sign ? (sign == '-' ? -Unary() : Unary()) : Atom();

        private double Atom()
        {
            Skip();
            if (Next('(') is not null)
            {
                var value = Sum();
                return Next(')') is not null ? value : throw new FormatException("A parenthesis is not closed.");
            }

            var start = _at;
            while (_at < text.Length && (char.IsAsciiDigit(text[_at]) || text[_at] == '.'))
            {
                _at++;
            }

            return start < _at && double.TryParse(text.AsSpan(start, _at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                ? number
                : throw new FormatException(_at < text.Length ? $"Unexpected '{text[_at]}' at {_at + 1}." : "The expression ends too soon.");
        }

        private char? Next(params char[] ops)
        {
            Skip();
            if (_at < text.Length && ops.Contains(text[_at]))
            {
                return text[_at++];
            }

            return null;
        }

        private void Skip()
        {
            while (_at < text.Length && char.IsWhiteSpace(text[_at]))
            {
                _at++;
            }
        }
    }
}

/// <summary>
/// Tool (FR-TOOL-001): calls one tool directly, with arguments that may reference variables, and writes its
/// <c>result</c>. A tool that needs approval suspends the run first; rejected, the node writes the rejection and goes on.
/// </summary>
public sealed class ToolNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = "tool",
    DisplayName = "Tool",
    Category = NodeCategory.Agent,
    Description = "Calls one tool with the arguments given.",
    ConfigSchema = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "tool":{"type":"string","title":"Tool","x-prismrag-resource":"tool"},
          "settings":{"type":"object","title":"Settings"},
          "arguments":{"type":"object","title":"Arguments"}
        },"required":["tool"]}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    OutputValues = [new NodeValue("result", NodeValueTypes.Any, "What the tool returned."), new NodeValue("approved", NodeValueTypes.Boolean, "False when its call was rejected.")],
    RequestPorts = [NodeRequestKinds.Approval],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "tool" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly IServiceProvider _services = services;

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var (function, arguments) = await ToolAsync(execution, cancellationToken).ConfigureAwait(false);
            if (function is ApprovalRequiredAIFunction)
            {
                return await execution.AskAsync(NodeRequestKinds.Approval, JsonSerializer.SerializeToElement(new { tools = new[] { new { name = function.Name, arguments } } }), cancellationToken).ConfigureAwait(false);
            }

            return await CallAsync(function, arguments, cancellationToken).ConfigureAwait(false);
        }

        protected override async ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken)
        {
            if (!(reply.TryGetProperty("approved", out var approved) && approved.ValueKind == JsonValueKind.True))
            {
                return NodeResult.WithOutputs(new { result = "The call was rejected.", approved = false });
            }

            var (function, arguments) = await ToolAsync(execution, cancellationToken).ConfigureAwait(false);
            return await CallAsync(function, arguments, cancellationToken).ConfigureAwait(false);
        }

        private static async Task<NodeResult> CallAsync(AIFunction function, JsonElement arguments, CancellationToken cancellationToken)
        {
            var named = new AIFunctionArguments(arguments.ValueKind == JsonValueKind.Object ? arguments.EnumerateObject().ToDictionary(argument => argument.Name, argument => (object?)argument.Value.Clone()) : []);
            var result = await function.InvokeAsync(named, cancellationToken).ConfigureAwait(false);
            return NodeResult.WithOutputs(new { result = result is JsonElement json ? json : JsonSerializer.SerializeToElement(result, AIJsonUtilities.DefaultOptions), approved = true });
        }

        private async Task<(AIFunction Function, JsonElement Arguments)> ToolAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var config = execution.Inputs;
            var name = Text(config, "tool") ?? string.Empty;
            await using var scope = ModelCalls.Scope(_services);
            var source = scope.ServiceProvider.GetService<IAgentToolSource>() ?? throw new NodeFailedException(ModelCalls.UnavailableCode, "This host has no tool framework to make tools.");
            var settings = config.TryGetProperty("settings", out var given) && given.ValueKind == JsonValueKind.Object ? given : ModelCalls.EmptyObject;
            var tools = await source.CreateAsync(new AgentToolRequest(ModelCalls.Workspace(execution), execution.Run?.Run, NodeId, [JsonSerializer.SerializeToElement(new { name, settings })]), cancellationToken).ConfigureAwait(false);
            var function = tools.OfType<AIFunction>().FirstOrDefault() ?? throw new NodeFailedException(ModelCalls.UnavailableCode, $"The tool '{name}' was not made.");
            return (function, config.TryGetProperty("arguments", out var arguments) ? arguments : ModelCalls.EmptyObject);
        }
    }
}
