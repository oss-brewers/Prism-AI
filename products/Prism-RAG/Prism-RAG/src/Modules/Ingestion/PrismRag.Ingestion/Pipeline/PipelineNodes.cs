using PrismRag.Abstractions.Models;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Storage;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Documents;
using PrismRag.Infrastructure.ParserHosting;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Contracts;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Pipeline;

/// <summary>A stage reported how far it is; for the run's timeline.</summary>
/// <param name="NodeId">The node.</param>
/// <param name="Stage">The stage.</param>
/// <param name="Fraction">How much of the stage is done, from 0 to 1.</param>
/// <param name="Message">What it is doing, if it says.</param>
internal sealed class StageProgressEvent(string NodeId, string Stage, double Fraction, string? Message) : WorkflowEvent(NodeId)
{
    public string NodeId { get; } = NodeId;

    public string Stage { get; } = Stage;

    public double Fraction { get; } = Fraction;

    public string? Message { get; } = Message;
}

/// <summary>What every pipeline node factory has: a descriptor of the ingestion category and validation by schema alone.</summary>
internal abstract class PipelineNodeFactory(string typeId, string displayName, NodeCategory category, JsonSchemaDocument schema) : IWorkflowNodeFactory
{
    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = typeId,
        DisplayName = displayName,
        Category = category,
        ConfigSchema = schema,
    };

    public virtual ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => ValidationOutcome.Valid;

    public abstract ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context);

    protected static string? Text(JsonElement config, string property) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>
/// Begin (design document 05, section 3): reads the run's input, starts the document's target generation
/// (<c>building</c>) and leaves the hand-off with the source's handle for the stages after it.
/// </summary>
internal sealed class BeginNodeFactory() : PipelineNodeFactory(PipelineNodeTypes.Begin, "Begin", NodeCategory.Ingestion, PipelineNodeSchemas.Begin)
{
    public override ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(context);
        return new BeginExecutor(context.ExecutorId, node.Id, context.Services);
    }

    private sealed class BeginExecutor(string executorId, string nodeId, IServiceProvider services) : NodeExecutor(executorId, nodeId, timeProvider: services.GetService<TimeProvider>(), steps: services.GetService<RunStepCounter>())
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var context = execution.Context;
            var input = await context.ReadStateAsync<JsonElement>(RunInputExecutor.StateKey, RunInputExecutor.StateScope, cancellationToken).ConfigureAwait(false);
            if (input.ValueKind == JsonValueKind.Object && input.TryGetProperty("test", out var sample) && sample.ValueKind == JsonValueKind.Object)
            {
                // A test run's sample is no document of a dataset: nothing of a dataset is touched (FR-ING-031).
                await PipelineTestSample.Read(sample, (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow()).WriteAsync(context, cancellationToken).ConfigureAwait(false);
                return NodeResult.Default;
            }

            if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty("document", out var documentValue) || !DocumentId.TryParse(documentValue.GetString(), out var documentId))
            {
                throw new PermanentPortException("The run names no document to ingest.");
            }

            var generation = input.TryGetProperty("generation", out var generationValue) ? generationValue.GetInt32() : 1;
            var configHash = input.TryGetProperty("configHash", out var hashValue) ? hashValue.GetString() ?? string.Empty : string.Empty;
            var trigger = input.TryGetProperty("trigger", out var triggerValue) && triggerValue.ValueKind == JsonValueKind.String ? triggerValue.GetString() : null;
            await using var scope = services.CreateAsyncScope();
            var documents = scope.ServiceProvider.GetRequiredService<IDocumentLifecycle>();
            var document = await documents.FindAsync(documentId, cancellationToken).ConfigureAwait(false)
                ?? throw new PermanentPortException($"The document {documentId} does not exist any more.");
            await documents.BeginGenerationAsync(documentId, generation, configHash, cancellationToken).ConfigureAwait(false);
            await new StageHandoff
            {
                Document = documentId,
                Generation = generation,
                ConfigHash = configHash,
                Source = document.StorageKey,
                FileName = document.Name,
                MediaType = document.MediaType,
                SizeBytes = document.SizeBytes,
                ContentHash = document.Sha256,
                StartedAt = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow(),
                Trigger = trigger,
            }.WriteAsync(context, cancellationToken).ConfigureAwait(false);
            return NodeResult.Default;
        }
    }
}

