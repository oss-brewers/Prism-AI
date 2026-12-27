using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Models;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Contracts;

namespace PrismRag.Compilation.Application;

/// <summary>
/// Tests a compilation template (L04, section 8; C5.1): its document-scope compilers run over the sample's text, cut into
/// passages at blank lines, with what they write kept in memory and answered; nothing is stored. A dataset-scope compiler
/// reads a whole dataset and is reported as skipped.
/// </summary>
internal sealed class CompilationTrial(IEnumerable<IKnowledgeCompiler> compilers, IModelResolver models, IServiceProvider services) : ITemplateTrialRunner
{
    private static readonly HashSet<string> _entryKeys = new(StringComparer.Ordinal) { "compiler", "scope", "extraction", "claims", "ontology", "entityTypes" };

    public TemplateKind Kind => TemplateKind.Compilation;

    public async Task<Result<TemplateTestResponse>> RunAsync(TemplateTrial trial, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(trial);
        var file = TemplateTestFile.Of(trial.Sample);
        if (file.IsFailure)
        {
            return file.Error;
        }

        var workspace = services.GetService<PrismRag.Abstractions.Access.IKnowledgeContext>()?.Current ?? WorkspaceId.New();
        var document = DocumentId.New();
        var chunks = Chunks(document, Encoding.UTF8.GetString(file.Value.Content.Span));
        var entries = JsonNode.Parse(trial.Template.Document.GetRawText())?["compilers"] as JsonArray ?? [];
        var stages = new List<TemplateTestStage>();
        foreach (var entry in entries.OfType<JsonObject>())
        {
            var id = entry["compiler"]?.GetValue<string>() ?? string.Empty;
            var compiler = compilers.FirstOrDefault(candidate => candidate.Descriptor.Id == id);
            if (compiler is null)
            {
                stages.Add(new TemplateTestStage(id, "failed", 0) { Message = $"No compiler '{id}' is loaded in this deployment." });
                continue;
            }

            if (compiler.Descriptor.Scope != CompilationScope.Document)
            {
                stages.Add(new TemplateTestStage(id, "skipped", 0) { Message = "A dataset-scope compiler reads a whole dataset; it is not run on a sample." });
                continue;
            }

            var settings = new JsonObject();
            foreach (var (key, value) in entry.Where(pair => !_entryKeys.Contains(pair.Key)))
            {
                settings[key] = value?.DeepClone();
            }

            var kind = compiler.Descriptor.ArtifactKind;
            var (chat, _) = await CompilationModels.ResolveAsync(models, null, kind, cancellationToken).ConfigureAwait(false);
            var context = new TrialContext(workspace, document, JsonSerializer.SerializeToElement(settings), chat, chunks)
            {
                Extractions = TemplateCompilerExtraction.For(services, document),
            };
            var clock = Stopwatch.StartNew();
            try
            {
                var outcome = await compiler.CompileAsync(context, cancellationToken).ConfigureAwait(false);
                stages.Add(new TemplateTestStage(id, "succeeded", clock.ElapsedMilliseconds)
                {
                    Counters = new Dictionary<string, long>(StringComparer.Ordinal) { ["artifacts"] = context.Written.Count, ["passages"] = chunks.Count },
                    Warnings = [.. (outcome.Warnings ?? []).Select(warning => new TemplateTestWarning(warning.Code, warning.Message))],
                    Result = trial.Include.Contains(TemplateTestIncludes.Items)
                        ? JsonSerializer.SerializeToElement(new { artifacts = context.Written.Take(TemplateTestLimits.Items).Select(artifact => new { key = artifact.Key, title = artifact.Title, body = TemplateTestLimits.Cut(artifact.Body), sources = artifact.SourceChunkIds, fields = artifact.Fields }) })
                        : null,
                    Truncated = trial.Include.Contains(TemplateTestIncludes.Items) && context.Written.Count > TemplateTestLimits.Items,
                });
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                stages.Add(new TemplateTestStage(id, "failed", clock.ElapsedMilliseconds) { Message = exception.Message });
            }
        }

        return new TemplateTestResponse(trial.Template.Name, "sha256:" + trial.Template.Identity, stages, new TemplateTestUsage(0, 0));
    }

    // The passages of the sample's text, at blank lines, as chunks of a document no dataset has.
    private static List<Chunk> Chunks(DocumentId document, string text) =>
    [
        .. text.ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(500)
            .Select((passage, ordinal) => new Chunk
            {
                Id = Chunk.ComputeId(document, ChunkKind.Text, ordinal, passage),
                Kind = ChunkKind.Text,
                Ordinal = ordinal,
                Text = passage,
                TokenCount = passage.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length,
                Fields = new Dictionary<string, object?>(StringComparer.Ordinal) { ["document_id"] = document.ToString() },
            }),
    ];

    // A compilation over the sample, kept in memory.
    private sealed class TrialContext(WorkspaceId workspace, DocumentId document, JsonElement settings, IChatClient? chat, IReadOnlyList<Chunk> chunks) : CompilationContext
    {
        private readonly Dictionary<string, string> _cache = new(StringComparer.Ordinal);

        public List<CompiledArtifact> Written { get; } = [];

        public ICompilerExtraction? Extractions { get; init; }

        public override ICompilerExtraction? Extraction => Extractions;

        public override WorkspaceId Workspace => workspace;

        public override DatasetId Dataset { get; } = DatasetId.New();

        public override DocumentId? Document => document;

        public override JsonElement? Settings => settings;

        public override IChatClient? ChatModel => chat;

        public override IProgress<StageProgress> Progress { get; } = new Progress<StageProgress>();

        public override async IAsyncEnumerable<Chunk> ReadChunksAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var chunk in chunks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return chunk;
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }

        public override Task WriteArtifactAsync(CompiledArtifact artifact, CancellationToken cancellationToken)
        {
            Written.RemoveAll(existing => existing.Key == artifact.Key);
            Written.Add(artifact);
            return Task.CompletedTask;
        }

        public override ValueTask<string?> GetCachedAsync(ContentHash key, CancellationToken cancellationToken) =>
            ValueTask.FromResult(_cache.GetValueOrDefault(key.ToHex()));

        public override ValueTask SetCachedAsync(ContentHash key, string value, CancellationToken cancellationToken)
        {
            _cache[key.ToHex()] = value;
            return ValueTask.CompletedTask;
        }
    }
}
