using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Tests;

/// <summary>
/// The Compilation module's side of the pipeline's Compiler stage (<see cref="IDocumentCompilation"/>): what the stage
/// executor of the Ingestion module asks for, and what it gets back to index.
/// </summary>
[Trait("Category", "Component")]
public sealed class CompilerStageExecutorTests
{
    private static Task<Result<DocumentCompilationOutcome>> CompileAsync(CompilationHarness harness, Guid group, DocumentId document, IReadOnlyList<Chunk> chunks, int generation = 3) =>
        harness.InAsync(services => services.GetRequiredService<IDocumentCompilation>().CompileAsync(
            new DocumentCompilationRequest(harness.Workspace, harness.Dataset, document, "solar.txt", generation, group, chunks) { ChatModel = "chat@main@scripted" },
            TestContext.Current.CancellationToken));

    [Fact]
    public async Task Document_scope_artifacts_and_their_records__are_written_with_the_generation__and_the_dataset_scope_is_queued()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var group = await harness.GroupAsync(null, ArtifactKinds.PageIndex, ArtifactKinds.Wiki);
        var document = DocumentId.New();
        var chunks = CompilationHarness.ChunksOf(document, "Solar", "Panels turn light into power.", "Batteries store it.");

        var result = await CompileAsync(harness, group, document, chunks);

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Message : null);
        var outcome = result.Value;
        outcome.ArtifactsWritten.Should().Be(1);
        outcome.Warnings.Should().BeEmpty();
        var record = outcome.Records.Should().ContainSingle().Subject;
        record.Kind.Should().Be(ChunkKind.Summary);
        record.Text.Should().Be("About Solar, in synopsis");
        record.Fields["source_chunks"].Should().BeEquivalentTo(chunks.Select(chunk => chunk.Id));
        harness.DocumentCompiler.Settings.Should().ContainSingle().Which!.Value.GetProperty("globalRules").GetString().Should().Be("Be brief.");
        (await harness.CountAsync($"SELECT count(*) FROM artifacts WHERE kind = 'page_index' AND document_id = '{document.Value}' AND generation = 3")).Should().Be(1);
        (await harness.CountAsync($"SELECT count(*) FROM compile_backlog WHERE kind = 'wiki' AND document_id = '{document.Value}' AND chat_model = 'chat@main@scripted' AND template_group_id = '{group}'")).Should().Be(1);
        (await harness.CountAsync("SELECT count(*) FROM compile_runs WHERE kind = 'page_index' AND status = 'succeeded'")).Should().Be(1, "the document's compilation is a run of its kind, which a regeneration starts from");
        harness.DatasetCompiler.Plans.Should().BeEmpty("the document never waits for the dataset");
    }

    [Fact]
    public async Task A_compiler_that_fails_or_is_missing__warns_and_the_stage_goes_on()
    {
        await using var harness = await CompilationHarness.CreateAsync(withDatasetCompiler: false);
        var group = await harness.InAsync(async services =>
        {
            // A group made while a wiki compiler was installed, which is not any more.
            var id = await harness.GroupAsync(null, ArtifactKinds.PageIndex);
            var context = services.GetRequiredService<CompilationDbContext>();
            context.Templates.Add(new Domain.Template { Id = IdFactory.System.NewGuid(), WorkspaceId = harness.Workspace, GroupId = id, Kind = ArtifactKinds.Wiki });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            return id;
        });
        harness.DocumentCompiler.Fails = true;
        var document = DocumentId.New();

        var result = await CompileAsync(harness, group, document, CompilationHarness.ChunksOf(document, "Solar", "Panels."));

        result.Value.Records.Should().BeEmpty();
        result.Value.Warnings.Select(warning => warning.Code).Should().BeEquivalentTo("compilation.failed", "compilation.compiler_missing");
        var run = await harness.InAsync(services => services.GetRequiredService<CompilationDbContext>().Runs.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken));
        run.Status.Should().Be("failed");
        run.Error.Should().Contain("stub compiler failed");
    }

    [Fact]
    public async Task A_group_another_workspace_owns__is_not_found()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var (otherWorkspace, _) = harness.OtherDataset();
        var group = await harness.GroupAsync(otherWorkspace, ArtifactKinds.PageIndex);
        var document = DocumentId.New();

        var result = await CompileAsync(harness, group, document, CompilationHarness.ChunksOf(document, "Solar", "Panels."));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(CompilationErrors.TemplateGroupNotFound);
    }

    [Fact]
    public async Task Compiling_the_same_document_again__reads_the_cache__and_the_compiler_is_handed_the_chat_model()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        harness.Models.Chat = () => new PrismRag.Testing.Models.ScriptedChatClient();
        harness.Models.Embeddings = () => new PrismRag.Testing.Models.HashEmbeddingGenerator();
        var group = await harness.GroupAsync(null, ArtifactKinds.PageIndex);
        var document = DocumentId.New();
        var chunks = CompilationHarness.ChunksOf(document, "Solar", "Panels turn light into power.");

        await CompileAsync(harness, group, document, chunks);
        var again = await CompileAsync(harness, group, document, chunks, generation: 4);

        harness.DocumentCompiler.CacheHits.Should().Be(1);
        again.Value.ArtifactsWritten.Should().Be(0, "nothing changed");
        harness.DocumentCompiler.Seen.Should().OnlyContain(seen => seen.HasModel && seen.HasEmbeddings && seen.Document == document && seen.Dataset == harness.Dataset && seen.Workspace == harness.Workspace);
        harness.Models.Features.Should().OnlyContain(feature => feature == "compilation.page_index");
        (await harness.CountAsync("SELECT count(*) FROM compilation_cache")).Should().Be(1);
        (await harness.CountAsync($"SELECT count(*) FROM artifacts WHERE generation = 4 AND document_id = '{document.Value}'")).Should().Be(1, "an unchanged artifact moves to the new generation");
    }
}
