using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents;
using Prism.Agents.Knowledge;
using Prism.Agents.Tools;

namespace Prism.Studio.Nodes.Context.Knowledge;

/// <summary>An agent's knowledge as a tool the model calls (the plan's mode <c>tools</c>): one read-only tool that retrieves passages of the layer's
/// datasets for a question the model writes, with the pinned retrieval template, as the run's principal. Its passages are numbered in the run's
/// source registry like the provider's, so the model cites them alike.</summary>
public sealed class KnowledgeToolProvider : IToolProvider
{
    private readonly KnowledgeRuntime _runtime;
    private readonly ToolDescriptor _descriptor;

    /// <summary>Creates the provider.</summary>
    /// <param name="runtime">What knowledge shares at run time.</param>
    /// <param name="knowledge">The layer, as the plan names it.</param>
    /// <param name="tool">The tool's name, unique in the agent.</param>
    public KnowledgeToolProvider(KnowledgeRuntime runtime, KnowledgeBinding knowledge, string tool)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tool);
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        Knowledge = knowledge ?? throw new ArgumentNullException(nameof(knowledge));
        _descriptor = new ToolDescriptor
        {
            Name = tool,
            Description = "Searches the documents of the agent's knowledge for passages that answer a question, best first, each numbered for citing.",
            ParameterSchema = JsonElement.Parse("""
                {"type":"object","properties":{"question":{"type":"string","description":"What to look for."},"top_n":{"type":"integer","minimum":1,"maximum":50,"description":"How many passages, 1 to 50."}},"required":["question"]}
                """),
            Risk = ToolRisk.ReadOnly,
            Retry = ToolRetryPolicy.None,
            ParallelSafe = true,
        };
    }

    /// <summary>The layer, as the plan names it.</summary>
    public KnowledgeBinding Knowledge { get; }

    /// <inheritdoc />
    public string Name => "studio-" + _descriptor.Name;

    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() => [_descriptor];

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AIFunction>> CreateToolsAsync(ToolActivationContext context, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<AIFunction>>([new KnowledgeFunction(_runtime, Knowledge, _descriptor)]);

    /// <summary>The tool as the tool pipeline invokes it.</summary>
    private sealed class KnowledgeFunction(KnowledgeRuntime runtime, KnowledgeBinding knowledge, ToolDescriptor descriptor) : AIFunction
    {
        public override string Name => descriptor.Name;

        public override string Description => descriptor.Description;

        public override JsonElement JsonSchema => descriptor.ParameterSchema;

        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            var context = ToolContext.From(arguments)
                          ?? throw new InvalidOperationException($"The tool '{Name}' is invoked by the tool pipeline, which binds the call's context; it had none.");
            var question = arguments.TryGetValue("question", out var q) ? Text(q) : null;
            if (string.IsNullOrWhiteSpace(question))
            {
                throw new ToolException("Give the question to search the documents for.", AgentErrorCodes.ToolArgumentsInvalid);
            }

            var top = arguments.TryGetValue("top_n", out var n) ? Number(n) : null;
            var registry = context.Services.GetService<ISourceRegistries>() is { } registries
                ? await registries.OpenAsync(context.Tenant, context.Run, context.Step, cancellationToken)
                : null;
            KnowledgeFound found;
            try
            {
                found = await runtime.RetrieveAsync(knowledge, question, top is { } t ? Math.Clamp(t, 1, 50) : null,
                    new RetrievalCall(context.Tenant, context.Run, context.User?.Id, registry, Name, context.CallId), cancellationToken);
            }
            catch (KnowledgeUnavailableException failure)
            {
                throw new ToolException(knowledge.OnFailure == KnowledgeFailureMode.Say ? KnowledgeRuntime.SayUnavailable : failure.Error.Message,
                    AgentErrorCodes.KnowledgeUnavailable, failure);
            }

            var rows = new JsonArray();
            for (var i = 0; i < found.Passages.Count; i++)
            {
                var passage = found.Passages[i];
                rows.Add(new JsonObject
                {
                    ["number"] = found.Sources[i].Number,
                    ["document"] = passage.DocumentName ?? passage.Document,
                    ["pages"] = new JsonArray([.. passage.Pages.Select(p => (JsonNode)p)]),
                    ["text"] = passage.Text,
                });
            }

            return JsonSerializer.SerializeToElement(new JsonObject
            {
                ["passages"] = rows,
                ["instruction"] = found.Passages.Count == 0 ? "Nothing in the documents answers this question." : KnowledgeRuntime.CitationInstruction,
            });
        }

        // The pipeline has checked the arguments against the schema: a question is a string and a number of passages an integer.
        private static string? Text(object? value) => value is JsonElement { ValueKind: JsonValueKind.String } e ? e.GetString() : value?.ToString();

        private static int? Number(object? value) => value switch
        {
            JsonElement { ValueKind: JsonValueKind.Number } e when e.TryGetInt32(out var i) => i,
            IConvertible c and not string => c.ToInt32(System.Globalization.CultureInfo.InvariantCulture),
            _ => null,
        };
    }
}
