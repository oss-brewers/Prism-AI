using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Prism.Agents.Guardrails;
using Prism.Studio.Canvas;
using Prism.Studio.Extensions;
using Prism.Studio.Nodes;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Plans;

namespace Prism.Studio.Samples.Extension;

/// <summary>The package's one entry point: its node type, its tool source and its guardrail.</summary>
public sealed class SamplePlugin : IStudioPlugin
{
    /// <summary>The package's identifier, which its node type names as its provider.</summary>
    public const string PackageId = "prism-studio-sample";

    /// <inheritdoc />
    public string Id => PackageId;

    /// <inheritdoc />
    public void Register(StudioPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddNode<WordCountNodeFactory>()
            .AddToolSource<ReverseToolSource>()
            .AddGuardrail<NoShoutingGuardrailFactory>();
    }
}

/// <summary><c>sample.word-count</c>: counts the words of a text and finds the longest; writes <c>words</c> and <c>longest</c>.</summary>
public sealed class WordCountNodeFactory : IDescribedNodeFactory
{
    /// <summary>The type's identifier.</summary>
    public const string Type = "sample.word-count";

    /// <inheritdoc />
    public string TypeId => Type;

    /// <inheritdoc />
    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = Type,
        DisplayName = "Word count",
        Category = "data",
        Description = "Counts the words of a text, and finds the longest.",
        Kinds = [CanvasKind.Flow],
        Provider = SamplePlugin.PackageId,
        ConfigSchema = JsonElement.Parse("""
            {"type":"object","required":["text"],"properties":{"text":{"type":"string","title":"Text","x-accepts":"template"}}}
            """),
        Inputs = [new NodePort("in", "any", AllowsMultiple: true)],
        Outputs = [new NodePort("default", "any")],
        OutputValues = [new NodeValue("words", "number"), new NodeValue("longest", "string")],
    };

    /// <inheritdoc />
    public Executor CreateExecutor(NodeDefinition node, NodeBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new WordCount(context.ExecutorId, node, context.Services);
    }

    /// <summary>The words of a text, split at white space.</summary>
    public static string[] Words(string text) => (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private sealed class WordCount(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var text = execution.Inputs.TryGetProperty("text", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
            var words = Words(text);
            var longest = words.OrderByDescending(w => w.Length).ThenBy(w => w, StringComparer.Ordinal).FirstOrDefault() ?? string.Empty;
            return ValueTask.FromResult(NodeResult.WithOutputs(new { words = words.Length, longest }));
        }
    }
}

/// <summary><c>sample_reverse</c>: tools that give their <c>text</c> argument back reversed. It needs no settings and no credential, and offers one
/// ready-made tool, <c>sample-reverse</c>.</summary>
public sealed class ReverseToolSource : IToolSource
{
    private static readonly ToolDescriptorPlan Reverse = new()
    {
        Name = "reverse_text",
        Description = "Gives a text back with its characters in the reverse order.",
        ParameterSchema = JsonElement.Parse("""{"type":"object","required":["text"],"properties":{"text":{"type":"string"}}}"""),
        Risk = "ReadOnly",
        TimeoutSeconds = 5,
    };

    /// <inheritdoc />
    public string Kind => "sample_reverse";

    /// <inheritdoc />
    public JsonElement SettingsSchema { get; } = JsonElement.Parse("""{"type":"object","properties":{}}""");

    /// <inheritdoc />
    public IReadOnlyList<BuiltinTool> BuiltIns { get; } = [new("sample-reverse", JsonElement.Parse("{}"), Reverse)];

    /// <inheritdoc />
    public ValueTask<AIFunction> CreateAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return ValueTask.FromResult<AIFunction>(new Function(tool.Descriptor));
    }

    /// <inheritdoc />
    public ValueTask<ToolTestResult> TestAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct) =>
        ValueTask.FromResult(new ToolTestResult(true, $"'{Reversed("Prism")}' is 'Prism' reversed."));

    /// <summary>A text reversed.</summary>
    public static string Reversed(string text) => new([.. (text ?? string.Empty).Reverse()]);

    private sealed class Function(ToolDescriptorPlan descriptor) : AIFunction
    {
        public override string Name => descriptor.Name;

        public override string Description => descriptor.Description;

        public override JsonElement JsonSchema => descriptor.ParameterSchema;

        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            var text = arguments.TryGetValue("text", out var value) ? value switch { JsonElement { ValueKind: JsonValueKind.String } e => e.GetString(), _ => value?.ToString() } : null;
            return ValueTask.FromResult<object?>(Reversed(text ?? string.Empty));
        }
    }
}

/// <summary><c>sample.no-shouting</c>: blocks a text of at least <c>minLetters</c> letters (12 by default) that are all capitals, at the input and the
/// output.</summary>
public sealed class NoShoutingGuardrailFactory : IGuardrailFactory
{
    /// <inheritdoc />
    public string Id => "sample.no-shouting";

    /// <inheritdoc />
    public string DisplayName => "No shouting";

    /// <inheritdoc />
    public JsonElement SettingsSchema { get; } = JsonElement.Parse("""{"type":"object","properties":{"minLetters":{"type":"integer","minimum":1}}}""");

    /// <inheritdoc />
    public IReadOnlyList<string> Stages { get; } = ["input", "output"];

    /// <inheritdoc />
    public object Create(JsonElement settings, GuardrailActivation activation)
    {
        ArgumentNullException.ThrowIfNull(activation);
        var least = settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("minLetters", out var given) && given.TryGetInt32(out var n) ? n : 12;
        return new Guardrail(activation.Id ?? Id, least);
    }

    /// <summary>Whether a text shouts: at least the letters given, and none of them in lower case.</summary>
    public static bool Shouts(string? text, int least)
    {
        var letters = (text ?? string.Empty).Where(char.IsLetter).ToList();
        return letters.Count >= least && letters.All(char.IsUpper);
    }

    private sealed class Guardrail(string id, int least) : IInputGuardrail, IOutputGuardrail
    {
        public string Id { get; } = id;

        public ValueTask<GuardrailVerdict> CheckAsync(InputGuardrailContext context, CancellationToken ct) =>
            ValueTask.FromResult(Verdict(context?.Text));

        public ValueTask<GuardrailVerdict> CheckAsync(OutputGuardrailContext context, CancellationToken ct) =>
            ValueTask.FromResult(Verdict(context?.Output));

        private GuardrailVerdict Verdict(string? text) => Shouts(text, least) ? new GuardrailVerdict.Block("The text is written all in capitals.") : GuardrailVerdict.Allowed;
    }
}