/// <summary>
/// The parser stage (design document 05, sections 3 and 5): picks the parser of the file, and reuses the parsed document
/// when one of the same content, parser and settings exists; otherwise it copies the source to a temporary file, parses
/// it, stores the result and removes the file, whether the parse succeeded or not. A parser's failure that may pass
/// stays one, so that the run is tried again; any other is permanent. A parser that asks for the parser host is run there
/// (section 5.3), so that a crash or a memory blow-up fails the document and not the worker.
/// </summary>
internal sealed class ParserNodeFactory() : PipelineNodeFactory(PipelineNodeTypes.Parser, "Parser", NodeCategory.Ingestion, PipelineNodeSchemas.Parser)
{
    /// <summary>The file name of a parsed document's stage result.</summary>
    public const string ResultName = "parsed.json";

    public override ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(context);
        return new ParserExecutor(context.ExecutorId, node, context.Services);
    }

    private sealed class ParserExecutor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node.Id, timeProvider: services.GetService<TimeProvider>(), steps: services.GetService<RunStepCounter>())
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var context = execution.Context;
            var handoff = await StageHandoff.ReadAsync(context, cancellationToken).ConfigureAwait(false);
            var workspace = WorkspaceScope.CurrentWorkspace ?? throw new InvalidOperationException("A pipeline runs in a workspace scope.");
            var blobs = services.GetRequiredService<IBlobStore>();
            var store = new StageResultStore(blobs);

            // The model gateway is scoped: the node opens a scope of its own for the parse and the steps after it.
            await using var scope = services.CreateAsyncScope();
            var resolver = scope.ServiceProvider.GetService<IModelResolver>();
#pragma warning disable CA1308 // File extensions are compared in lower case, as the parsers declare their formats.
            var extension = Path.GetExtension(handoff.FileName).TrimStart('.').ToLowerInvariant();
