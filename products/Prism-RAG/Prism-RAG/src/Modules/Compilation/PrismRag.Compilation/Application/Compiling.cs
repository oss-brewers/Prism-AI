using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Models;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Domain;
using PrismRag.Compilation.Infrastructure;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Application;

/// <summary>The compilers the platform has, by the kind of artifact each writes; the first of a kind is used.</summary>
internal sealed class CompilerRegistry(IEnumerable<IKnowledgeCompiler> compilers)
{
    private readonly IReadOnlyList<IKnowledgeCompiler> _compilers = [.. compilers];

    /// <summary>The compiler of a kind, or null.</summary>
    public IKnowledgeCompiler? Find(string kind) => _compilers.FirstOrDefault(compiler => string.Equals(compiler.Descriptor.ArtifactKind, kind, StringComparison.Ordinal));

    /// <summary>The settings schema of each kind, which a template group's templates are checked against.</summary>
    public IReadOnlyDictionary<string, Abstractions.Common.JsonSchemaDocument> Schemas =>
        _compilers.GroupBy(compiler => compiler.Descriptor.ArtifactKind, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First().Descriptor.OptionsSchema, StringComparer.Ordinal);

    /// <summary>The compilers, as the template editor lists them.</summary>
    public IReadOnlyList<BuiltinTemplateDto> Builtins() =>
    [
        .. _compilers.GroupBy(compiler => compiler.Descriptor.ArtifactKind, StringComparer.Ordinal).Select(group => group.First().Descriptor)
            .Select(descriptor => new BuiltinTemplateDto(descriptor.ArtifactKind, descriptor.Id, descriptor.DisplayName, descriptor.Scope == CompilationScope.Dataset ? "dataset" : "document", descriptor.OptionsSchema.Root.Clone()))
            .OrderBy(builtin => ArtifactKinds.All.ToList().IndexOf(builtin.Kind) is var index and >= 0 ? index : int.MaxValue).ThenBy(builtin => builtin.Kind, StringComparer.Ordinal),
    ];
}

/// <summary>
/// What a compiler is handed (design document 05, section 13; <c>CompilationContextFactory</c> of the plan): the scope,
/// the template's settings with its global rules, the chat model resolved under the compilation's feature, the chunks in
/// scope, the cache keyed by content, and a writer that stages what the compiler writes and removes, which the caller
/// stores as one set.
/// </summary>
internal sealed class CompileContext(
    WorkspaceId workspace,
    DatasetId dataset,
    DocumentId? document,
    JsonElement? settings,
    IChatClient? chat,
    Func<CancellationToken, IAsyncEnumerable<Chunk>> chunks,
    CompilationCache cache,
    string compiler,
    string model,
    CompilationPlan? plan) : CompilationContext
{
    public List<CompiledArtifact> Written { get; } = [];

    public HashSet<string> Deleted { get; } = new(StringComparer.Ordinal);

    public List<CompiledEdge> Edges { get; } = [];

    /// <summary>The kind's stored artifacts, which the compiler may read back.</summary>
    public Func<CancellationToken, Task<IReadOnlyList<CompiledArtifact>>>? Stored { get; init; }

    public override WorkspaceId Workspace => workspace;

    public override DatasetId Dataset => dataset;

    public override DocumentId? Document => document;

    public override JsonElement? Settings => settings;

    public override IChatClient? ChatModel => chat;

    /// <summary>The dataset's embedding model, when it could be reached.</summary>
    public IEmbeddingGenerator<string, Embedding<float>>? Embeddings { get; init; }

    /// <summary>The extraction templates' runner, for the compilers' map steps (C4.8).</summary>
    public ICompilerExtraction? Extractions { get; init; }

    /// <inheritdoc />
    public override ICompilerExtraction? Extraction => Extractions;

    public override IEmbeddingGenerator<string, Embedding<float>>? EmbeddingModel => Embeddings;

    public override IProgress<StageProgress> Progress { get; } = new Progress<StageProgress>();

    public override CompilationPlan? Plan => plan;

    public override IAsyncEnumerable<Chunk> ReadChunksAsync(CancellationToken cancellationToken) => chunks(cancellationToken);

    public override Task WriteArtifactAsync(CompiledArtifact artifact, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        Written.Add(artifact);
        Deleted.Remove(artifact.Key);
        return Task.CompletedTask;
    }

    public override Task DeleteArtifactAsync(string key, CancellationToken cancellationToken)
    {
        Deleted.Add(key);
        Written.RemoveAll(artifact => string.Equals(artifact.Key, key, StringComparison.Ordinal));
        return Task.CompletedTask;
    }

    public override async IAsyncEnumerable<CompiledArtifact> ReadArtifactsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var artifact in Stored is null ? [] : await Stored(cancellationToken).ConfigureAwait(false))
        {
            yield return artifact;
        }
    }

    public override Task WriteEdgeAsync(CompiledEdge edge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(edge);
        Edges.Add(edge);
        return Task.CompletedTask;
    }

    public override async ValueTask<string?> GetCachedAsync(ContentHash key, CancellationToken cancellationToken) =>
        await cache.GetAsync(CompilationCache.KeyOf(compiler, model, key), cancellationToken).ConfigureAwait(false);

    public override async ValueTask SetCachedAsync(ContentHash key, string value, CancellationToken cancellationToken) =>
        await cache.PutAsync(CompilationCache.KeyOf(compiler, model, key), value, cancellationToken).ConfigureAwait(false);

    /// <summary>The settings a compiler is given: the template's, with its global rules under <c>globalRules</c> (FR-KC-003).</summary>
    public static JsonElement? SettingsOf(Template template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var settings = template.Settings is null ? new JsonObject() : JsonNode.Parse(template.Settings) as JsonObject ?? [];
        if (template.GlobalRules is { } rules)
        {
            settings["globalRules"] = rules;
        }

        return settings.Count == 0 ? null : JsonSerializer.SerializeToElement(settings);
    }
}

