using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Storage;
using PrismRag.Client;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using static PrismRag.Knowledge.Tests.KnowledgeHost;

namespace PrismRag.Knowledge.Tests;

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class ResumableUploadTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static async Task<HttpResponseMessage> PutPartAsync(PrismRagClient client, string path, int number, byte[] content)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri($"{path}/parts/{number}", UriKind.Relative)) { Content = new ByteArrayContent(content) };
        return await client.Http.SendAsync(request, Cancellation);
    }

    private static async Task<string> SessionAsync(PrismRagClient owner, string dataset, string fileName = "large.txt")
    {
        var session = await SendAsync<JsonElement>(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}/uploads", new { fileName, size = 1024 }, HttpStatusCode.Created);
        session.GetProperty("maxPartBytes").GetInt64().Should().BeGreaterThan(0);
        return $"api/v1/datasets/{dataset}/uploads/{session.GetProperty("id").GetString()}";
    }

    [Fact]
    public async Task Parts_sent_in_any_order__compose_the_file_in_order()
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, "Resumable");
        var path = await SessionAsync(owner, dataset);
        var first = Uploads.Text("The first part, ");
        var second = Uploads.Text("then the second.");

        (await PutPartAsync(owner, path, 2, second)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PutPartAsync(owner, path, 1, Uploads.Text("a part sent again "))).StatusCode.Should().Be(HttpStatusCode.OK);
        using var resent = await PutPartAsync(owner, path, 1, first);
        var status = await SendAsync<JsonElement>(owner, HttpMethod.Get, path);
        var whole = first.Concat(second).ToArray();
        var document = await SendAsync<JsonElement>(owner, HttpMethod.Post, $"{path}/complete", new { sha256 = ContentHash.OfBytes(whole).ToHex() }, HttpStatusCode.Created);
        using var download = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{document.GetProperty("id").GetString()}/content");
        using var gone = await SendRawAsync(owner, HttpMethod.Get, path);

        status.GetProperty("parts").EnumerateArray().Select(part => part.GetProperty("number").GetInt32()).Should().Equal(1, 2);
        document.GetProperty("name").GetString().Should().Be("large.txt");
        document.GetProperty("status").GetString().Should().Be("pending");
        (await download.Content.ReadAsByteArrayAsync(Cancellation)).Should().Equal(whole);
        gone.StatusCode.Should().Be(HttpStatusCode.NotFound, "a completed session is gone");
    }

    [Fact]
    public async Task A_wrong_hash__a_gap_a_bad_number_or_type__are_refused__and_an_abort_removes_the_parts()
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, "Refused parts");
        var path = await SessionAsync(owner, dataset);
        (await PutPartAsync(owner, path, 1, Uploads.Text("one"))).StatusCode.Should().Be(HttpStatusCode.OK);

        using var wrong = await SendRawAsync(owner, HttpMethod.Post, $"{path}/complete", new { sha256 = new string('0', 64) });
        (await PutPartAsync(owner, path, 3, Uploads.Text("three"))).StatusCode.Should().Be(HttpStatusCode.OK);
        using var gap = await SendRawAsync(owner, HttpMethod.Post, $"{path}/complete", new { sha256 = new string('0', 64) });
        using var zero = await PutPartAsync(owner, path, 0, Uploads.Text("zero"));
        using var tooLarge = await PutPartAsync(owner, path, 2, new byte[(int)MaxFileBytes]);
        using var badType = await SendRawAsync(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}/uploads", new { fileName = "tool.exe" });
        using var badSize = await SendRawAsync(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}/uploads", new { fileName = "big.txt", size = MaxFileBytes + 1 });
        await SendAsync<JsonElement>(owner, HttpMethod.Delete, path, expected: HttpStatusCode.NoContent);
        using var aborted = await SendRawAsync(owner, HttpMethod.Get, path);
        using var stranger = await SendRawAsync(owner, HttpMethod.Put, $"api/v1/datasets/{dataset}/uploads/{Guid.Empty}/parts/1", Uploads.Text("x"));
        using var noComplete = await SendRawAsync(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}/uploads/{Guid.Empty}/complete", new { sha256 = "x" });
        using var noAbort = await SendRawAsync(owner, HttpMethod.Delete, $"api/v1/datasets/{dataset}/uploads/{Guid.Empty}");

        (await wrong.Content.ReadAsStringAsync(Cancellation)).Should().Contain(UploadErrorCodes.HashMismatch);
        (await gap.Content.ReadAsStringAsync(Cancellation)).Should().Contain(UploadErrorCodes.PartInvalid);
        (await zero.Content.ReadAsStringAsync(Cancellation)).Should().Contain(UploadErrorCodes.PartInvalid);
        tooLarge.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await badType.Content.ReadAsStringAsync(Cancellation)).Should().Contain(DocumentErrorCodes.TypeNotAllowed);
        badSize.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        aborted.StatusCode.Should().Be(HttpStatusCode.NotFound);
        new[] { stranger.StatusCode, noComplete.StatusCode, noAbort.StatusCode }.Should().OnlyContain(code => code == HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_session_for_a_dataset_that_is_gone__is_refused()
    {
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team));

        var result = await scope.ServiceProvider.GetRequiredService<ResumableUploadService>().CreateAsync(DatasetId.New(), new CreateUploadRequest("a.txt", 1), Cancellation);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(KnowledgeErrors.DatasetNotFound);
    }

    [Fact]
    public async Task An_abandoned_session__expires__and_its_parts_are_removed()
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, "Abandoned");
        var path = await SessionAsync(owner, dataset, "abandoned.txt");
        (await PutPartAsync(owner, path, 1, Uploads.Text("left behind"))).StatusCode.Should().Be(HttpStatusCode.OK);
        var id = Guid.Parse(path.Split('/')[^1]);
        var services = fixture.Host.App.Services;
        var time = new FakeTimeProvider(TimeProvider.System.GetUtcNow() + ResumableUploadService.Lifetime + TimeSpan.FromMinutes(1));
        var collector = new BlobCollector(services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<SystemScope>(), services.GetRequiredService<IBlobStore>(), Options.Create(new BlobCollectorOptions()), time);
        var part = await Uploads.InWorkspaceAsync(fixture, async context => (await context.UploadSessions.SingleAsync(session => session.Id == id, Cancellation)).PartKey(1));

        await collector.CollectAsync(Cancellation);

        (await Uploads.InWorkspaceAsync(fixture, context => context.UploadSessions.AnyAsync(session => session.Id == id, Cancellation))).Should().BeFalse();
        (await services.GetRequiredService<IBlobStore>().HeadAsync(part, Cancellation)).Should().BeNull();
    }
}

