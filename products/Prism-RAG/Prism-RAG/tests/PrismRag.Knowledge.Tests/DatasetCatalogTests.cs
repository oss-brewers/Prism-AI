using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using static PrismRag.Knowledge.Tests.KnowledgeHost;

namespace PrismRag.Knowledge.Tests;

/// <summary>
/// The datasets and documents as retrieval reads them (<see cref="IDatasetCatalog"/>, WP-4.3): a member reads their own
/// datasets and those shared with the workspace, with each one's embedding model, width, language and priority, but not
/// another member's private dataset; and the names of documents.
/// </summary>
[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class DatasetCatalogTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static DatasetId Id(JsonElement dataset) => DatasetId.Parse(dataset.GetProperty("id").GetString()!);

    [Fact]
    public async Task A_member_reads_their_own_and_the_shared_datasets__not_another_members_private_one__and_document_names()
    {
        using var owner = await fixture.OwnerAsync();
        var member = fixture.Host.Identities.Register($"editor-{IdFactory.System.NewGuid():N}@example.com");
        fixture.Host.Identities.Join(member, fixture.Team, "editor");
        using var editor = await fixture.SignedInAsync(member.Email, fixture.Team);
        var shared = Id((await CreateAsync(owner, new { name = UniqueName("Shared"), sharingScope = "workspace", priority = 7 })).Dataset);
        var hidden = Id((await CreateAsync(owner, new { name = UniqueName("Private") })).Dataset);
        var own = Id((await CreateAsync(editor, new { name = UniqueName("Own") })).Dataset);
        using var upload = await UploadAsync(owner, shared.ToString(), [("names.txt", Encoding.UTF8.GetBytes("a document with a name"))]);
        upload.StatusCode.Should().Be(HttpStatusCode.Created);
        var document = DocumentId.Parse(JsonElement.Parse(await upload.Content.ReadAsStringAsync(Cancellation)).EnumerateArray().Single().GetProperty("id").GetString()!);
        var user = member.Id;

        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team), user, WorkspaceRole.Editor);
        var catalog = scope.ServiceProvider.GetRequiredService<IDatasetCatalog>();
        var readable = await catalog.ReadableAsync([shared, hidden, own, DatasetId.New(), shared], Cancellation);
        var names = await catalog.DocumentNamesAsync([document, DocumentId.New()], Cancellation);

        readable.Select(dataset => dataset.Id).Should().BeEquivalentTo([shared, own]);
        readable.Single(dataset => dataset.Id == shared).Should().BeEquivalentTo(new { Workspace = WorkspaceId.Parse(fixture.Team), Language = "en", EmbeddingModel, EmbeddingDimensions = 64, Priority = 7 });
        names.Should().ContainSingle().Which.Should().Be(new KeyValuePair<DocumentId, string>(document, "names.txt"));
        (await catalog.ReadableAsync([], Cancellation)).Should().BeEmpty();
        (await catalog.DocumentNamesAsync([], Cancellation)).Should().BeEmpty();
    }
}