#pragma warning restore CA1308
            var file = new SourceFileInfo(handoff.FileName, extension, handoff.SizeBytes, handoff.MediaType);
            var options = ParseOptions(node.Config);
            var selected = new ParserSelector(new ParserRegistry(services.GetServices<IDocumentParser>())).Select(file, options, new ParserChoice(Text(node.Config, "parserId")))
                ?? throw new PermanentPortException($"No parser reads files of the format '{extension}'.");

            // A parser that asks for the parser host runs there (WP-5.1); any other runs here.
            var parser = services.GetService<ParserExecution>()?.For(selected) ?? selected;
            var key = StageResultStore.Key(handoff.ContentHash, parser.Descriptor.Id, parser.Descriptor.Version, node.Config.GetRawText());
            var location = StageResultStore.Location(workspace, handoff.Document, "parse", key, ResultName);

            ParsedDocument parsed;
            string hash;
            if (await store.ExistsAsync(location, cancellationToken).ConfigureAwait(false))
            {
                var stored = await store.ReadAsync(location, null, cancellationToken).ConfigureAwait(false);
                parsed = ParsedDocumentSerializer.Deserialize(Encoding.UTF8.GetString(stored));
                hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stored));
            }
            else
            {
                parsed = await ParseAsync(context, blobs, workspace, handoff, file, options, parser, resolver, cancellationToken).ConfigureAwait(false);

                // The images within the run's limits, then their descriptions (WP-5.5); the stored result holds both.
                parsed = await new ImageAssetStore(blobs, services.GetService<ImageLimits>() ?? new ImageLimits()).ApplyAsync(parsed, cancellationToken).ConfigureAwait(false);
                var vision = VisionOptions.From(node.Config);
                if (vision.Enabled)
                {
                    parsed = await new VisionEnhancementStep(resolver ?? throw new PermanentPortException("Vision enhancement needs the model gateway, which this host does not have."), blobs).EnhanceAsync(parsed, vision, workspace, handoff.Document, cancellationToken).ConfigureAwait(false);
                }

                hash = await store.WriteAsync(location, ParsedDocumentSerializer.SerializeToUtf8Bytes(parsed), cancellationToken).ConfigureAwait(false);

                // The pages parsed are usage, counted against the workspace's quota of pages a month (FR-ADM-006, 007).
                if (parsed.Info.PageCount is > 0 and var pages && services.GetService<IUsageSink>() is { } usage)
                {
                    await usage.WriteAsync(
                        [new UsageRecord
                        {
                            Workspace = workspace,
                            Kind = UsageKind.DocumentPages,
                            Provider = "ingestion",
                            OccurredAt = services.GetService<TimeProvider>()?.GetUtcNow() ?? TimeProvider.System.GetUtcNow(),
                            Source = "ingestion.parse",
                            Resource = handoff.Document.ToString(),
                            Units = pages,
                        }],
                        cancellationToken).ConfigureAwait(false);
                }
            }

            await (handoff with
            {
                Parsed = location.ToString(),
                ParsedHash = hash,
                Counters = handoff.Counters with { Pages = parsed.Info.PageCount ?? 0, Blocks = parsed.Blocks.Count },
                Warnings = [.. handoff.Warnings, .. parsed.Warnings],
            }).WriteAsync(context, cancellationToken).ConfigureAwait(false);
            return NodeResult.Default;
        }

        private async Task<ParsedDocument> ParseAsync(IWorkflowContext context, IBlobStore blobs, WorkspaceId workspace, StageHandoff handoff, SourceFileInfo file, ParserOptions options, IDocumentParser parser, IModelResolver? resolver, CancellationToken cancellationToken)
        {
            var temporary = Path.Combine(Path.GetTempPath(), $"prismrag-parse-{Guid.CreateVersion7():N}{Path.GetExtension(handoff.FileName)}");
            try
            {
                var source = await blobs.OpenReadAsync(BlobKey.Parse(handoff.Source), null, cancellationToken).ConfigureAwait(false);
                await using (source.ConfigureAwait(false))
                {
                    var copy = File.Create(temporary);
                    await using (copy.ConfigureAwait(false))
                    {
                        await source.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
                    }
                }

                var reports = new List<StageProgress>();
                var progress = new SynchronousProgress(reports.Add);
                var content = File.OpenRead(temporary);
                await using (content.ConfigureAwait(false))
                {
                    var models = resolver is null ? null : new IngestionParserModels(resolver, resolver as IDocumentModels, handoff.Document);
                    var renderer = services.GetServices<IPageRenderer>().FirstOrDefault(candidate => candidate.Descriptor.Formats.Contains(file.Extension, StringComparer.OrdinalIgnoreCase));
                    var pages = renderer is null ? null : new IngestionPageImages(services.GetService<ParserExecution>()?.For(renderer) ?? renderer, file, temporary);
                    var parsed = await parser.ParseAsync(new ParseRequest { Workspace = workspace, Document = handoff.Document, File = file, Content = content, Options = options, Models = models, Pages = pages }, progress, cancellationToken).ConfigureAwait(false);
                    foreach (var report in reports)
                    {
                        await context.AddEventAsync(new StageProgressEvent(NodeId, "parse", report.Fraction, report.Message), cancellationToken).ConfigureAwait(false);
                    }

                    return parsed;
                }
            }
            catch (Exception exception) when (exception is not (PortException or OperationCanceledException))
            {
                // A failure the parser did not classify is the file's: trying again would fail again.
                throw new PermanentPortException($"The file could not be parsed: {exception.Message}", exception);
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        private static ParserOptions ParseOptions(JsonElement config) => new()
        {
            Settings = config.ValueKind == JsonValueKind.Object ? config : null,
            MaximumPages = config.ValueKind == JsonValueKind.Object && config.TryGetProperty("maximumPages", out var pages) && pages.ValueKind == JsonValueKind.Number ? pages.GetInt32() : null,
            RemoveHeadersAndFooters = config.ValueKind != JsonValueKind.Object || !config.TryGetProperty("removeHeadersAndFooters", out var remove) || remove.ValueKind != JsonValueKind.False,
        };
    }

    // The parsers report from their own thread of work; the reports are given on as events once the parse ends.
    private sealed class SynchronousProgress(Action<StageProgress> report) : IProgress<StageProgress>
    {
        public void Report(StageProgress value) => report(value);
    }
}

/// <summary>
/// The chunker stage (design document 05, section 8): reads the parsed document, cuts it with the chunker its settings
/// name, and stores the chunks as JSON lines; chunks of the same parsed document, chunker and settings are reused. The
/// counts and the chunker's warnings go on in the hand-off.
/// </summary>
internal class ChunkerNodeFactory : PipelineNodeFactory
{
    private readonly string _defaultChunker;