/// <summary>A file of 1 GiB streams through the API host with the managed heap staying small (NFR-PERF-012).</summary>
[Trait("Category", "Integration")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class StreamingUploadMemoryTests(PostgresFixture server)
{
    private const long Size = 1L << 30;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Text made as it is read, so that the test holds none of it.</summary>
    private sealed class GeneratedText(long length) : Stream
    {
        private static readonly byte[] _line = "The same line of text, written again and again.\n"u8.ToArray();
        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var count = (int)Math.Min(buffer.Length, length - _position);
            for (var index = 0; index < count; index++)
            {
                buffer[index] = _line[(int)((_position + index) % _line.Length)];
            }

            _position += count;
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_1_GiB_upload__completes_with_the_managed_heap_growing_by_at_most_64_MiB()
    {
        // The blobs go to a directory: the in-memory store would hold the whole file.
        var root = Directory.CreateTempSubdirectory("prismrag-blobs-");
        var host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Plugins = [typeof(Plugins.Storage.FileSystem.StorageFileSystemPlugin).Assembly],
            Settings = new Dictionary<string, string?>
            {
                ["Prism:Rag:Plugins:Load:Enabled:1"] = Plugins.Storage.FileSystem.StorageFileSystemPlugin.PluginId,
                ["Prism:Rag:Plugins:BlobStore:Provider"] = Plugins.Storage.FileSystem.StorageFileSystemPlugin.ProviderKey,
                ["Prism:Rag:Plugins:BlobStore:Options:Root"] = root.FullName,
                ["Prism:Rag:Plugins:BlobStore:Options:FsyncOnWrite"] = "false",
            },
        }, Cancellation);
        try
        {
            await UploadLargeFileAsync(host);
        }
        finally
        {
            await host.DisposeAsync();
            root.Delete(recursive: true);
        }
    }

    private static async Task UploadLargeFileAsync(ApiTestHost host)
    {
        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, Transport = host.CreateHandler(), MaxRetries = 0, Timeout = TimeSpan.FromMinutes(10) });
        await client.V1.Auth.Bootstrap.PostAsync(new Client.Generated.Models.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = "memory@example.com", Password = ApiTestHost.Password, DisplayName = "Memory" }, cancellationToken: Cancellation);
        await client.V1.Auth.SignIn.PostAsync(new Client.Generated.Models.SignInRequest { Email = "memory@example.com", Password = ApiTestHost.Password }, cancellationToken: Cancellation);
        var team = await client.V1.Workspaces.PostAsync(new Client.Generated.Models.CreateWorkspaceRequest { Name = "Memory" }, cancellationToken: Cancellation);
        client.Workspace = team!.Id;
        await SendAsync<JsonElement>(client, HttpMethod.Post, "api/v1/provider-instances", new { providerId = Testing.Models.ScriptedModelProvider.ProviderId, name = Instance, apiKey = Testing.Models.ScriptedModelProvider.ValidKey }, HttpStatusCode.Created);
        var (dataset, _) = await CreateAsync(client, new { name = "Large files", embeddingModel = EmbeddingModel });

        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        var peak = baseline;
        using var sampling = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!sampling.IsCancellationRequested)
            {
                peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: false));
                await Task.Delay(20, CancellationToken.None);
            }
        }, CancellationToken.None);

        using var body = new MultipartFormDataContent();
        body.Add(new StreamContent(new GeneratedText(Size), 81_920), "files", "large.txt");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/datasets/{dataset.GetProperty("id").GetString()}/documents", UriKind.Relative)) { Content = body };
        using var response = await client.Http.SendAsync(request, Cancellation);
        await sampling.CancelAsync();
        await sampler;

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancellation));
        (await Uploads.JsonAsync(response)).EnumerateArray().Single().GetProperty("sizeBytes").GetInt64().Should().Be(Size);
        (peak - baseline).Should().BeLessThanOrEqualTo(64L * 1024 * 1024, "the file is streamed, never held whole");
    }
}

