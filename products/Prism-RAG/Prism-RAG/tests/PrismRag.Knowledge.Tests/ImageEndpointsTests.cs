using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using static PrismRag.Knowledge.Tests.KnowledgeHost;

namespace PrismRag.Knowledge.Tests;

/// <summary>
/// The images of a document's chunks and its thumbnail (WP-5.5): the owner reads them with cache headers, another
/// workspace finds nothing, and an embed token reads the images of the datasets of its assistant and of no other.
/// </summary>
[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class ImageEndpointsTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private const string Origin = "https://embed.example.com";

    private static readonly byte[] _png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAFklEQVR4nGP8z8DAwMDAxMDAwMDAAAANHQEDasKb6QAAAABJRU5ErkJggg==");

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_owner__reads_an_image_of_a_chunk_with_cache_headers_and_a_second_read_is_not_modified()
    {
        using var owner = await fixture.OwnerAsync();
        var (dataset, document) = await DocumentWithImageAsync(owner, "Images");
        var path = $"api/v1/datasets/{dataset}/documents/{document}/images/img-1";

        using var read = await SendRawAsync(owner, HttpMethod.Get, path);
        using var again = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        again.Headers.IfNoneMatch.Add(read.Headers.ETag!);
        using var notModified = await owner.Http.SendAsync(again, Cancellation);
        using var unknown = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{document}/images/img-9");

        read.StatusCode.Should().Be(HttpStatusCode.OK);
        (await read.Content.ReadAsByteArrayAsync(Cancellation)).Should().Equal(_png);
        read.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        read.Headers.CacheControl!.Private.Should().BeTrue();
        read.Headers.CacheControl.MaxAge.Should().Be(TimeSpan.FromDays(1));
        notModified.StatusCode.Should().Be(HttpStatusCode.NotModified);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_document_not_parsed_yet__has_no_images_and_a_thumbnail_of_a_missing_document_is_not_recorded()
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, "Unparsed");
        using var uploaded = await UploadAsync(owner, dataset, [("draft.txt", Uploads.Text("draft"))]);
        var document = (await Uploads.JsonAsync(uploaded)).EnumerateArray().Single().GetProperty("id").GetString()!;

        using var image = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{document}/images/img-1");
        var recorded = await InWorkspaceAsync(services => services.GetRequiredService<IDocumentLifecycle>().SetThumbnailAsync(DocumentId.New(), "ws/x/doc/y/img/z.png", Cancellation));

        image.StatusCode.Should().Be(HttpStatusCode.NotFound);
        recorded.Should().BeFalse();
    }

    [Fact]
    public async Task The_index_of_images__starts_again_when_it_is_full()
    {
        var blobs = new PrismRag.Testing.Plugins.InMemoryBlobStore();
        var workspace = WorkspaceId.New();
        var keys = new List<string>();
        for (var index = 0; index <= 256; index++)
        {
            var parsed = new ParsedDocument { Info = new DocumentInfo { SourceFormat = "txt", ParserId = "test" }, Blocks = [], Images = [new ImageAsset("img-1", BlobKey.DocumentImage(workspace, DocumentId.New(), "ab", "png"), "image/png", 1, 1)] };
            var key = BlobKey.StageResult(workspace, DocumentId.New(), "parse", "k" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), "parsed.json");
            using var content = new MemoryStream(ParsedDocumentSerializer.SerializeToUtf8Bytes(parsed));
            await blobs.PutAsync(key, content, null, Cancellation);
            keys.Add(key.ToString());
        }

        foreach (var key in keys)
        {
            (await Application.DocumentImageIndex.ImagesAsync(blobs, key, Cancellation)).Should().ContainKey("img-1");
        }
    }

    [Fact]
    public async Task Another_workspace__finds_neither_the_image_nor_the_thumbnail()
    {
        using var owner = await fixture.OwnerAsync();
        var (dataset, document) = await DocumentWithImageAsync(owner, "Foreign images");
        using var personal = await fixture.SignedInAsync(Email);

        using var image = await SendRawAsync(personal, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{document}/images/img-1");
        using var thumbnail = await SendRawAsync(personal, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{document}/thumbnail");

        image.StatusCode.Should().Be(HttpStatusCode.NotFound);
        thumbnail.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_document_without_a_thumbnail__gets_a_placeholder_and_one_with_a_thumbnail_gets_it()
    {
        using var owner = await fixture.OwnerAsync();
        var (dataset, document) = await DocumentWithImageAsync(owner, "Thumbnails");
        var path = $"api/v1/datasets/{dataset}/documents/{document}/thumbnail";

        using var placeholder = await SendRawAsync(owner, HttpMethod.Get, path);
        var key = await InWorkspaceAsync(async services =>
        {
            var stored = BlobKey.DocumentImage(WorkspaceId.Parse(fixture.Team), DocumentId.Parse(document), "a1b2c3", "png");
            using var content = new MemoryStream(_png);
            await services.GetRequiredService<IBlobStore>().PutAsync(stored, content, new BlobPutOptions { ContentType = "image/png" }, Cancellation);
            await services.GetRequiredService<IDocumentLifecycle>().SetThumbnailAsync(DocumentId.Parse(document), stored.ToString(), Cancellation);
            return stored;
        });
        using var thumbnail = await SendRawAsync(owner, HttpMethod.Get, path);

        placeholder.StatusCode.Should().Be(HttpStatusCode.OK);
        placeholder.Content.Headers.ContentType!.MediaType.Should().Be("image/svg+xml");
        (await placeholder.Content.ReadAsStringAsync(Cancellation)).Should().Contain(">TXT<");
        thumbnail.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        (await thumbnail.Content.ReadAsByteArrayAsync(Cancellation)).Should().Equal(_png);
        thumbnail.Headers.ETag!.Tag.Should().Be("\"a1b2c3\"");
        key.Should().NotBeNull();
    }

    [Fact]
    public async Task An_embed_token_for_an_assistant__reads_the_images_of_its_datasets_only()
    {
        using var owner = await fixture.OwnerAsync();
        var (answered, inAnswered) = await DocumentWithImageAsync(owner, "Assistant's");
        var (_, elsewhere) = await DocumentWithImageAsync(owner, "Not the assistant's");
        await SendAsync<JsonElement>(owner, HttpMethod.Put, "api/v1/default-models/chat", new { model = $"{Testing.Models.ScriptedModelProvider.ChatModel}@{Instance}@{Testing.Models.ScriptedModelProvider.ProviderId}" });
        var assistant = (await SendAsync<JsonElement>(owner, HttpMethod.Post, "api/v1/assistants", new { name = UniqueName("Embedded"), datasets = new[] { answered } }, HttpStatusCode.Created)).GetProperty("id").GetString()!;
        var token = await fixture.Host.IssueAsync(Email, fixture.Team, "assistant", assistant, Origin, Cancellation);
        var other = await fixture.Host.IssueAsync(Email, fixture.Team, "assistant", (await SendAsync<JsonElement>(owner, HttpMethod.Post, "api/v1/assistants", new { name = UniqueName("Other") }, HttpStatusCode.Created)).GetProperty("id").GetString()!, Origin, Cancellation);
        using var anonymous = fixture.Connect();

        using var own = await EmbeddedAsync(anonymous, token, inAnswered);
        using var foreign = await EmbeddedAsync(anonymous, token, elsewhere);
        using var withoutDatasets = await EmbeddedAsync(anonymous, other, inAnswered);
        using var signedIn = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/public/documents/{inAnswered}/images/img-1");
        var unknownAssistant = await fixture.Host.IssueAsync(Email, fixture.Team, "assistant", "not-an-assistant", Origin, Cancellation);
        using var unknown = await EmbeddedAsync(anonymous, unknownAssistant, inAnswered);
        using var badDocument = await EmbeddedAsync(anonymous, token, "not-a-document");

        own.StatusCode.Should().Be(HttpStatusCode.OK);
        (await own.Content.ReadAsByteArrayAsync(Cancellation)).Should().Equal(_png);
        foreign.StatusCode.Should().Be(HttpStatusCode.NotFound, "the document is not in the datasets of the assistant");
        withoutDatasets.StatusCode.Should().Be(HttpStatusCode.NotFound);
        signedIn.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the public routes take an embed token, not a session");
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound, "a token for an assistant that does not exist opens no dataset");
        badDocument.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static async Task<HttpResponseMessage> EmbeddedAsync(Client.PrismRagClient client, string token, string document)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"api/v1/public/documents/{document}/images/img-1", UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Origin", Origin);
        return await client.Http.SendAsync(request, Cancellation);
    }

    // A text document whose active generation's parsed result has one image, as the parser stage leaves it.
    private async Task<(string Dataset, string Document)> DocumentWithImageAsync(Client.PrismRagClient owner, string stem)
    {
        var dataset = await Uploads.DatasetAsync(fixture, stem);
        using var uploaded = await UploadAsync(owner, dataset, [("notes.txt", Uploads.Text("notes"))]);
        var document = (await Uploads.JsonAsync(uploaded)).EnumerateArray().Single().GetProperty("id").GetString()!;
        await InWorkspaceAsync(async services =>
        {
            var workspace = WorkspaceId.Parse(fixture.Team);
            var id = DocumentId.Parse(document);
            var blobs = services.GetRequiredService<IBlobStore>();
            var image = BlobKey.DocumentImage(workspace, id, ContentHash.OfBytes(_png).ToHex(), "png");
            using (var content = new MemoryStream(_png))
            {
                await blobs.PutAsync(image, content, new BlobPutOptions { ContentType = "image/png" }, Cancellation);
            }

            var parsed = new ParsedDocument
            {
                Info = new DocumentInfo { SourceFormat = "txt", ParserId = "test" },
                Blocks = [new FigureBlock("img-1") { Order = 0 }],
                Images = [new ImageAsset("img-1", image, "image/png", 2, 2)],
            };
            var parsedKey = BlobKey.StageResult(workspace, id, "parse", "k" + Guid.CreateVersion7().ToString("N"), "parsed.json");
            using (var content = new MemoryStream(ParsedDocumentSerializer.SerializeToUtf8Bytes(parsed)))
            {
                await blobs.PutAsync(parsedKey, content, null, Cancellation);
            }

            var lifecycle = services.GetRequiredService<IDocumentLifecycle>();
            (await lifecycle.BeginGenerationAsync(id, 1, "config", Cancellation)).Should().BeTrue();
            (await lifecycle.ActivateGenerationAsync(id, 1, new DocumentStats(1, 1, 1), [parsedKey.ToString()], Cancellation)).Should().BeTrue();
            return true;
        });
        return (dataset, document);
    }

    private async Task<T> InWorkspaceAsync<T>(Func<IServiceProvider, Task<T>> act)
    {
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team));
        return await act(scope.ServiceProvider);
    }
}
