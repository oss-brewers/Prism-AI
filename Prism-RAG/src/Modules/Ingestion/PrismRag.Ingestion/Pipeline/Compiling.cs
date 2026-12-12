using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Tenancy;

namespace PrismRag.Ingestion.Pipeline;

/// <summary>
/// The Compiler node of a pipeline (design document 05, section 13; FR-KC-020): after the chunker and the transformer,
/// it hands the document's chunks to the Compilation module, which compiles the template group's document-scope kinds at
/// once and queues its dataset-scope kinds for the scheduler. The records the compilers return (summaries, tree nodes,
/// claims) are added to the chunks, so that the Indexer writes them with the same generation. A test run compiles
/// nothing: its sample belongs to no dataset.
/// </summary>
internal sealed class CompilerNodeFactory() : PipelineNodeFactory(PipelineNodeTypes.Compiler, "Compiler", NodeCategory.Ingestion, Schema)
{
    /// <summary>The file name of the compiled chunks' stage result.</summary>
    public const string ResultName = "chunks.jsonl";

    /// <summary>The schema of the node's settings.</summary>
    public static JsonSchemaDocument Schema { get; } = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "templateGroup":{"type":"string","title":"Template group","description":"The id of the compilation template group whose kinds this pipeline compiles"},
          "chatModel":{"type":"string","title":"Chat model","description":"model@instance@provider; the workspace's default chat model when not set"}
        },"required":["templateGroup"],"additionalProperties":false}
        """);

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public override ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(context);
        return new CompilerStageExecutor(context.ExecutorId, node, context.Services);
    }

    /// <summary>The template group a node's settings name, or null when they name none that is valid.</summary>
    public static Guid? TemplateGroup(JsonElement config) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty("templateGroup", out var value) && value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var group)
            ? group
            : null;

    /// <summary>The chat model a node's settings name, or null for the workspace's default.</summary>
    public static string? ChatModel(JsonElement config) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty("chatModel", out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } model
            ? model
            : null;

    /// <summary>The executor of the stage: reads the chunks, asks for the document's compilation, and adds its records.</summary>
    internal sealed class CompilerStageExecutor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node.Id, timeProvider: services.GetService<TimeProvider>(), steps: services.GetService<RunStepCounter>())
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var context = execution.Context;
            var handoff = await StageHandoff.ReadAsync(context, cancellationToken).ConfigureAwait(false);
            if (handoff.Chunks is null)
            {
                throw new PermanentPortException("The compiler comes after a chunker, which left no chunks.");
            }

            if (handoff.Test)
            {
                await handoff.WriteAsync(context, cancellationToken).ConfigureAwait(false);
                return NodeResult.Default;
            }

            var group = TemplateGroup(node.Config) ?? throw new PermanentPortException("The compiler names no template group.");
            var workspace = WorkspaceScope.CurrentWorkspace ?? throw new InvalidOperationException("A pipeline runs in a workspace scope.");
            var store = new StageResultStore(services.GetRequiredService<IBlobStore>());
            var chunks = ChunkerNodeFactory.ReadChunks(await store.ReadAsync(BlobKey.Parse(handoff.Chunks), handoff.ChunksHash, cancellationToken).ConfigureAwait(false)).ToList();

            DocumentCompilationOutcome outcome;
            await using (var scope = services.CreateAsyncScope())
            {
                var provider = scope.ServiceProvider;
                var compilation = provider.GetService<IDocumentCompilation>()
                    ?? throw new PermanentPortException("The pipeline has a compiler, and this host has no Compilation module.");
                var document = await provider.GetRequiredService<Knowledge.Contracts.IDocumentLifecycle>().IndexContextAsync(handoff.Document, cancellationToken).ConfigureAwait(false)
                    ?? throw new PermanentPortException($"The document {handoff.Document} does not exist any more.");
                var request = new DocumentCompilationRequest(workspace, document.Dataset, handoff.Document, document.Name, handoff.Generation, group, chunks) { ChatModel = ChatModel(node.Config) };
                var result = await compilation.CompileAsync(request, cancellationToken).ConfigureAwait(false);
                outcome = result.IsSuccess ? result.Value : throw new PermanentPortException(result.Error.Message);
            }

            if (outcome.Records.Count == 0)
            {
                await (handoff with { Warnings = [.. handoff.Warnings, .. outcome.Warnings] }).WriteAsync(context, cancellationToken).ConfigureAwait(false);
                return NodeResult.Default;
            }

            // The records go with the chunks into the generation the Indexer writes; the file is the generation's own.
            using var lines = new MemoryStream();
            foreach (var chunk in chunks.Concat(outcome.Records))
            {
                await JsonSerializer.SerializeAsync(lines, chunk, _json, cancellationToken).ConfigureAwait(false);
                lines.WriteByte((byte)'\n');
            }

            var key = StageResultStore.Key(handoff.ChunksHash ?? string.Empty, "compiler", handoff.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture), node.Config.GetRawText());
            var location = StageResultStore.Location(workspace, handoff.Document, "compile", key, ResultName);
            var hash = await store.WriteAsync(location, lines.ToArray(), cancellationToken).ConfigureAwait(false);
            await (handoff with
            {
                Unenriched = handoff.Unenriched ?? handoff.Chunks,
                Chunks = location.ToString(),
                ChunksHash = hash,
                Warnings = [.. handoff.Warnings, .. outcome.Warnings],
            }).WriteAsync(context, cancellationToken).ConfigureAwait(false);
            return NodeResult.Default;
        }
    }
}
