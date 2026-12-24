using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using static PrismRag.Knowledge.Tests.KnowledgeHost;

namespace PrismRag.Knowledge.Tests;

/// <summary>What the uploads tests share: a dataset of the owner, and reading the blobs and documents behind the API.</summary>
internal static class Uploads
{
    public static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    public static async Task<string> DatasetAsync(KnowledgeHost fixture, string stem)
    {
        using var owner = await fixture.OwnerAsync();
        return (await CreateAsync(owner, new { name = UniqueName(stem) })).Dataset.GetProperty("id").GetString()!;
    }

    public static async Task<T> InWorkspaceAsync<T>(KnowledgeHost fixture, Func<KnowledgeDbContext, Task<T>> read)
    {
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team));
        return await read(scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>());
    }

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.Clone();
}

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class UploadDocumentsTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_file__becomes_a_pending_document__and_the_dataset_counts_it()
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, "Upload");

        using var response = await UploadAsync(owner, dataset, [("notes.md", Uploads.Text("# Notes\n\nThe first note."))]);
        var documents = await Uploads.JsonAsync(response);
        var stats = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/stats");

        response.StatusCode.Should().Be(HttpStatusCode.Created, documents.ToString());
        var document = documents.EnumerateArray().Single();
        document.GetProperty("name").GetString().Should().Be("notes.md");
        document.GetProperty("mediaType").GetString().Should().Be("text/markdown");
        document.GetProperty("status").GetString().Should().Be("pending");
        document.GetProperty("enabled").GetBoolean().Should().BeTrue();
        stats.GetProperty("documents").GetInt64().Should().Be(1);
        stats.GetProperty("bytes").GetInt64().Should().Be(document.GetProperty("sizeBytes").GetInt64());
    }

    [Fact]
    public async Task The_same_bytes_twice__share_one_blob()
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, "Twice");
        var content = Uploads.Text($"Identical content {IdFactory.System.NewGuid():N}");

        using var first = await UploadAsync(owner, dataset, [("a.txt", content), ("b.txt", content)]);
        using var second = await UploadAsync(owner, dataset, [("c.txt", content)]);
        var sha = ContentHash.OfBytes(content).ToHex();
        var blobs = await Uploads.InWorkspaceAsync(fixture, context => context.Blobs.Where(blob => blob.Sha256 == sha).ToListAsync(Cancellation));

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.Created);
        blobs.Should().ContainSingle().Which.RefCount.Should().Be(3);
    }

    [Fact]
    public async Task Too_large_too_many_disallowed_or_none__are_refused_and_leave_nothing()
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, "Refused");

        using var tooLarge = await UploadAsync(owner, dataset, [("big.txt", Encoding.ASCII.GetBytes(new string('x', (int)MaxFileBytes + 1)))]);
        using var tooMany = await UploadAsync(owner, dataset, Enumerable.Range(0, 33).Select(index => ($"n{index}.txt", Uploads.Text($"note {index}"))));
        using var executable = await UploadAsync(owner, dataset, [("invoice.pdf", [0x4D, 0x5A, 0x90, 0x00, 0x03])]);
        using var extension = await UploadAsync(owner, dataset, [("program.exe", Uploads.Text("text"))]);
        using var none = await SendRawAsync(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}/documents", new { files = Array.Empty<string>() });
        using var empty = await UploadAsync(owner, dataset, []);
        var stats = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/stats");

        tooLarge.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await tooLarge.Content.ReadAsStringAsync(Cancellation)).Should().Contain(DocumentErrorCodes.TooLarge);
        (await tooMany.Content.ReadAsStringAsync(Cancellation)).Should().Contain(DocumentErrorCodes.TooManyFiles);
        (await executable.Content.ReadAsStringAsync(Cancellation)).Should().Contain(DocumentErrorCodes.TypeNotAllowed);
        (await extension.Content.ReadAsStringAsync(Cancellation)).Should().Contain(DocumentErrorCodes.TypeNotAllowed);
        (await none.Content.ReadAsStringAsync(Cancellation)).Should().Contain(DocumentErrorCodes.NoFiles);
        (await empty.Content.ReadAsStringAsync(Cancellation)).Should().Contain(DocumentErrorCodes.NoFiles);
        stats.GetProperty("documents").GetInt64().Should().Be(0, "a refused upload keeps nothing");
    }

    [Fact]
    public async Task A_body_larger_than_the_limit__is_refused_before_it_is_read()
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, "Declared");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/datasets/{dataset}/documents", UriKind.Relative))
        {
            Content = new ByteArrayContent(new byte[16]),
        };
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=x");
        request.Content.Headers.ContentLength = KnowledgeEndpointsLimit() + 1;

        var sending = async () => await owner.Http.SendAsync(request, Cancellation);

        // The server answers 413 from the declared length; the client may see the answer or a closed connection.
        try
        {
            using var response = await sending();
            response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        }
        catch (HttpRequestException)
        {
        }
    }

    private long KnowledgeEndpointsLimit() =>
        Endpoints.KnowledgeEndpointModule.UploadLimit(fixture.Host.App.Services.GetRequiredService<IOptions<UploadOptions>>().Value);

    [Fact]
    public async Task A_viewer__cannot_upload__and_another_workspace_does_not_see_the_dataset()
    {
        using var viewer = await fixture.MemberAsync("viewer");
        var dataset = await Uploads.DatasetAsync(fixture, "Guarded");

        using var refused = await UploadAsync(viewer, dataset, [("a.txt", Uploads.Text("a"))]);
        using var personal = await fixture.SignedInAsync(Email);
        using var elsewhere = await UploadAsync(personal, dataset, [("a.txt", Uploads.Text("a"))]);

        refused.StatusCode.Should().Be(HttpStatusCode.NotFound, "the dataset is private to its owner");
        elsewhere.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class DocumentLifecycleTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static async Task<string> UploadOneAsync(Client.PrismRagClient owner, string dataset, string name, byte[] content)
    {
        using var response = await UploadAsync(owner, dataset, [(name, content)]);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancellation));
        return (await Uploads.JsonAsync(response)).EnumerateArray().Single().GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task A_download__gives_the_bytes_back_as_an_attachment__whole_or_in_part()
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, "Download");
        var content = Uploads.Text("0123456789 abcdefghij");
        var document = await UploadOneAsync(owner, dataset, "digits.txt", content);
        var path = $"api/v1/datasets/{dataset}/documents/{document}/content";

        using var whole = await SendRawAsync(owner, HttpMethod.Get, path);
        using var partRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        partRequest.Headers.Range = new RangeHeaderValue(2, 5);
        using var part = await owner.Http.SendAsync(partRequest, Cancellation);

        whole.StatusCode.Should().Be(HttpStatusCode.OK);
        (await whole.Content.ReadAsByteArrayAsync(Cancellation)).Should().Equal(content);
        whole.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        whole.Content.Headers.ContentDisposition.FileNameStar.Should().Be("digits.txt");
        whole.Headers.GetValues("X-Content-Type-Options").Single().Should().Be("nosniff");
        whole.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
        part.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        part.Content.Headers.ContentRange!.ToString().Should().Be($"bytes 2-5/{content.Length}");
        Encoding.UTF8.GetString(await part.Content.ReadAsByteArrayAsync(Cancellation)).Should().Be("2345");
        using var suffixRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        suffixRequest.Headers.Range = new RangeHeaderValue(null, 4);
        using var suffix = await owner.Http.SendAsync(suffixRequest, Cancellation);
        Encoding.UTF8.GetString(await suffix.Content.ReadAsByteArrayAsync(Cancellation)).Should().Be("ghij");
        using var beyondRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        beyondRequest.Headers.Range = new RangeHeaderValue(500, 600);
        using var beyond = await owner.Http.SendAsync(beyondRequest, Cancellation);
        beyond.StatusCode.Should().Be(HttpStatusCode.OK, "a range past the end is served as the whole file");
    }

    [Fact]
    public async Task Documents__are_listed_read_renamed_and_disabled()
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, "List");
        var first = await UploadOneAsync(owner, dataset, "alpha.txt", Uploads.Text("alpha"));
        await UploadOneAsync(owner, dataset, "beta.md", Uploads.Text("# beta beta"));

        var listed = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents?sort=name&includeTotal=true");
        var searched = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents?search=ALPH&status=pending");
        var paged = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents?limit=1&sort=-sizeBytes,createdAt");
        var next = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents?limit=1&sort=-sizeBytes,createdAt&cursor={paged.GetProperty("nextCursor").GetString()}");
        var none = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents?status=succeeded");
        using var badStatus = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents?status=done");
        using var badSort = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents?sort=colour");
        var renamed = await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"api/v1/datasets/{dataset}/documents/{first}", new { name = "Alpha notes.txt", enabled = false });
        using var badName = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/datasets/{dataset}/documents/{first}", new { name = " " });
        var read = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{first}");
        using var missing = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/doc_00000000000000000000000000000000");
        using var nonsense = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/datasets/{dataset}/documents/nonsense", new { enabled = true });

        listed.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()).Should().Equal("alpha.txt", "beta.md");
        listed.GetProperty("total").GetInt64().Should().Be(2);
        searched.GetProperty("items").EnumerateArray().Should().ContainSingle();
        paged.GetProperty("items")[0].GetProperty("name").GetString().Should().Be("beta.md");
        next.GetProperty("items")[0].GetProperty("name").GetString().Should().Be("alpha.txt");
        none.GetProperty("items").GetArrayLength().Should().Be(0);
        badStatus.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        badSort.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        renamed.GetProperty("name").GetString().Should().Be("Alpha notes.txt");
        renamed.GetProperty("enabled").GetBoolean().Should().BeFalse();
        badName.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        read.GetProperty("enabled").GetBoolean().Should().BeFalse();
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        nonsense.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Deleting__removes_the_index_records_by_filter__releases_the_blob__and_a_batch_says_what_it_did()
    {
        using var owner = await fixture.OwnerAsync();
        var (created, _) = await CreateAsync(owner, new { name = UniqueName("Delete") });
        var dataset = created.GetProperty("id").GetString()!;
        var kept = await UploadOneAsync(owner, dataset, "kept.txt", Uploads.Text($"kept {IdFactory.System.NewGuid():N}"));
        var doomedContent = Uploads.Text($"doomed {IdFactory.System.NewGuid():N}");
        var doomed = await UploadOneAsync(owner, dataset, "doomed.txt", doomedContent);
        var batched = await UploadOneAsync(owner, dataset, "batched.txt", Uploads.Text($"batched {IdFactory.System.NewGuid():N}"));
        var workspace = WorkspaceId.Parse(fixture.Team);
        var search = fixture.Host.App.Services.GetRequiredService<ISearchIndexProvider>();
        await search.EnsureCollectionAsync(new CollectionSpec(CollectionName.Chunks(64), [FieldSpec.Keyword(IndexFields.Id), FieldSpec.Keyword(IndexFields.DocumentId), FieldSpec.Text(IndexFields.Text)]), Cancellation);
        var index = search.GetIndex(CollectionName.Chunks(64));
        var scope = new IndexScope(workspace, DatasetId.Parse(dataset));
        await index.UpsertAsync(
        [
            new IndexRecord { Id = $"{doomed}-1", Workspace = workspace, Dataset = DatasetId.Parse(dataset), Document = DocumentId.Parse(doomed), Generation = 1, Fields = new Dictionary<string, object?> { [IndexFields.DocumentId] = doomed, [IndexFields.Text] = "doomed" } },
            new IndexRecord { Id = $"{kept}-1", Workspace = workspace, Dataset = DatasetId.Parse(dataset), Document = DocumentId.Parse(kept), Generation = 1, Fields = new Dictionary<string, object?> { [IndexFields.DocumentId] = kept, [IndexFields.Text] = "kept" } },
        ], Cancellation);

        await SendAsync<JsonElement>(owner, HttpMethod.Delete, $"api/v1/datasets/{dataset}/documents/{doomed}", expected: HttpStatusCode.NoContent);
        using var again = await SendRawAsync(owner, HttpMethod.Delete, $"api/v1/datasets/{dataset}/documents/{doomed}");
        var batch = await SendAsync<JsonElement>(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}/documents:batch", new { action = "disable", documentIds = new[] { batched, doomed } });
        var removed = await SendAsync<JsonElement>(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}/documents:batch", new { action = "delete", documentIds = new[] { batched } });
        using var badAction = await SendRawAsync(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}/documents:batch", new { action = "archive", documentIds = new[] { kept } });
        using var noIds = await SendRawAsync(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}/documents:batch", new { action = "enable", documentIds = Array.Empty<string>() });
        var sha = ContentHash.OfBytes(doomedContent).ToHex();
        var blob = await Uploads.InWorkspaceAsync(fixture, context => context.Blobs.SingleAsync(row => row.Sha256 == sha, Cancellation));
        var stats = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/stats");

        (await index.GetAsync(scope, $"{doomed}-1", FieldSelection.All, Cancellation)).Should().BeNull();
        (await index.GetAsync(scope, $"{kept}-1", FieldSelection.All, Cancellation)).Should().NotBeNull();
        again.StatusCode.Should().Be(HttpStatusCode.NotFound);
        batch.GetProperty("affected").GetInt32().Should().Be(1);
        batch.GetProperty("notFound").EnumerateArray().Single().GetString().Should().Be(doomed);
        removed.GetProperty("affected").GetInt32().Should().Be(1);
        badAction.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        noIds.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        blob.RefCount.Should().Be(0);
        blob.UnreferencedSince.Should().NotBeNull();
        stats.GetProperty("documents").GetInt64().Should().Be(1);
    }

    [Fact]
    public async Task A_document_id_of_another_workspace__is_not_found()
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, "Foreign");
        var document = await UploadOneAsync(owner, dataset, "here.txt", Uploads.Text("here"));
        using var personal = await fixture.SignedInAsync(Email);

        using var read = await SendRawAsync(personal, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{document}");
        using var download = await SendRawAsync(personal, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{document}/content");

        read.StatusCode.Should().Be(HttpStatusCode.NotFound);
        download.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class BlobGarbageCollectorTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_blob_nothing_refers_to__is_removed_after_the_grace_period__and_a_referenced_one_is_kept()
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, "Collect");
        var gone = Uploads.Text($"gone {IdFactory.System.NewGuid():N}");
        var staying = Uploads.Text($"staying {IdFactory.System.NewGuid():N}");
        using var uploaded = await UploadAsync(owner, dataset, [("gone.txt", gone), ("staying.txt", staying)]);
        var goneId = (await Uploads.JsonAsync(uploaded)).EnumerateArray().First().GetProperty("id").GetString();
        await SendAsync<JsonElement>(owner, HttpMethod.Delete, $"api/v1/datasets/{dataset}/documents/{goneId}", expected: HttpStatusCode.NoContent);
        var time = new FakeTimeProvider(TimeProvider.System.GetUtcNow());
        var services = fixture.Host.App.Services;
        var collector = new BlobCollector(services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<SystemScope>(), services.GetRequiredService<IBlobStore>(), Options.Create(new BlobCollectorOptions()), time);
        var goneSha = ContentHash.OfBytes(gone).ToHex();
        var stayingSha = ContentHash.OfBytes(staying).ToHex();
        var key = await Uploads.InWorkspaceAsync(fixture, async context => (await context.Blobs.SingleAsync(blob => blob.Sha256 == goneSha, Cancellation)).StorageKey);

        await collector.CollectAsync(Cancellation);
        var withinGrace = await Uploads.InWorkspaceAsync(fixture, context => context.Blobs.AnyAsync(blob => blob.Sha256 == goneSha, Cancellation));
        time.Advance(TimeSpan.FromHours(25));
        var collected = await collector.CollectAsync(Cancellation);

        withinGrace.Should().BeTrue("the grace period has not passed");
        collected.Should().BeGreaterThanOrEqualTo(1);
        (await Uploads.InWorkspaceAsync(fixture, context => context.Blobs.AnyAsync(blob => blob.Sha256 == goneSha, Cancellation))).Should().BeFalse();
        (await Uploads.InWorkspaceAsync(fixture, context => context.Blobs.AnyAsync(blob => blob.Sha256 == stayingSha, Cancellation))).Should().BeTrue();
        (await services.GetRequiredService<IBlobStore>().HeadAsync(BlobKey.Parse(key), Cancellation)).Should().BeNull();
    }
}