    public ChunkerNodeFactory()
        : this(PipelineNodeTypes.TokenChunker, "Token chunker", "token")
    {
    }

    protected ChunkerNodeFactory(string typeId, string displayName, string defaultChunker)
        : base(typeId, displayName, NodeCategory.Ingestion, PipelineNodeSchemas.Chunker)
    {
        _defaultChunker = defaultChunker;
    }

    /// <summary>The file name of the chunks' stage result.</summary>
    public const string ResultName = "chunks.jsonl";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public override ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(context);
        return new ChunkerExecutor(context.ExecutorId, node, context.Services, _defaultChunker);
    }

    /// <summary>The chunks of a stage result.</summary>
    public static IEnumerable<Chunk> ReadChunks(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        foreach (var line in Encoding.UTF8.GetString(content).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            yield return JsonSerializer.Deserialize<Chunk>(line, _json)!;
        }
    }

    private sealed class ChunkerExecutor(string executorId, NodeDefinition node, IServiceProvider services, string defaultChunker) : NodeExecutor(executorId, node.Id, timeProvider: services.GetService<TimeProvider>(), steps: services.GetService<RunStepCounter>())
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var context = execution.Context;
            var handoff = await StageHandoff.ReadAsync(context, cancellationToken).ConfigureAwait(false);
            if (handoff.Parsed is null)
            {
                throw new PermanentPortException("The chunker comes after the parser, which left no parsed document.");
            }

            var workspace = WorkspaceScope.CurrentWorkspace ?? throw new InvalidOperationException("A pipeline runs in a workspace scope.");
            var store = new StageResultStore(services.GetRequiredService<IBlobStore>());
            var chunkerId = Text(node.Config, "chunker") ?? defaultChunker;
            var chunker = services.GetServices<IChunker>().FirstOrDefault(candidate => candidate.Descriptor.Id == chunkerId)
                ?? throw new PermanentPortException($"There is no chunker '{chunkerId}'.");
            var settings = Settings(node.Config);
            var key = StageResultStore.Key(handoff.ParsedHash, chunker.Descriptor.Id, chunker.GetType().Assembly.GetName().Version?.ToString(), settings.GetRawText());
            var location = StageResultStore.Location(workspace, handoff.Document, "chunk", key, ResultName);

            byte[] content;
            string hash;
            if (await store.ExistsAsync(location, cancellationToken).ConfigureAwait(false))
            {
                content = await store.ReadAsync(location, null, cancellationToken).ConfigureAwait(false);
                hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content));
            }
            else
            {
                var parsed = ParsedDocumentSerializer.Deserialize(Encoding.UTF8.GetString(await store.ReadAsync(BlobKey.Parse(handoff.Parsed), handoff.ParsedHash, cancellationToken).ConfigureAwait(false)));
                using var lines = new MemoryStream();
                await foreach (var chunk in chunker.ChunkAsync(parsed, new ChunkerOptions(handoff.Document) { Settings = settings }, cancellationToken).ConfigureAwait(false))
                {
                    await JsonSerializer.SerializeAsync(lines, chunk, _json, cancellationToken).ConfigureAwait(false);
                    lines.WriteByte((byte)'\n');
                }

                content = lines.ToArray();
                hash = await store.WriteAsync(location, content, cancellationToken).ConfigureAwait(false);
            }

            var chunks = ReadChunks(content).ToList();
            await (handoff with
            {
                Chunks = location.ToString(),
                ChunksHash = hash,
                Counters = handoff.Counters with { Chunks = chunks.Count, Tokens = chunks.Sum(chunk => (long)chunk.TokenCount) },
                Warnings = [.. handoff.Warnings, .. Warnings(chunks)],
            }).WriteAsync(context, cancellationToken).ConfigureAwait(false);
            return NodeResult.Default;
        }

        // One warning per code the chunker gave its chunks, with how many it gave it to.
        private static IEnumerable<StageWarning> Warnings(List<Chunk> chunks) =>
            chunks.SelectMany(Codes).GroupBy(code => code, StringComparer.Ordinal)
                .Select(group => new StageWarning(group.Key, $"{group.Count()} chunk{(group.Count() == 1 ? string.Empty : "s")} warned of {group.Key}."));

        private static IEnumerable<string> Codes(Chunk chunk) =>
            chunk.Fields.TryGetValue("warnings", out var warnings) && warnings is JsonElement { ValueKind: JsonValueKind.Array } list
                ? list.EnumerateArray().Select(code => code.GetString()).OfType<string>()
                : [];

        // The chunker's own settings: the node's, without the choice of chunker.
        private static JsonElement Settings(JsonElement config)
        {
            var settings = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            if (config.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in config.EnumerateObject().Where(property => property.Name != "chunker"))
                {
                    settings[property.Name] = property.Value.Clone();
                }
            }

            return JsonSerializer.SerializeToElement(settings);
        }
    }
}