/// <summary>What compilers cached (table <c>compilation_cache</c>): the same content, compiler and model is never sent twice in a workspace.</summary>
internal sealed class CompilationCache(CompilationDbContext context, TimeProvider clock) : IDisposable
{
    // A compiler may look things up from several calls at once, and the context takes one command at a time.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public void Dispose() => _gate.Dispose();

    public static string KeyOf(string compiler, string model, ContentHash key) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{compiler}|{model}|{key.ToHex()}")));

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await context.Cache.AsNoTracking().Where(entry => entry.Key == key).Select(entry => entry.Value).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task PutAsync(string key, string value, CancellationToken cancellationToken)
    {
        var workspace = (WorkspaceScope.CurrentWorkspace ?? throw new InvalidOperationException("The compilation cache is a workspace's.")).Value;
        var now = clock.GetUtcNow();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await context.Database.ExecuteSqlAsync(
                $"INSERT INTO compilation_cache (workspace_id, key, value, created_at) VALUES ({workspace}, {key}, {value}, {now}) ON CONFLICT DO NOTHING",
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>Resolves the chat model a compilation calls, under the feature its cost is counted against.</summary>
internal static class CompilationModels
{
    /// <summary>The feature of a kind's model calls.</summary>
    public static string Feature(string kind) => ModelFeatures.Compilation(kind);

    /// <summary>The dataset's embedding model under the compilation's feature, or null when it cannot be reached.</summary>
    public static async Task<IEmbeddingGenerator<string, Embedding<float>>?> EmbeddingsAsync(IModelResolver models, IDatasetCatalog datasets, DatasetId dataset, string kind, CancellationToken cancellationToken)
    {
        var found = await datasets.ReadableAsync([dataset], cancellationToken).ConfigureAwait(false);
        if (found.Count == 0 || found[0].EmbeddingModel is not { } reference || !ModelTarget.IsValid(reference))
        {
            return null;
        }

        try
        {
            return await models.EmbeddingAsync(new ModelUse(Feature(kind)) { Lane = ModelLane.Background }, reference, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelUnavailableException)
        {
            return null;
        }
    }

    public static async Task<(IChatClient? Client, string Name)> ResolveAsync(IModelResolver models, string? chatModel, string kind, CancellationToken cancellationToken)
    {
        try
        {
            var reference = chatModel is { Length: > 0 } && ModelTarget.IsValid(chatModel) ? chatModel : null;
            var client = await models.ChatAsync(new ModelUse(Feature(kind)), reference, cancellationToken).ConfigureAwait(false);
            return (client, chatModel ?? "default");
        }
        catch (ModelUnavailableException)
        {
            // A compiler that needs no model still runs; one that needs it says so.
            return (null, chatModel ?? "default");
        }
    }
}

/// <summary>
/// The document scope of compilation (<see cref="IDocumentCompilation"/>; FR-KC-020): the document-scope templates of
/// the group are compiled at once over the stage's chunks, their artifacts stored as the document's set and their records
/// handed back to be indexed in the same generation; the dataset-scope templates are queued for the scheduler.
/// </summary>
internal sealed class DocumentCompilation(
    CompilationDbContext context,
    CompilerRegistry registry,
    ArtifactStore artifacts,
    BacklogStore backlog,
    CompilationCache cache,
    IModelResolver models,
    IDatasetCatalog datasets,
    IServiceProvider services,
    TimeProvider clock) : IDocumentCompilation
{
    public async Task<Result<DocumentCompilationOutcome>> CompileAsync(DocumentCompilationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var group = await context.Groups.Include(found => found.Templates).AsNoTracking().FirstOrDefaultAsync(found => found.Id == request.TemplateGroup, cancellationToken).ConfigureAwait(false);
        if (group is null)
        {
            return Error.NotFound(CompilationErrors.TemplateGroupNotFound, "The pipeline's template group does not exist, or the workspace cannot see it.");
        }

        var warnings = new List<StageWarning>();
        var records = new List<Chunk>();
        var written = 0;
        var now = clock.GetUtcNow();
        foreach (var template in group.Templates.OrderBy(template => ArtifactKinds.All.ToList().IndexOf(template.Kind)))
        {
            if (registry.Find(template.Kind) is not { } compiler)
            {
                warnings.Add(new StageWarning("compilation.compiler_missing", $"No compiler of {template.Kind} artifacts is installed; the template was skipped."));
                continue;
            }

            if (compiler.Descriptor.Scope == CompilationScope.Dataset)
            {
                // The dataset waits for the scheduler: the document never does (FR-KC-020).
                await backlog.EnqueueAsync(request.Workspace, request.Dataset, request.Document, template.Kind, group.Id, request.ChatModel, BacklogReasons.Changed, now, cancellationToken).ConfigureAwait(false);
                continue;
            }

            // The compilation is recorded as a run of the kind, which the status shows and a regeneration starts from.
            var run = new CompileRun
            {
                Id = IdFactory.System.NewGuid(),
                WorkspaceId = request.Workspace,
                DatasetId = request.Dataset,
                Kind = template.Kind,
                TemplateGroupId = group.Id,
                ChatModel = request.ChatModel,
                StartedAt = now,
            };
            context.Runs.Add(run);
            var (chat, model) = await CompilationModels.ResolveAsync(models, request.ChatModel, template.Kind, cancellationToken).ConfigureAwait(false);
            using var embeddings = await CompilationModels.EmbeddingsAsync(models, datasets, request.Dataset, template.Kind, cancellationToken).ConfigureAwait(false);
            var compiling = new CompileContext(request.Workspace, request.Dataset, request.Document, CompileContext.SettingsOf(template), chat, token => StreamAsync(request.Chunks, token), cache, compiler.Descriptor.Id, model, null) { Embeddings = embeddings, Stored = token => artifacts.ReadAsync(request.Dataset, template.Kind, request.Document, token), Extractions = TemplateCompilerExtraction.For(services, request.Document) };
            try
            {
                var outcome = await compiler.CompileAsync(compiling, cancellationToken).ConfigureAwait(false);
                warnings.AddRange(outcome.Warnings ?? []);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                warnings.Add(new StageWarning("compilation.failed", $"The {template.Kind} compiler failed: {exception.Message}"));
                run.Status = CompileRunStates.Failed;
                run.Error = exception.Message[..Math.Min(exception.Message.Length, 2000)];
                run.FinishedAt = clock.GetUtcNow();
                continue;
            }
            finally
            {
                chat?.Dispose();
            }

            var (changed, unchanged) = await artifacts.ReplaceAsync(request.Workspace, request.Dataset, request.Document, template.Kind, compiling.Written, compiling.Deleted, request.Generation, regenerate: false, BacklogReasons.Changed, cancellationToken).ConfigureAwait(false);
            if (compiling.Edges.Count > 0)
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await artifacts.ReplaceEdgesAsync(request.Workspace, request.Dataset, template.Kind, request.Document, compiling.Edges, cancellationToken).ConfigureAwait(false);
            }

            written += changed;
            run.Status = CompileRunStates.Succeeded;
            run.Counters = JsonSerializer.Serialize(new Dictionary<string, long> { ["documents"] = 1, ["written"] = changed, ["unchanged"] = unchanged });
            run.FinishedAt = clock.GetUtcNow();
            records.AddRange(RecordsOf(request.Document, template.Kind, compiling.Written));
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new DocumentCompilationOutcome(records, written, warnings);
    }

    /// <summary>The index records of the artifacts that name one (<see cref="CompiledRecords.Field"/>): a summary, a tree node or a claim.</summary>
    public static IEnumerable<Chunk> RecordsOf(DocumentId document, string kind, IReadOnlyList<CompiledArtifact> written)
    {
        ArgumentNullException.ThrowIfNull(written);
        var ordinal = 1_000_000 + (Math.Abs(StringComparer.Ordinal.GetHashCode(kind)) % 1000) * 10_000;
        foreach (var artifact in written)
        {
            if (!artifact.Fields.TryGetValue(CompiledRecords.Field, out var record) || RecordKind(record) is not { } recordKind)
            {
                continue;
            }

            var text = artifact.Fields.GetValueOrDefault("summary") is { Length: > 0 } summary ? summary : artifact.Body;
            var at = ordinal++;
            yield return new Chunk
            {
                Id = Chunk.ComputeId(document, recordKind, at, $"{kind}|{artifact.Key}|{text}"),
                Kind = recordKind,
                Ordinal = at,
                Text = text,
                HeadingPath = [artifact.Title],
                TokenCount = Math.Max(1, text.Length / 4),
                Fields = new Dictionary<string, object?>(StringComparer.Ordinal) { ["artifact_kind"] = kind, ["artifact_key"] = artifact.Key, ["source_chunks"] = artifact.SourceChunkIds.ToArray() },
            };
        }
    }

    private static ChunkKind? RecordKind(string record) => CompileRunner.Kinds.TryGetValue(record, out var kind) && kind is ChunkKind.Summary or ChunkKind.TreeNode or ChunkKind.Claim ? kind : null;

    private static async IAsyncEnumerable<Chunk> StreamAsync(IReadOnlyList<Chunk> chunks, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var chunk in chunks.OrderBy(chunk => chunk.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return chunk;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }
}

/// <summary>
/// One compile run of a dataset and kind (design document 05, section 13.1): the plan of the claimed changes (the
/// documents added or changed, those removed, or every document for a regeneration), the template of the group the
/// changes name, the run recorded with its counts, and the artifacts stored as the run's set.
/// </summary>
internal sealed class CompileRunner(
    CompilationDbContext context,
    CompilerRegistry registry,
    ArtifactStore artifacts,
    CompilationCache cache,
    IModelResolver models,
    IChunkStore chunks,
    IDocumentLifecycle documents,
    IDatasetCatalog datasets,
    IServiceProvider services,
    TimeProvider clock)
{
    /// <summary>The most chunks one document's compilation reads.</summary>
    public const int MaximumChunks = 10_000;

    public async Task<Result> RunAsync(BacklogClaim claim, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claim);
        var latest = claim.Items.OrderBy(item => item.EnqueuedAt).Last();
        var run = new CompileRun
        {
            Id = IdFactory.System.NewGuid(),
            WorkspaceId = claim.Workspace,
            DatasetId = claim.Dataset,
            Kind = claim.Kind,
            TemplateGroupId = latest.TemplateGroupId,
            ChatModel = latest.ChatModel,
            StartedAt = clock.GetUtcNow(),
        };
        context.Runs.Add(run);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        Result result;
        try
        {
            result = await CompileAsync(claim, run, latest, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception)
        {
            // What the compilation staged is not stored; the run is recorded as failed, and its changes wait for a retry.
            context.ChangeTracker.Clear();
            run = await context.Runs.FirstAsync(found => found.Id == run.Id, CancellationToken.None).ConfigureAwait(false);
            result = Error.DependencyFailed(CompilationErrors.Invalid, $"The {claim.Kind} artifacts could not be stored: {exception.InnerException?.Message ?? exception.Message}");
        }

        run.Status = result.IsSuccess ? CompileRunStates.Succeeded : CompileRunStates.Failed;
        run.Error = result.IsSuccess ? null : result.Error.Message[..Math.Min(result.Error.Message.Length, 2000)];
        run.FinishedAt = clock.GetUtcNow();
        await context.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        return result;
    }

    private async Task<Result> CompileAsync(BacklogClaim claim, CompileRun run, CompileBacklogItem latest, CancellationToken cancellationToken)
    {
        var group = await context.Groups.Include(found => found.Templates).AsNoTracking().FirstOrDefaultAsync(found => found.Id == latest.TemplateGroupId, cancellationToken).ConfigureAwait(false);
        if (group?.Of(claim.Kind) is not { } template)
        {
            return Error.NotFound(CompilationErrors.TemplateGroupNotFound, $"The template group has no {claim.Kind} template any more.");
        }

        if (registry.Find(claim.Kind) is not { } compiler)
        {
            return Error.Unprocessable(CompilationErrors.Invalid, $"No compiler of {claim.Kind} artifacts is installed.");
        }

        var regenerate = claim.Items.Any(item => item.Reason == BacklogReasons.Manual);
        var removed = claim.Items.Where(item => item.Reason == BacklogReasons.Removed && item.DocumentId is not null).Select(item => item.DocumentId!.Value).Distinct().ToList();
        List<DocumentId> changed;
        if (claim.Items.Any(item => item.DocumentId is null))
        {
            changed = [.. (await documents.IndexedAsync(claim.Dataset, cancellationToken).ConfigureAwait(false)).Select(document => document.Id)];
        }
        else
        {
            changed = [.. claim.Items.Where(item => item.Reason != BacklogReasons.Removed && item.DocumentId is not null).Select(item => item.DocumentId!.Value).Distinct()];
        }

        var (chat, model) = await CompilationModels.ResolveAsync(models, latest.ChatModel, claim.Kind, cancellationToken).ConfigureAwait(false);
        using var embeddings = await CompilationModels.EmbeddingsAsync(models, datasets, claim.Dataset, claim.Kind, cancellationToken).ConfigureAwait(false);
        var counters = new Dictionary<string, long> { ["documents"] = changed.Count, ["removed"] = removed.Count, ["written"] = 0, ["unchanged"] = 0 };
        try
        {
            if (compiler.Descriptor.Scope == CompilationScope.Document)
            {
                // A document-scope kind regenerated in the background: each document on its own.
                foreach (var document in changed)
                {
                    var compiling = new CompileContext(claim.Workspace, claim.Dataset, document, CompileContext.SettingsOf(template), chat, token => ReadAsync([document], claim.Dataset, token), cache, compiler.Descriptor.Id, model, null) { Embeddings = embeddings, Stored = token => artifacts.ReadAsync(claim.Dataset, claim.Kind, document, token), Extractions = TemplateCompilerExtraction.For(services, document) };
                    var outcome = await compiler.CompileAsync(compiling, cancellationToken).ConfigureAwait(false);
                    var (written, unchanged) = await artifacts.ReplaceAsync(claim.Workspace, claim.Dataset, document, claim.Kind, compiling.Written, compiling.Deleted, 0, regenerate, regenerate ? BacklogReasons.Manual : BacklogReasons.Changed, cancellationToken).ConfigureAwait(false);
                    counters["written"] += written;
                    counters["unchanged"] += unchanged;
                    if (compiling.Edges.Count > 0)
                    {
                        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                        await artifacts.ReplaceEdgesAsync(claim.Workspace, claim.Dataset, claim.Kind, document, compiling.Edges, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            else
            {
                var plan = new CompilationPlan(changed, removed) { Regenerate = regenerate };
                var compiling = new CompileContext(claim.Workspace, claim.Dataset, null, CompileContext.SettingsOf(template), chat, token => ReadAsync(changed, claim.Dataset, token), cache, compiler.Descriptor.Id, model, plan) { Embeddings = embeddings, Stored = token => artifacts.ReadAsync(claim.Dataset, claim.Kind, null, token), Extractions = TemplateCompilerExtraction.For(services, null) };
                await compiler.CompileAsync(compiling, cancellationToken).ConfigureAwait(false);
                var (written, unchanged) = await artifacts.ReplaceAsync(claim.Workspace, claim.Dataset, null, claim.Kind, compiling.Written, compiling.Deleted, 0, regenerate, regenerate ? BacklogReasons.Manual : BacklogReasons.Changed, cancellationToken).ConfigureAwait(false);
                counters["written"] = written;
                counters["unchanged"] = unchanged;

                // The edges of the dataset's kind are replaced by those the compilation wrote, between the artifacts saved.
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                counters["edges"] = await artifacts.ReplaceEdgesAsync(claim.Workspace, claim.Dataset, claim.Kind, null, compiling.Edges, cancellationToken).ConfigureAwait(false);

                // A graph's entities and communities (C5.4, C5.6) and a wiki's pages (C5.8) are found by search as records.
                if (claim.Kind is ArtifactKinds.Graph or ArtifactKinds.Wiki && services.GetService(typeof(ISearchIndexProvider)) is ISearchIndexProvider search)
                {
                    counters["entityRecords"] = await EntityRecords.SyncAsync(search, datasets, embeddings, claim.Workspace, claim.Dataset, compiling.Written, compiling.Deleted, cancellationToken).ConfigureAwait(false);
                }
            }

            run.Counters = JsonSerializer.Serialize(counters);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not DbUpdateException)
        {
            return Error.DependencyFailed(CompilationErrors.Invalid, $"The {claim.Kind} compiler failed: {exception.Message}");
        }
        finally
        {
            chat?.Dispose();
        }
    }

    // The active generation's chunks of the documents, in reading order, as the index holds them.
    private async IAsyncEnumerable<Chunk> ReadAsync(IReadOnlyList<DocumentId> scope, DatasetId dataset, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var document in scope)
        {
            for (var offset = 0; offset < MaximumChunks; offset += 500)
            {
                var page = await chunks.ListAsync(dataset, document, null, null, offset, 500, cancellationToken).ConfigureAwait(false);
                if (page is null || page.Count == 0)
                {
                    break;
                }

                foreach (var view in page)
                {
                    yield return new Chunk
                    {
                        Id = view.Id,
                        Kind = KindOf(view.Kind),
                        Ordinal = view.Ordinal,
                        Text = view.Text,
                        Pages = view.Pages,
                        HeadingPath = view.HeadingPath,
                        TokenCount = view.TokenCount,
                        Fields = new Dictionary<string, object?>(StringComparer.Ordinal) { ["document_id"] = document.ToString() },
                    };
                }

                if (page.Count < 500)
                {
                    break;
                }
            }
        }
    }

    /// <summary>The kinds of chunk by the names the index gives them.</summary>
    public static IReadOnlyDictionary<string, ChunkKind> Kinds { get; } = new Dictionary<string, ChunkKind>(StringComparer.Ordinal)
    {
        ["text"] = ChunkKind.Text,
        ["table"] = ChunkKind.Table,
        ["figure"] = ChunkKind.Figure,
        ["child"] = ChunkKind.Child,
        ["qa"] = ChunkKind.QuestionAnswer,
        ["record"] = ChunkKind.Record,
        ["slide"] = ChunkKind.Slide,
        ["whole"] = ChunkKind.Whole,
        ["summary"] = ChunkKind.Summary,
        ["tree_node"] = ChunkKind.TreeNode,
        ["claim"] = ChunkKind.Claim,
    };

    private static ChunkKind KindOf(string kind) => Kinds.GetValueOrDefault(kind, ChunkKind.Text);
}

/// <summary>
/// The compilers' access to extraction templates (C4.8): the chunks given as sources, the items returned with their
/// sources. A template that cannot run gives null, and the compiler asks its own prompt.
/// </summary>
internal sealed class TemplateCompilerExtraction(PrismRag.Templates.Contracts.IExtractionService service, DocumentId? document) : ICompilerExtraction
{
    /// <summary>The extraction for a compilation, or null in a host without the extraction service.</summary>
    public static ICompilerExtraction? For(IServiceProvider services, DocumentId? document) =>
        services.GetService(typeof(PrismRag.Templates.Contracts.IExtractionService)) is PrismRag.Templates.Contracts.IExtractionService service ? new TemplateCompilerExtraction(service, document) : null;

    public async Task<IReadOnlyList<CompilerExtractionItem>?> ExtractAsync(string template, IReadOnlyList<Chunk> chunks, IReadOnlyDictionary<string, string> placeholders, string? ontology, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        var sources = chunks.Where(chunk => (chunk.IndexText ?? chunk.Text).Trim().Length > 0)
            .Select(chunk => new PrismRag.Templates.Contracts.ExtractionSource(chunk.Id, chunk.IndexText ?? chunk.Text) { Pages = chunk.Pages, HeadingPath = chunk.HeadingPath })
            .ToList();
        var outcome = await service.ExtractAsync(new PrismRag.Templates.Contracts.ExtractionRequest(template, sources) { ResourceId = document?.ToString(), Placeholders = placeholders, Ontology = ontology }, cancellationToken).ConfigureAwait(false);
        return outcome.IsFailure
            ? null
            : [.. outcome.Value.Items.Select(item => new CompilerExtractionItem(JsonSerializer.SerializeToElement(item.Value), item.Sources))];
    }
}
