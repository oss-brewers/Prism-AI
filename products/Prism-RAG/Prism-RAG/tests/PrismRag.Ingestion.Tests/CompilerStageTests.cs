using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Storage;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Pipeline;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Tests;

/// <summary>Every document is ingested with Begin, Parser, the token chunker, a Compiler with the settings given, and the Indexer.</summary>
internal sealed class CompilerPipelines(object compilerConfig) : IPipelineCatalog
{
    public string RefFor(EffectiveConfiguration configuration) => "test:compiler";

    public CanvasDocument? Resolve(EffectiveConfiguration configuration) => CanvasSerializer.Deserialize(JsonSerializer.Serialize(new
    {
        schemaVersion = "1.0",
        kind = "pipeline",
        nodes = new object[]
        {
            new { id = "begin", type = "begin" },
            new { id = "parse", type = "parser" },
            new { id = "chunk", type = "chunker.token" },
            new { id = "compile", type = "compiler", config = compilerConfig },
            new { id = "index", type = "indexer" },
        },
        edges = new object[] { new { from = "begin", to = "parse" }, new { from = "parse", to = "chunk" }, new { from = "chunk", to = "compile" }, new { from = "compile", to = "index" } },
    }));
}

/// <summary>The Compilation module's document compilation, as a test scripts it: it records the requests and answers as told.</summary>
internal sealed class ScriptedDocumentCompilation(Func<DocumentCompilationRequest, Result<DocumentCompilationOutcome>> answer) : IDocumentCompilation
{
    public ConcurrentQueue<DocumentCompilationRequest> Requests { get; } = new();

    public Task<Result<DocumentCompilationOutcome>> CompileAsync(DocumentCompilationRequest request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request);
        return Task.FromResult(answer(request));
    }
}

[Trait("Category", "Component")]
public sealed class CompilerStageTests
{
    private static readonly Guid _group = Guid.Parse("0193a000-0000-7000-8000-000000000001");

    private static Chunk Record(DocumentId document) => new()
    {
        Id = Chunk.ComputeId(document, ChunkKind.Summary, 1_000_000, "About the report"),
        Kind = ChunkKind.Summary,
        Ordinal = 1_000_000,
        Text = "About the report",
        TokenCount = 3,
    };

    private static async Task<(StageHarness Stages, ScriptedDocumentCompilation? Compilation)> HarnessAsync(Func<DocumentCompilationRequest, Result<DocumentCompilationOutcome>>? answer, object? config = null)
    {
        var compilation = answer is null ? null : new ScriptedDocumentCompilation(answer);
        var stages = await StageHarness.CreateAsync(configure: services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IPipelineCatalog>(new CompilerPipelines(config ?? new { templateGroup = _group.ToString(), chatModel = "chat@main@scripted" })));
            if (compilation is not null)
            {
                services.AddSingleton<IDocumentCompilation>(compilation);
            }
        });
        return (stages, compilation);
    }

    private static async Task<List<Chunk>> ChunksAsync(StageHarness stages)
    {
        var handoff = stages.Seen.Single();
        return [.. ChunkerNodeFactory.ReadChunks(await new StageResultStore(stages.Blobs).ReadAsync(BlobKey.Parse(handoff.Chunks!), handoff.ChunksHash, TestContext.Current.CancellationToken))];
    }

    [Fact]
    public async Task The_records_of_the_compilation__go_to_the_indexer_with_the_chunks_and_the_warnings()
    {
        var (stages, compilation) = await HarnessAsync(request => new DocumentCompilationOutcome([Record(request.Document)], 2, [new StageWarning("compilation.compiler_missing", "No wiki compiler.")]));
        await using var _ = stages;
        var document = await stages.DocumentAsync("alpha\nbeta\n");

        var (_, outcome) = await stages.IngestAsync(document);
        var chunks = await ChunksAsync(stages);

        outcome.Should().Be(JobOutcome.Completed);
        var request = compilation!.Requests.Should().ContainSingle().Subject;
        (request.Workspace, request.Dataset, request.Document, request.DocumentName, request.TemplateGroup, request.ChatModel).Should().Be((stages.Harness.Workspace, stages.Harness.Dataset, document.Id, "report.txt", _group, "chat@main@scripted"));
        request.Generation.Should().Be(stages.Seen.Single().Generation);
        request.Chunks.Should().NotBeEmpty().And.OnlyContain(chunk => chunk.Kind != ChunkKind.Summary);
        chunks.Should().HaveCount(request.Chunks.Count + 1);
        chunks[^1].Kind.Should().Be(ChunkKind.Summary);
        stages.Seen.Single().Unenriched.Should().NotBeNull("the chunker's own result is kept for the next run to reuse");
        stages.Seen.Single().Warnings.Should().Contain(warning => warning.Code == "compilation.compiler_missing");
    }

    [Fact]
    public async Task A_compilation_without_records__passes_the_chunks_on_as_they_are()
    {
        var (stages, _) = await HarnessAsync(_ => new DocumentCompilationOutcome([], 0, []));
        await using var _ = stages;

        var (_, outcome) = await stages.IngestAsync(await stages.DocumentAsync("alpha\n"));

        outcome.Should().Be(JobOutcome.Completed);
        stages.Seen.Single().Unenriched.Should().BeNull("the chunks were not rewritten");
    }

    [Fact]
    public async Task A_compilation_that_fails__or_a_host_without_the_module__fails_the_run_at_the_stage()
    {
        var (failing, _) = await HarnessAsync(_ => Error.NotFound("compilation.template_group_not_found", "The pipeline's template group does not exist."));
        await using var first = failing;
        var (missing, _) = await HarnessAsync(null);
        await using var second = missing;

        var (failedRun, _) = await failing.IngestAsync(await failing.DocumentAsync("alpha\n"));
        var (missingRun, _) = await missing.IngestAsync(await missing.DocumentAsync("alpha\n"));

        foreach (var (stages, run) in new[] { (failing, failedRun), (missing, missingRun) })
        {
            var failed = await stages.Harness.RunAsync(run);
            failed.Status.Should().Be(IngestionRunStatus.Failed);
            failed.Stage.Should().Be("compile");
            stages.Seen.Should().BeEmpty("the indexer is not reached");
        }

        (await failing.Harness.MessagesAsync(failedRun)).Should().Contain(message => message.Contains("template group does not exist", StringComparison.Ordinal));
        (await missing.Harness.MessagesAsync(missingRun)).Should().Contain(message => message.Contains("no Compilation module", StringComparison.Ordinal));
    }

    [Fact]
    public void The_settings__name_a_template_group_and_a_chat_model()
    {
        CompilerNodeFactory.TemplateGroup(JsonSerializer.SerializeToElement(new { templateGroup = _group.ToString() })).Should().Be(_group);
        CompilerNodeFactory.TemplateGroup(JsonSerializer.SerializeToElement(new { templateGroup = "not a group" })).Should().BeNull();
        CompilerNodeFactory.TemplateGroup(JsonSerializer.SerializeToElement(new { templateGroup = 7 })).Should().BeNull();
        CompilerNodeFactory.TemplateGroup(default).Should().BeNull();
        CompilerNodeFactory.ChatModel(JsonSerializer.SerializeToElement(new { chatModel = "m@i@p" })).Should().Be("m@i@p");
        CompilerNodeFactory.ChatModel(JsonSerializer.SerializeToElement(new { chatModel = "" })).Should().BeNull();
        CompilerNodeFactory.ChatModel(default).Should().BeNull();
        new CompilerNodeFactory().Descriptor.Should().NotBeNull();
    }
}