/// <summary>
/// The indexer node (design document 05, section 11): reads the chunks in batches, embeds them, upserts them as the
/// records of the target generation, makes that generation the one search reads, and retires the one before it, following
/// the generation protocol of design document 02, section 5.3. A failure or a cancel before the activation removes the
/// partial generation and leaves the active one as it was. Run again after its activation, it changes nothing.
/// </summary>
internal sealed class IndexerNodeFactory() : PipelineNodeFactory(PipelineNodeTypes.Indexer, "Indexer", NodeCategory.Ingestion, PipelineNodeSchemas.Indexer)
{
    public override ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(context);
        return new IndexerExecutor(context.ExecutorId, node, context.Services);
    }

    /// <summary>The indexer settings of a node's configuration, with the defaults of a dataset for what it does not set.</summary>
    public static IndexerSettings SettingsOf(JsonElement config)
    {
        var weight = config.ValueKind == JsonValueKind.Object && config.TryGetProperty("filenameWeight", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetDouble() : 0.1;
        IReadOnlyList<string> fields = config.ValueKind == JsonValueKind.Object && config.TryGetProperty("embeddedFields", out var f) && f.ValueKind == JsonValueKind.Array
            ? [.. f.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)]
            : ["text"];
        return new IndexerSettings(weight, fields);
    }

    private sealed class IndexerExecutor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node.Id, timeProvider: services.GetService<TimeProvider>(), steps: services.GetService<RunStepCounter>())
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var context = execution.Context;
            var handoff = await StageHandoff.ReadAsync(context, cancellationToken).ConfigureAwait(false);
            if (handoff.Chunks is null)
            {
                throw new PermanentPortException("The indexer comes after a chunker, which left no chunks.");
            }

            await using var scope = services.CreateAsyncScope();
            var provider = scope.ServiceProvider;
            if (handoff.Test)
            {
                // A test run's Indexer is a sink: it leaves the hand-off for the test run to read the outputs from, and indexes nothing.
                var workspace = WorkspaceScope.CurrentWorkspace ?? throw new InvalidOperationException("A pipeline runs in a workspace scope.");
                using var written = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(handoff, PipelineTestSample.Json));
                await provider.GetRequiredService<IBlobStore>().PutAsync(PipelineTestSample.HandoffKey(workspace, handoff.Document), written, new BlobPutOptions { ContentType = "application/json" }, cancellationToken).ConfigureAwait(false);
                return NodeResult.Default;
            }

            var lifecycle = provider.GetRequiredService<IDocumentLifecycle>();
            var document = await lifecycle.IndexContextAsync(handoff.Document, cancellationToken).ConfigureAwait(false)
                ?? throw new PermanentPortException($"The document {handoff.Document} does not exist any more.");
            var options = provider.GetRequiredService<Indexing.IndexingOptions>();
            var switcher = provider.GetRequiredService<Indexing.GenerationSwitcher>();
            var clock = provider.GetService<TimeProvider>() ?? TimeProvider.System;
            var chunks = ChunkerNodeFactory.ReadChunks(await new StageResultStore(provider.GetRequiredService<IBlobStore>()).ReadAsync(BlobKey.Parse(handoff.Chunks), handoff.ChunksHash, cancellationToken).ConfigureAwait(false)).ToList();

            // An index rebuild applies the document's manual changes again; any other run drops them once it is active (FR-CHK-006).
            var rebuild = handoff.Trigger == IngestionTriggers.Rebuild;
            if (rebuild)
            {
                chunks = Indexing.ChunkOverrideApplier.Apply(chunks, await lifecycle.OverridesAsync(handoff.Document, cancellationToken).ConfigureAwait(false));
            }

            // The metadata the parse generated joins the document's, which every record carries (FR-DS-011, 012).
            var metadata = await lifecycle.MergeMetadataAsync(handoff.Document, Indexing.IndexRecordMapper.CommonMetadata(chunks), cancellationToken).ConfigureAwait(false);
            document = document with { Metadata = metadata ?? document.Metadata };
            var index = await switcher.IndexAsync(document, cancellationToken).ConfigureAwait(false);
            var truncated = 0;
            var fellBack = 0;
            var activated = false;
            try
            {
                // The document joined the transition set when Begin started the generation; no record is written before the guard delay.
                await switcher.GuardAsync(cancellationToken).ConfigureAwait(false);
                var embedding = await provider.GetRequiredService<Indexing.ChunkEmbedder>().BeginAsync(document, SettingsOf(node.Config), options.EmbeddingBatchSize, cancellationToken).ConfigureAwait(false);
                foreach (var batch in chunks.Chunk(options.UpsertBatchSize))
                {
                    var embedded = await embedding.EmbedAsync(batch, cancellationToken).ConfigureAwait(false);
                    truncated += embedded.Truncated;
                    fellBack += embedded.FellBack;
                    var now = clock.GetUtcNow();
                    await index.UpsertAsync([.. batch.Select((chunk, i) => Indexing.IndexRecordMapper.Map(chunk, embedded.Vectors[i], document, handoff.Generation, now))], cancellationToken).ConfigureAwait(false);
                }

                // The rows of a Table-template document go to its dataset's relational projection too (design document 06, section 15).
                var rows = Indexing.IndexRecordMapper.Rows(chunks);
                if (rows.Count > 0)
                {
                    await provider.GetRequiredService<IDocumentLifecycle>().WriteRowsAsync(handoff.Document, handoff.Generation, rows, cancellationToken).ConfigureAwait(false);
                }

                var stats = new DocumentStats(handoff.Counters.Pages, chunks.Count, chunks.Sum(chunk => (long)chunk.TokenCount));
                IReadOnlyList<string> results = [.. new[] { handoff.Parsed, handoff.Unenriched, handoff.Chunks }.OfType<string>()];
                activated = await switcher.ActivateAsync(document, handoff.Generation, stats, results, cancellationToken).ConfigureAwait(false);
                if (!activated)
                {
                    throw new PermanentPortException($"The generation {handoff.Generation} of the document {handoff.Document} cannot be activated: the document or the generation is gone.");
                }

                await lifecycle.SettleOverridesAsync(handoff.Document, handoff.Generation, rebuild, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (!activated && !(exception is OperationCanceledException && provider.GetService<IHostApplicationLifetime>()?.ApplicationStopping.IsCancellationRequested == true))
            {
                // A failure or a cancel gives the generation up. A host that stops does not: the workflow run goes on
                // elsewhere from its checkpoint and indexes this generation again (found by the upgrade test of WP-9.12).
                await switcher.AbandonAsync(index, document, handoff.Generation, CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            await switcher.RetireAsync(index, document, handoff.Generation, cancellationToken).ConfigureAwait(false);
            var warnings = handoff.Warnings.ToList();
            if (truncated > 0)
            {
                warnings.Add(new StageWarning(Indexing.ChunkEmbedder.TruncatedWarning, $"{truncated} chunk{(truncated == 1 ? string.Empty : "s")} longer than the embedding model reads were cut to its limit."));
            }

            if (fellBack > 0)
            {
                warnings.Add(new StageWarning(Indexing.ChunkEmbedder.FieldMissingWarning, $"{fellBack} chunk{(fellBack == 1 ? string.Empty : "s")} had none of the fields the dataset embeds, and were embedded by their text."));
            }
            await (handoff with { Warnings = warnings }).WriteAsync(context, cancellationToken).ConfigureAwait(false);
            return NodeResult.Default;
        }
    }
}

/// <summary>The Title chunker stage (design document 05, section 8.2): the chunker stage with the title chunker unless its settings name another.</summary>
internal sealed class TitleChunkerNodeFactory() : ChunkerNodeFactory(PipelineNodeTypes.TitleChunker, "Title chunker", "title");
