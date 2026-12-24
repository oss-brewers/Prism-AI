using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Tests;

/// <summary>
/// The refusals of the dataset services before they change anything: the metadata of a dataset that does not exist
/// (FR-DS-008), a chunk added with values too large or to a document that does not exist (FR-CHK-003), and a folder
/// renamed to the name of another in the same place (FR-FILE-002).
/// </summary>
[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class KnowledgeRefusalTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private WorkspaceId Workspace => WorkspaceId.Parse(fixture.Team);

    [Fact]
    public async Task Metadata__of_a_dataset_that_does_not_exist__is_not_found_for_every_operation()
    {
        var nowhere = DatasetId.New();
        var request = new MetadataUpdateRequest([DocumentId.New()], new Dictionary<string, JsonElement> { ["team"] = JsonSerializer.SerializeToElement("search") });

        var summary = await InWorkspaceAsync<MetadataCatalog, MetadataSummary>(catalog => catalog.SummaryAsync(nowhere, Cancellation));
        var updated = await InWorkspaceAsync<MetadataCatalog, MetadataUpdateResponse>(catalog => catalog.UpdateAsync(nowhere, request, Cancellation));
        var added = await InWorkspaceAsync<MetadataCatalog, MetadataFieldSummary>(catalog => catalog.AddFieldAsync(nowhere, new MetadataFieldDefinition("team", "string"), Cancellation));
        var changed = await InWorkspaceAsync<MetadataCatalog, MetadataSummary>(catalog => catalog.UpdateFieldAsync(nowhere, "team", new MetadataFieldUpdate(Description: "The team."), Cancellation));
        var deleted = await InWorkspaceAsync<MetadataCatalog, Result>(async catalog => Result.Success(await catalog.DeleteFieldAsync(nowhere, "team", Cancellation)));

        new[] { summary.Error, updated.Error, added.Error, changed.Error, deleted.Value.Error }.Should().AllSatisfy(error => error.Kind.Should().Be(ErrorKind.NotFound));
    }

    [Fact]
    public async Task Chunk__added_with_too_many_keywords_or_to_a_document_that_does_not_exist__is_refused()
    {
        var keywords = Enumerable.Range(0, ChunkEditor.MaximumItems + 1).Select(index => $"keyword-{index}").ToList();

        var tooMany = await InWorkspaceAsync<ChunkEditor, ChunkView>(editor => editor.AddAsync(DatasetId.New(), DocumentId.New(), new AddChunkRequest("Some text.", Keywords: keywords), Cancellation));
        var nowhere = await InWorkspaceAsync<ChunkEditor, ChunkView>(editor => editor.AddAsync(DatasetId.New(), DocumentId.New(), new AddChunkRequest("Some text."), Cancellation));
        var edits = await InWorkspaceAsync<ChunkEditor, ManualEditSummary>(editor => editor.DatasetEditsAsync(DatasetId.New(), Cancellation));

        tooMany.Error.Code.Should().Be(ChunkErrorCodes.Invalid);
        nowhere.Error.Kind.Should().Be(ErrorKind.NotFound);
        edits.Error.Kind.Should().Be(ErrorKind.NotFound);
    }

    [Fact]
    public async Task Folder__renamed_to_the_name_of_another_in_the_same_place__is_refused()
    {
        var stem = $"Refusal {IdFactory.System.NewGuid():N}";
        var first = await InWorkspaceAsync<FileManager, FolderDto>(files => files.CreateFolderAsync(new CreateFolderRequest($"{stem} A"), Cancellation));
        var second = await InWorkspaceAsync<FileManager, FolderDto>(files => files.CreateFolderAsync(new CreateFolderRequest($"{stem} B"), Cancellation));

        var renamed = await InWorkspaceAsync<FileManager, FolderDto>(files => files.RenameFolderAsync(second.Value.Id, new RenameRequest($"{stem} a"), Cancellation));

        first.IsSuccess.Should().BeTrue();
        renamed.Error.Code.Should().Be(FileErrorCodes.NameTaken, "names are compared without regard to case");
    }

    private async Task<Result<T>> InWorkspaceAsync<TService, T>(Func<TService, Task<Result<T>>> work)
        where TService : notnull
    {
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(Workspace);
        return await work(scope.ServiceProvider.GetRequiredService<TService>());
    }
}
