using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Storage;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using static PrismRag.Knowledge.Tests.KnowledgeHost;

namespace PrismRag.Knowledge.Tests;

/// <summary>What the file manager tests share: uploads of named files, and the blobs behind them.</summary>
internal static class FileSeeds
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Uploads files, by the names given (a name may hold folders), to a folder or the root.</summary>
    public static async Task<List<JsonElement>> UploadAsync(Client.PrismRagClient client, IEnumerable<(string Name, byte[] Content)> files, string? folder = null)
    {
        using var body = new MultipartFormDataContent();
        foreach (var (name, content) in files)
        {
            body.Add(new ByteArrayContent(content), "files", name);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/files{(folder is null ? string.Empty : $"?folderId={folder}")}", UriKind.Relative)) { Content = body };
        using var response = await client.Http.SendAsync(request, Cancellation);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.Created, text);
        return [.. JsonDocument.Parse(text).RootElement.EnumerateArray().Select(item => item.Clone())];
    }

    public static async Task<JsonElement> FolderAsync(Client.PrismRagClient client, string name, string? parent = null) =>
        await SendAsync<JsonElement>(client, HttpMethod.Post, "api/v1/folders", new { name, parentId = parent }, HttpStatusCode.Created);

    public static string Id(JsonElement item) => item.GetProperty("id").GetString()!;

    public static Task<Domain.Blob> BlobAsync(KnowledgeHost fixture, byte[] content)
    {
        var sha = ContentHash.OfBytes(content).ToHex();
        return Uploads.InWorkspaceAsync(fixture, context => context.Blobs.AsNoTracking().SingleAsync(blob => blob.Sha256 == sha, Cancellation));
    }

    public static byte[] Unique(string stem) => Encoding.UTF8.GetBytes($"{stem} {IdFactory.System.NewGuid():N}");
}

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class FileManagerTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    [Fact]
    public async Task Folders__nest__list_with_breadcrumbs__rename__refuse_a_taken_name__and_never_move_into_themselves()
    {
        using var owner = await fixture.OwnerAsync();
        var stem = $"Reports {IdFactory.System.NewGuid():N}"[..20];
        var reports = await FileSeeds.FolderAsync(owner, stem);
        var year = await FileSeeds.FolderAsync(owner, "2024", FileSeeds.Id(reports));
        var quarter = await FileSeeds.FolderAsync(owner, "Q1", FileSeeds.Id(year));

        using var taken = await SendRawAsync(owner, HttpMethod.Post, "api/v1/folders", new { name = "2024", parentId = FileSeeds.Id(reports) });
        using var badName = await SendRawAsync(owner, HttpMethod.Post, "api/v1/folders", new { name = "a/b" });
        using var missingParent = await SendRawAsync(owner, HttpMethod.Post, "api/v1/folders", new { name = "x", parentId = IdFactory.System.NewGuid() });
        var renamed = await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"api/v1/folders/{FileSeeds.Id(year)}", new { name = "Year 2024" });
        var intoItself = await SendAsync<JsonElement>(owner, HttpMethod.Post, "api/v1/files:move", new { folderIds = new[] { FileSeeds.Id(reports) }, targetFolderId = FileSeeds.Id(quarter) });
        var listed = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/files?folderId={FileSeeds.Id(quarter)}");
        var moved = await SendAsync<JsonElement>(owner, HttpMethod.Post, "api/v1/files:move", new { folderIds = new[] { FileSeeds.Id(quarter) } });
        var atRoot = await SendAsync<JsonElement>(owner, HttpMethod.Get, "api/v1/files");
        var afterMove = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/files?folderId={FileSeeds.Id(quarter)}");
        using var unknown = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/files?folderId={IdFactory.System.NewGuid()}");

        taken.StatusCode.Should().Be(HttpStatusCode.Conflict);
        badName.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        missingParent.StatusCode.Should().Be(HttpStatusCode.NotFound);
        renamed.GetProperty("name").GetString().Should().Be("Year 2024");
        intoItself.GetProperty("affected").GetInt32().Should().Be(0);
        intoItself.GetProperty("failures").EnumerateArray().Single().GetProperty("code").GetString().Should().Be(FileErrorCodes.MoveIntoDescendant);
        listed.GetProperty("breadcrumbs").EnumerateArray().Select(crumb => crumb.GetProperty("name").GetString()).Should().Equal(stem, "Year 2024", "Q1");
        moved.GetProperty("affected").GetInt32().Should().Be(1);
        atRoot.GetProperty("folders").EnumerateArray().Select(folder => folder.GetProperty("name").GetString()).Should().Contain(["Q1", stem]);
        afterMove.GetProperty("breadcrumbs").EnumerateArray().Select(crumb => crumb.GetProperty("name").GetString()).Should().Equal("Q1");
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_folder_upload__keeps_its_tree__a_taken_name_gets_a_number__and_a_search_finds_items_by_name()
    {
        using var owner = await fixture.OwnerAsync();
        var root = await FileSeeds.FolderAsync(owner, $"Upload {IdFactory.System.NewGuid():N}"[..20]);
        var marker = $"zeppelin{IdFactory.System.NewGuid():N}"[..16];

        var uploaded = await FileSeeds.UploadAsync(owner, [($"q1/{marker}.txt", FileSeeds.Unique("plan")), ("q1/./notes/n.txt", FileSeeds.Unique("note")), ($"q1/{marker}.txt", FileSeeds.Unique("again"))], FileSeeds.Id(root));
        var top = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/files?folderId={FileSeeds.Id(root)}");
        var q1 = top.GetProperty("folders").EnumerateArray().Single();
        var inQ1 = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/files?folderId={FileSeeds.Id(q1)}");
        var notes = inQ1.GetProperty("folders").EnumerateArray().Single();
        var inNotes = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/files?folderId={FileSeeds.Id(notes)}");
        var found = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/files?search={marker}");
        var renamed = await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"api/v1/files/{FileSeeds.Id(uploaded[0])}", new { name = $"{marker}-final.txt" });
        using var clash = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/files/{FileSeeds.Id(uploaded[1])}", new { name = "n.txt" });

        q1.GetProperty("name").GetString().Should().Be("q1");
        notes.GetProperty("name").GetString().Should().Be("notes");
        inQ1.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("name").GetString()).Should().BeEquivalentTo($"{marker}.txt", $"{marker} (2).txt");
        inNotes.GetProperty("files").EnumerateArray().Single().GetProperty("name").GetString().Should().Be("n.txt");
        found.GetProperty("files").GetArrayLength().Should().Be(2);
        found.GetProperty("folder").ValueKind.Should().Be(JsonValueKind.Null);
        renamed.GetProperty("name").GetString().Should().Be($"{marker}-final.txt");
        clash.StatusCode.Should().Be(HttpStatusCode.OK, "a file in another folder does not take the name");
    }

    [Fact]
    public async Task Linking_a_file_to_two_datasets__makes_two_documents_sharing_one_blob()
    {
        using var owner = await fixture.OwnerAsync();
        var content = FileSeeds.Unique("linked");
        var file = (await FileSeeds.UploadAsync(owner, [("linked.txt", content)])).Single();
        var first = await Uploads.DatasetAsync(fixture, "Link one");
        var second = await Uploads.DatasetAsync(fixture, "Link two");

        var linked = await SendAsync<JsonElement>(owner, HttpMethod.Post, "api/v1/files:link", new { fileIds = new[] { FileSeeds.Id(file) }, datasetIds = new[] { first, second, DatasetId.New().ToString() } });
        var again = await SendAsync<JsonElement>(owner, HttpMethod.Post, "api/v1/files:link", new { fileIds = new[] { FileSeeds.Id(file) }, datasetIds = new[] { first } });
        var shown = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/files/{FileSeeds.Id(file)}");
        var blob = await FileSeeds.BlobAsync(fixture, content);
        using var none = await SendRawAsync(owner, HttpMethod.Post, "api/v1/files:link", new { fileIds = Array.Empty<Guid>(), datasetIds = new[] { first } });

        linked.GetProperty("documents").GetArrayLength().Should().Be(2);
        linked.GetProperty("failures").EnumerateArray().Single().GetProperty("code").GetString().Should().Be(KnowledgeErrors.DatasetNotFound);
        again.GetProperty("documents").GetArrayLength().Should().Be(0, "a file is linked to a dataset once");
        shown.GetProperty("links").GetArrayLength().Should().Be(2);
        blob.RefCount.Should().Be(3, "the file and its two documents refer to the one blob");
        none.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Deleting_a_file__deletes_its_documents__and_a_blob_survives_while_another_file_refers_to_it()
    {
        using var owner = await fixture.OwnerAsync();
        var content = FileSeeds.Unique("shared");
        var folder = await FileSeeds.FolderAsync(owner, $"Doomed {IdFactory.System.NewGuid():N}"[..20]);
        var inFolder = (await FileSeeds.UploadAsync(owner, [("a.txt", content)], FileSeeds.Id(folder))).Single();
        var atRoot = (await FileSeeds.UploadAsync(owner, [($"b-{IdFactory.System.NewGuid():N}.txt", content)])).Single();
        var dataset = await Uploads.DatasetAsync(fixture, "Unlink");
        var document = (await SendAsync<JsonElement>(owner, HttpMethod.Post, "api/v1/files:link", new { fileIds = new[] { FileSeeds.Id(inFolder) }, datasetIds = new[] { dataset } })).GetProperty("documents").EnumerateArray().Single().GetProperty("id").GetString();

        await SendAsync<JsonElement>(owner, HttpMethod.Delete, $"api/v1/folders/{FileSeeds.Id(folder)}", expected: HttpStatusCode.NoContent);
        using var gone = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{document}");
        using var fileGone = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/files/{FileSeeds.Id(inFolder)}");
        var kept = await FileSeeds.BlobAsync(fixture, content);
        var batch = await SendAsync<JsonElement>(owner, HttpMethod.Post, "api/v1/files:delete", new { fileIds = new[] { Guid.Parse(FileSeeds.Id(atRoot)), IdFactory.System.NewGuid() } });
        var released = await FileSeeds.BlobAsync(fixture, content);
        using var again = await SendRawAsync(owner, HttpMethod.Delete, $"api/v1/files/{FileSeeds.Id(atRoot)}");

        gone.StatusCode.Should().Be(HttpStatusCode.NotFound);
        fileGone.StatusCode.Should().Be(HttpStatusCode.NotFound);
        kept.RefCount.Should().Be(1);
        kept.UnreferencedSince.Should().BeNull();
        batch.GetProperty("affected").GetInt32().Should().Be(1);
        batch.GetProperty("failures").EnumerateArray().Single().GetProperty("code").GetString().Should().Be(FileErrorCodes.NotFound);
        released.RefCount.Should().Be(0);
        released.UnreferencedSince.Should().NotBeNull();
        again.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_move_or_a_rename__reports_what_is_missing_or_taken__and_a_bad_request_is_refused()
    {
        using var owner = await fixture.OwnerAsync();
        var target = await FileSeeds.FolderAsync(owner, $"Target {IdFactory.System.NewGuid():N}"[..20]);
        var source = await FileSeeds.FolderAsync(owner, $"Source {IdFactory.System.NewGuid():N}"[..20]);
        var clash = await FileSeeds.FolderAsync(owner, "Clash", FileSeeds.Id(source));
        await FileSeeds.FolderAsync(owner, "Clash", FileSeeds.Id(target));
        var name = $"same-{IdFactory.System.NewGuid():N}.txt";
        var moving = (await FileSeeds.UploadAsync(owner, [(name, FileSeeds.Unique("moving"))], FileSeeds.Id(source))).Single();
        await FileSeeds.UploadAsync(owner, [(name, FileSeeds.Unique("staying"))], FileSeeds.Id(target));

        var moved = await SendAsync<JsonElement>(owner, HttpMethod.Post, "api/v1/files:move", new { fileIds = new[] { Guid.Parse(FileSeeds.Id(moving)), IdFactory.System.NewGuid() }, folderIds = new[] { Guid.Parse(FileSeeds.Id(clash)), IdFactory.System.NewGuid() }, targetFolderId = FileSeeds.Id(target) });
        using var noTarget = await SendRawAsync(owner, HttpMethod.Post, "api/v1/files:move", new { fileIds = new[] { Guid.Parse(FileSeeds.Id(moving)) }, targetFolderId = IdFactory.System.NewGuid() });
        using var nothing = await SendRawAsync(owner, HttpMethod.Post, "api/v1/files:move", new { });
        using var noDelete = await SendRawAsync(owner, HttpMethod.Post, "api/v1/files:delete", new { });
        using var renameTaken = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/folders/{FileSeeds.Id(clash)}", new { name = "Clash" });
        using var renameBad = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/folders/{FileSeeds.Id(clash)}", new { name = "" });
        using var renameMissing = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/folders/{IdFactory.System.NewGuid()}", new { name = "x" });
        using var fileBad = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/files/{FileSeeds.Id(moving)}", new { name = "a/b" });
        using var fileMissing = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/files/{IdFactory.System.NewGuid()}", new { name = "x" });
        using var fileGone = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/files/{IdFactory.System.NewGuid()}");
        using var contentGone = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/files/{IdFactory.System.NewGuid()}/content");
        using var folderGone = await SendRawAsync(owner, HttpMethod.Delete, $"api/v1/folders/{IdFactory.System.NewGuid()}");
        using var uploadMissing = await SendRawAsync(owner, HttpMethod.Post, $"api/v1/files?folderId={IdFactory.System.NewGuid()}", new { });
        using var upload = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/files?folderId={IdFactory.System.NewGuid()}", UriKind.Relative)) { Content = new MultipartFormDataContent { { new ByteArrayContent(FileSeeds.Unique("x")), "files", "x.txt" } } };
        using var intoMissing = await owner.Http.SendAsync(upload, TestContext.Current.CancellationToken);
        using var empty = new HttpRequestMessage(HttpMethod.Post, new Uri("api/v1/files", UriKind.Relative)) { Content = new MultipartFormDataContent { { new StringContent("not a file"), "note" } } };
        using var noFiles = await owner.Http.SendAsync(empty, TestContext.Current.CancellationToken);

        moved.GetProperty("affected").GetInt32().Should().Be(0);
        moved.GetProperty("failures").EnumerateArray().Select(failure => failure.GetProperty("code").GetString()).Should().BeEquivalentTo(
            [FileErrorCodes.NameTaken, FileErrorCodes.FolderNotFound, FileErrorCodes.NameTaken, FileErrorCodes.NotFound]);
        noTarget.StatusCode.Should().Be(HttpStatusCode.NotFound);
        nothing.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        noDelete.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        renameTaken.StatusCode.Should().Be(HttpStatusCode.OK, "a folder keeps its own name");
        renameBad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        renameMissing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        fileBad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        fileMissing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        fileGone.StatusCode.Should().Be(HttpStatusCode.NotFound);
        contentGone.StatusCode.Should().Be(HttpStatusCode.NotFound);
        folderGone.StatusCode.Should().Be(HttpStatusCode.NotFound);
        uploadMissing.StatusCode.Should().Be(HttpStatusCode.BadRequest, "a body that is not multipart is refused");
        intoMissing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        noFiles.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_file_moves_into_a_folder__and_a_folder_with_folders_and_files_in_it_goes_whole()
    {
        using var owner = await fixture.OwnerAsync();
        var outer = await FileSeeds.FolderAsync(owner, $"Outer {IdFactory.System.NewGuid():N}"[..20]);
        var inner = await FileSeeds.FolderAsync(owner, "Inner", FileSeeds.Id(outer));
        var deepest = await FileSeeds.FolderAsync(owner, "Deepest", FileSeeds.Id(inner));
        var file = (await FileSeeds.UploadAsync(owner, [($"loose-{IdFactory.System.NewGuid():N}.txt", FileSeeds.Unique("loose"))])).Single();
        await FileSeeds.UploadAsync(owner, [("deep.txt", FileSeeds.Unique("deep"))], FileSeeds.Id(deepest));

        var moved = await SendAsync<JsonElement>(owner, HttpMethod.Post, "api/v1/files:move", new { fileIds = new[] { Guid.Parse(FileSeeds.Id(file)) }, targetFolderId = FileSeeds.Id(inner) });
        var deleted = await SendAsync<JsonElement>(owner, HttpMethod.Post, "api/v1/files:delete", new { folderIds = new[] { Guid.Parse(FileSeeds.Id(outer)) } });
        using var innerGone = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/files?folderId={FileSeeds.Id(deepest)}");
        using var fileGone = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/files/{FileSeeds.Id(file)}");

        moved.GetProperty("affected").GetInt32().Should().Be(1);
        deleted.GetProperty("affected").GetInt32().Should().Be(1);
        innerGone.StatusCode.Should().Be(HttpStatusCode.NotFound);
        fileGone.StatusCode.Should().Be(HttpStatusCode.NotFound, "a file moved into a folder goes with it");
    }

    [Fact]
    public async Task A_download__gives_the_bytes__and_a_viewer_reads_but_does_not_change_files()
    {
        using var owner = await fixture.OwnerAsync();
        var content = FileSeeds.Unique("bytes");
        var file = (await FileSeeds.UploadAsync(owner, [("bytes.txt", content)])).Single();
        using var viewer = await fixture.MemberAsync("viewer");

        using var download = await SendRawAsync(viewer, HttpMethod.Get, $"api/v1/files/{FileSeeds.Id(file)}/content");
        using var refused = await SendRawAsync(viewer, HttpMethod.Post, "api/v1/folders", new { name = "Mine" });

        (await download.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).Should().Equal(content);
        download.Content.Headers.ContentDisposition!.FileName.Should().Contain("bytes.txt");
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class PreviewTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    [Fact]
    public async Task Text_is_previewed_as_it_is__HTML_is_converted_without_its_markup__and_a_conversion_is_kept()
    {
        using var owner = await fixture.OwnerAsync();
        var text = (await FileSeeds.UploadAsync(owner, [($"plain-{IdFactory.System.NewGuid():N}.txt", FileSeeds.Unique("plain words"))])).Single();
        var htmlContent = Encoding.UTF8.GetBytes($"<html><body><h1>Quarterly {IdFactory.System.NewGuid():N}</h1><script>alert(1)</script><p onclick=\"steal()\">Hello &amp; welcome</p><img src=\"https://tracker.example/x.png\"></body></html>");
        var html = (await FileSeeds.UploadAsync(owner, [($"page-{IdFactory.System.NewGuid():N}.html", htmlContent)])).Single();

        using var plain = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/files/{FileSeeds.Id(text)}/preview");
        using var converted = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/files/{FileSeeds.Id(html)}/preview");
        var page = await converted.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var blob = await FileSeeds.BlobAsync(fixture, htmlContent);
        var kept = await Uploads.InWorkspaceAsync(fixture, async _ =>
        {
            await using var scope = fixture.Host.App.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IBlobStore>().HeadAsync(BlobKey.Preview(WorkspaceId.Parse(fixture.Team), blob.Sha256, "html"), TestContext.Current.CancellationToken);
        });
        using var again = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/files/{FileSeeds.Id(html)}/preview");

        plain.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
        plain.Headers.GetValues("Content-Security-Policy").Single().Should().Contain("sandbox");
        converted.StatusCode.Should().Be(HttpStatusCode.OK, page);
        converted.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        converted.Headers.GetValues("Content-Security-Policy").Single().Should().Contain("default-src 'none'").And.Contain("sandbox");
        page.Should().Contain("<h1>Quarterly").And.Contain("Hello &amp; welcome");
        page.Should().NotContain("<script").And.NotContain("onclick").And.NotContain("tracker.example");
        kept.Should().NotBeNull("the conversion is kept by the content's hash");
        (await again.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Be(page);
    }

    [Fact]
    public async Task An_Office_document_is_converted__and_a_type_without_a_preview_says_so()
    {
        using var owner = await fixture.OwnerAsync();
        var docx = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "headings-and-lists.docx"), TestContext.Current.CancellationToken);
        var office = (await FileSeeds.UploadAsync(owner, [($"guide-{IdFactory.System.NewGuid():N}.docx", [.. docx, .. Encoding.UTF8.GetBytes(string.Empty)])])).Single();
        var zip = (await FileSeeds.UploadAsync(owner, [($"data-{IdFactory.System.NewGuid():N}.csv", FileSeeds.Unique("a,b"))])).Single();

        using var converted = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/files/{FileSeeds.Id(office)}/preview");
        var page = await converted.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var csv = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/files/{FileSeeds.Id(zip)}/preview");
        using var missing = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/files/{IdFactory.System.NewGuid()}/preview");

        converted.StatusCode.Should().Be(HttpStatusCode.OK, page);
        page.Should().Contain("<h1>").And.Contain("<li>");
        csv.StatusCode.Should().Be(HttpStatusCode.OK, "a CSV is shown as its text");
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class ImportFromUrlTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>, IDisposable
{
    private readonly WireMockServer _server = WireMockServer.Start();

    public void Dispose() => _server.Dispose();

    private string Url(string path) => $"http://localhost:{_server.Port}{path}";

    [Fact]
    public async Task A_public_url__is_imported_as_a_file__and_linked_as_a_document()
    {
        var body = $"<html><body><h1>Handbook {IdFactory.System.NewGuid():N}</h1><p>Leave is booked online.</p></body></html>";
        _server.Given(Request.Create().WithPath("/handbook").UsingGet()).RespondWith(Response.Create().WithHeader("Content-Type", "text/html; charset=utf-8").WithBody(body));
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, "Import");

        var imported = await SendAsync<JsonElement>(owner, HttpMethod.Post, "api/v1/files:import", new { url = Url("/handbook"), datasetIds = new[] { dataset } }, HttpStatusCode.Created);
        var file = imported.GetProperty("file");
        using var download = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/files/{FileSeeds.Id(file)}/content");

        file.GetProperty("name").GetString().Should().Be("handbook.html");
        file.GetProperty("source").GetString().Should().Be("url");
        file.GetProperty("sourceUrl").GetString().Should().Be(Url("/handbook"));
        imported.GetProperty("documents").EnumerateArray().Single().GetProperty("datasetId").GetString().Should().Be(dataset);
        (await download.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Be(body);
    }

    [Theory]
    [InlineData("http://127.0.0.1:{port}/handbook")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://[::1]:{port}/handbook")]
    public async Task A_private_or_metadata_address__is_refused(string address)
    {
        _server.Given(Request.Create().WithPath("/handbook").UsingGet()).RespondWith(Response.Create().WithHeader("Content-Type", "text/plain").WithBody("secret"));
        using var owner = await fixture.OwnerAsync();

        using var refused = await SendRawAsync(owner, HttpMethod.Post, "api/v1/files:import", new { url = address.Replace("{port}", _server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal) });
        var problem = await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, problem);
        problem.Should().Contain(FileErrorCodes.ImportRefused);
    }

    [Fact]
    public async Task A_redirect_to_a_private_address__is_refused__and_a_url_that_is_not_http_is_invalid()
    {
        _server.Given(Request.Create().WithPath("/moved").UsingGet()).RespondWith(Response.Create().WithStatusCode(302).WithHeader("Location", $"http://127.0.0.1:{_server.Port}/secret"));
        using var owner = await fixture.OwnerAsync();

        using var redirected = await SendRawAsync(owner, HttpMethod.Post, "api/v1/files:import", new { url = Url("/moved") });
        using var notHttp = await SendRawAsync(owner, HttpMethod.Post, "api/v1/files:import", new { url = "file:///etc/passwd" });
        using var withUser = await SendRawAsync(owner, HttpMethod.Post, "api/v1/files:import", new { url = $"http://user:secret@localhost:{_server.Port}/x" });

        redirected.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await redirected.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        notHttp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        withUser.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_server_too_slow__or_not_there__is_reported__and_a_folder_or_dataset_that_is_not_there_is_refused()
    {
        _server.Given(Request.Create().WithPath("/slow").UsingGet()).RespondWith(Response.Create().WithDelay(TimeSpan.FromSeconds(90)).WithHeader("Content-Type", "text/plain").WithBody("late"));
        _server.Given(Request.Create().WithPath("/note.txt").UsingGet()).RespondWith(Response.Create().WithHeader("Content-Type", "text/plain").WithBody($"note {IdFactory.System.NewGuid():N}"));
        using var owner = await fixture.OwnerAsync();
        var closed = WireMockServer.Start();
        var port = closed.Port;
        closed.Stop();
        closed.Dispose();

        using var slow = await SendRawAsync(owner, HttpMethod.Post, "api/v1/files:import", new { url = Url("/slow") });
        using var absent = await SendRawAsync(owner, HttpMethod.Post, "api/v1/files:import", new { url = $"http://localhost:{port}/x" });
        using var noFolder = await SendRawAsync(owner, HttpMethod.Post, "api/v1/files:import", new { url = Url("/note.txt"), folderId = IdFactory.System.NewGuid() });
        using var noDataset = await SendRawAsync(owner, HttpMethod.Post, "api/v1/files:import", new { url = Url("/note.txt"), datasetIds = new[] { DatasetId.New().ToString() } });
        var folder = await FileSeeds.FolderAsync(owner, $"Imports {IdFactory.System.NewGuid():N}"[..20]);
        var inFolder = await SendAsync<JsonElement>(owner, HttpMethod.Post, "api/v1/files:import", new { url = Url("/note.txt"), folderId = FileSeeds.Id(folder) }, HttpStatusCode.Created);

        ((int)slow.StatusCode).Should().BeGreaterThanOrEqualTo(500);
        (await slow.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain(FileErrorCodes.ImportFailed);
        ((int)absent.StatusCode).Should().BeGreaterThanOrEqualTo(500);
        noFolder.StatusCode.Should().Be(HttpStatusCode.NotFound);
        noDataset.StatusCode.Should().Be(HttpStatusCode.NotFound);
        inFolder.GetProperty("file").GetProperty("folderId").GetString().Should().Be(FileSeeds.Id(folder));
    }

    [Fact]
    public async Task An_oversize_response__is_aborted__a_type_not_accepted_is_refused__and_a_failing_server_is_reported()
    {
        _server.Given(Request.Create().WithPath("/large.txt").UsingGet()).RespondWith(Response.Create().WithHeader("Content-Type", "text/plain").WithBody(Enumerable.Repeat((byte)'x', (int)MaxFileBytes + 1024).ToArray()));
        _server.Given(Request.Create().WithPath("/tool.exe").UsingGet()).RespondWith(Response.Create().WithHeader("Content-Type", "application/x-msdownload").WithBody([(byte)'M', (byte)'Z', 0, 0, 3, 0]));
        _server.Given(Request.Create().WithPath("/broken").UsingGet()).RespondWith(Response.Create().WithStatusCode(503));
        using var owner = await fixture.OwnerAsync();

        using var large = await SendRawAsync(owner, HttpMethod.Post, "api/v1/files:import", new { url = Url("/large.txt") });
        using var executable = await SendRawAsync(owner, HttpMethod.Post, "api/v1/files:import", new { url = Url("/tool.exe") });
        using var broken = await SendRawAsync(owner, HttpMethod.Post, "api/v1/files:import", new { url = Url("/broken") });

        large.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        executable.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await executable.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain(FileErrorCodes.ImportRefused);
        ((int)broken.StatusCode).Should().BeGreaterThanOrEqualTo(500);
        (await broken.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain(FileErrorCodes.ImportFailed);
    }
}