/// <summary>The stream that reads an upload's parts one after another.</summary>
[Trait("Category", "Unit")]
public sealed class PartsStreamTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static async Task<(Testing.Plugins.InMemoryBlobStore Store, BlobKey[] Keys)> PartsAsync(params string[] parts)
    {
        var store = new Testing.Plugins.InMemoryBlobStore();
        var workspace = WorkspaceId.New();
        var keys = parts.Select((_, index) => BlobKey.Temporary(workspace, $"part-{index}")).ToArray();
        for (var index = 0; index < parts.Length; index++)
        {
            using var content = new MemoryStream(Uploads.Text(parts[index]));
            await store.PutAsync(keys[index], content, null, Cancellation);
        }

        return (store, keys);
    }

    [Fact]
    public async Task The_parts__read_as_one_stream_in_order()
    {
        var (store, keys) = await PartsAsync("one ", "", "two");
        await using var stream = new PartsStream(store, keys);
        using var copy = new MemoryStream();

        await stream.CopyToAsync(copy, Cancellation);

        System.Text.Encoding.UTF8.GetString(copy.ToArray()).Should().Be("one two");
        Func<byte[], int, int, CancellationToken, Task<int>> readArray = stream.ReadAsync;
        (await readArray(new byte[4], 0, 4, Cancellation)).Should().Be(0, "the parts are read to the end");
    }

    [Fact]
    public async Task It_reads_forward_only__and_disposing_it_midway_closes_the_open_part()
    {
        var (store, keys) = await PartsAsync("abcdef");
        var stream = new PartsStream(store, keys);
        var synchronous = new PartsStream(store, keys);
        (await stream.ReadAsync(new byte[2], Cancellation)).Should().Be(2);
        (await synchronous.ReadAsync(new byte[2], Cancellation)).Should().Be(2);

        stream.CanRead.Should().BeTrue();
        stream.CanSeek.Should().BeFalse();
        stream.CanWrite.Should().BeFalse();
        var flush = () => stream.Flush();
        flush.Should().NotThrow();
        new Action[]
        {
            () => _ = stream.Length,
            () => _ = stream.Position,
            () => stream.Position = 0,
            () => stream.Seek(0, SeekOrigin.Begin),
            () => stream.SetLength(1),
            () => stream.Write([1], 0, 1),
            () => stream.ReadExactly(new byte[1], 0, 1),
        }.Should().AllSatisfy(act => act.Should().Throw<NotSupportedException>());

        await stream.DisposeAsync();
        var dispose = () => synchronous.Dispose();
        dispose.Should().NotThrow();
    }
}
