using System.Collections;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Storage;
using PrismRag.AI.Canvas;
using PrismRag.Knowledge.Contracts;

namespace PrismRag.Parity.Tests.Infrastructure;

/// <summary>
/// The platform's own internal code that the parity suite records, reached by reflection so that the fixed point is
/// recorded without a change to it: the built-in pipeline resolver and the record mapper of the Ingestion module, the
/// default parsing mode of the Knowledge module, and the completion service's projection of a model's output. The
/// packages that replace this code switch the paths under test to the new code, and this class goes with the old.
/// </summary>
internal static class PlatformInternals
{
    private static readonly Assembly _ingestion = typeof(Ingestion.IngestionModule).Assembly;
    private static readonly Assembly _knowledge = typeof(Knowledge.KnowledgeModule).Assembly;
    private static readonly Assembly _conversations = typeof(Conversations.ConversationsModule).Assembly;

    /// <summary>The parsing mode a dataset of the template starts with (<c>ParsingModeDefaults.For</c>).</summary>
    public static ParsingMode DefaultMode(string template) =>
        (ParsingMode)Static(_knowledge, "PrismRag.Knowledge.Domain.ParsingModeDefaults", "For", template)!;

    /// <summary>The built-in pipeline of a parsing mode, its nodes' settings filled (<c>BuiltInPipelineResolver.Resolve</c>); null when its template has none.</summary>
    public static CanvasDocument? ResolveBuiltIn(ParsingMode mode) =>
        (CanvasDocument?)Static(_ingestion, "PrismRag.Ingestion.Pipeline.BuiltInPipelineResolver", "Resolve", Configuration(mode));

    /// <summary>A canvas run as a dataset's custom pipeline, its empty nodes given the mode's settings (<c>BuiltInPipelineResolver.Custom</c>).</summary>
    public static CanvasDocument ResolveCustom(CanvasDocument document, ParsingMode mode) =>
        (CanvasDocument)Static(_ingestion, "PrismRag.Ingestion.Pipeline.BuiltInPipelineResolver", "Custom", document, Configuration(mode))!;

    /// <summary>The search record of a chunk, as the indexer writes it (<c>IndexRecordMapper.Map</c>).</summary>
    public static IndexRecord MapRecord(Chunk chunk, float[] vector, DocumentIndexContext document, int generation, DateTimeOffset now) =>
        (IndexRecord)Static(_ingestion, "PrismRag.Ingestion.Indexing.IndexRecordMapper", "Map", chunk, vector, document, generation, now)!;

    /// <summary>
    /// A parsed document within the run's image limits, as the parser stage applies them (<c>ImageAssetStore</c>, with
    /// the default <c>ImageLimits</c>).
    /// </summary>
    public static async Task<ParsedDocument> ApplyImageLimitsAsync(IBlobStore blobs, ParsedDocument parsed, CancellationToken cancellationToken)
    {
        var limits = Activator.CreateInstance(_ingestion.GetType("PrismRag.Ingestion.Pipeline.ImageLimits", throwOnError: true)!)!;
        var type = _ingestion.GetType("PrismRag.Ingestion.Pipeline.ImageAssetStore", throwOnError: true)!;
        var store = Activator.CreateInstance(type, blobs, limits)!;
        return await ((Task<ParsedDocument>)type.GetMethod("ApplyAsync")!.Invoke(store, [parsed, cancellationToken])!).ConfigureAwait(false);
    }

    /// <summary>
    /// The answer text the completion service keeps of a model's streamed output: each piece projected by its
    /// <c>CompletionEventProjector</c>, which cleans it, and the whole read back as the projector's text.
    /// </summary>
    public static string ProjectAnswer(IEnumerable<string> pieces)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        var type = _conversations.GetType("PrismRag.Conversations.Completions.CompletionEventProjector", throwOnError: true)!;
        var projector = Activator.CreateInstance(type)!;
        var project = type.GetMethod("Project", [typeof(AgentResponseUpdate)])!;
        foreach (var piece in pieces)
        {
            var update = new AgentResponseUpdate(ChatRole.Assistant, [new TextContent(piece)]);
            foreach (var unused in (IEnumerable)project.Invoke(projector, [update])!)
            {
                // The events are what the client is sent; the text the projector keeps is what is cited.
            }
        }

        return (string)type.GetProperty("Text")!.GetValue(projector)!;
    }

    private static object Configuration(ParsingMode mode)
    {
        var type = _ingestion.GetType("PrismRag.Ingestion.Domain.EffectiveConfiguration", throwOnError: true)!;
        return Activator.CreateInstance(type, mode)!;
    }

    private static object? Static(Assembly assembly, string typeName, string method, params object[] arguments)
    {
        var type = assembly.GetType(typeName, throwOnError: true)!;
        var candidates = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(candidate => candidate.Name == method && candidate.GetParameters().Length == arguments.Length)
            .ToList();
        var target = candidates.Count == 1 ? candidates[0] : throw new InvalidOperationException($"{typeName}.{method} with {arguments.Length} parameters is not one method.");
        try
        {
            return target.Invoke(null, arguments);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }
}
