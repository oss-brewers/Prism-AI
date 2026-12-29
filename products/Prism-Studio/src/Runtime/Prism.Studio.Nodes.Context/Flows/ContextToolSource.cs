using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Prism.Studio.Extensions;
using Prism.Studio.Nodes.Context.Knowledge;
using Prism.Studio.Planes;
using Prism.Studio.Plans;

namespace Prism.Studio.Nodes.Context.Flows;

/// <summary>
/// The tool source <c>context</c> (T10.6; L05, section 7): the retrieval tool of a context layer, for a <c>tool</c> node of a flow; an agent gets the
/// same through its <c>knowledge</c> attachment instead. Settings: the <c>binding</c>, the pinned <c>retrieval</c> template and the layer's
/// <c>datasets</c>. The tool takes a <c>question</c> and at most <c>top_n</c> passages, retrieves as the run's user or its app (never as Studio), and
/// answers the passages, numbered, with the instruction to cite them. It is read-only.
/// </summary>
public sealed class ContextToolSource(KnowledgeRuntime runtime) : IToolSource
{
    /// <summary>The source's kind.</summary>
    public const string SourceKind = "context";

    /// <inheritdoc />
    public string Kind => SourceKind;

    /// <inheritdoc />
    public JsonElement SettingsSchema { get; } = JsonElement.Parse("""
        { "type": "object", "required": ["binding", "datasets"], "properties": {
            "binding": { "type": "string", "minLength": 1 },
            "retrieval": { "type": "string" },
            "datasets": { "type": "array", "minItems": 1, "items": { "type": "string" } } } }
        """);

    /// <inheritdoc />
    public IReadOnlyList<string> Check(ToolPlan tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        var settings = tool.Source.Settings;
        var faults = new List<string>();
        if (ContextCalls.Text(settings, "binding") is not { Length: > 0 })
        {
            faults.Add("A context tool names its context binding.");
        }

        if (ContextCalls.Texts(settings, "datasets").Count == 0)
        {
            faults.Add("A context tool names the datasets it searches.");
        }

        return faults;
    }

    /// <inheritdoc />
    public ValueTask<AIFunction> CreateAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(activation);
        var settings = tool.Source.Settings;
        var knowledge = new KnowledgeBinding(ContextCalls.Text(settings, "binding") ?? string.Empty, ContextCalls.Text(settings, "retrieval"), ContextCalls.Texts(settings, "datasets"),
            KnowledgeFailureMode.Fail);
        return ValueTask.FromResult<AIFunction>(new RetrievalFunction(runtime, knowledge, tool.Descriptor, activation));
    }

    /// <inheritdoc />
    public async ValueTask<ToolTestResult> TestAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(activation);
        var binding = ContextCalls.Text(tool.Source.Settings, "binding") ?? string.Empty;
        try
        {
            var health = await runtime.Plane.CheckBindingAsync(new Principal(activation.Workspace, "studio:tool-test", PrincipalKind.Service), binding, ct);
            return new ToolTestResult(health.Reachable && health.Supported, health.Reachable ? $"The context binding '{binding}' answers." : $"The context binding '{binding}' does not answer.");
        }
        catch (PlaneException failure)
        {
            return new ToolTestResult(false, failure.Error.Message);
        }
    }

    /// <summary>The tool as a flow's tool node invokes it.</summary>
    private sealed class RetrievalFunction(KnowledgeRuntime runtime, KnowledgeBinding knowledge, ToolDescriptorPlan descriptor, ToolActivation activation) : AIFunction
    {
        public override string Name => descriptor.Name;

        public override string Description => descriptor.Description;

        public override JsonElement JsonSchema => descriptor.ParameterSchema;

        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            var question = arguments.TryGetValue("question", out var q) ? Text(q) : null;
            if (string.IsNullOrWhiteSpace(question))
            {
                throw new ArgumentException("Give the question to search the documents for.", nameof(arguments));
            }

            var top = arguments.TryGetValue("top_n", out var n) && Number(n) is { } t ? Math.Clamp(t, 1, 50) : (int?)null;
            var identity = await runtime.IdentityAsync(activation.Workspace, activation.Run, null, cancellationToken)
                           ?? throw new InvalidOperationException("The run acts for no one Prism-RAG knows: a context layer is read as the run's user or its app, never as Studio.");
            var datasets = KnowledgeRuntime.Scope(knowledge.Datasets, identity);
            var found = datasets.Count == 0 ? new ContextRetrieval([]) : await runtime.ReadableAsync(identity.Principal, knowledge, question, datasets, top, cancellationToken);
            var kept = found.Passages.Where(p => datasets.Contains(p.Dataset, StringComparer.Ordinal)).ToList();
            var rows = new JsonArray();
            for (var i = 0; i < kept.Count; i++)
            {
                rows.Add(new JsonObject
                {
                    ["number"] = i + 1,
                    ["document"] = kept[i].DocumentName ?? kept[i].Document,
                    ["pages"] = new JsonArray([.. kept[i].Pages.Select(p => (JsonNode)p)]),
                    ["text"] = kept[i].Text,
                });
            }

            return JsonSerializer.SerializeToElement(new JsonObject
            {
                ["passages"] = rows,
                ["instruction"] = kept.Count == 0 ? "Nothing in the documents answers this question." : KnowledgeRuntime.CitationInstruction,
            });
        }

        private static string? Text(object? value) => value is JsonElement { ValueKind: JsonValueKind.String } e ? e.GetString() : value?.ToString();

        private static int? Number(object? value) => value switch
        {
            JsonElement { ValueKind: JsonValueKind.Number } e when e.TryGetInt32(out var i) => i,
            int i => i,
            long l => (int)Math.Min(l, int.MaxValue),
            _ => null,
        };
    }
}
