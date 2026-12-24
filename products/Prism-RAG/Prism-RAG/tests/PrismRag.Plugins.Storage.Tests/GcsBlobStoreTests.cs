using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Google;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Conformance;
using PrismRag.Plugins.Storage.Gcs;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Storage.Tests;

/// <summary>
/// A server that speaks the Cloud Storage JSON API in a container (fake-gcs-server, BSD-2). A resumable upload goes to
/// the address the server names, so the server is told its own address on the host.
/// </summary>
public sealed class GcsServer : IAsyncLifetime
{
    /// <summary>The image, pinned.</summary>
    public const string Image = "fsouza/fake-gcs-server:1.56.1";

    private readonly int _port = FreePort();
    private readonly IContainer _container;

    public GcsServer() => _container = new ContainerBuilder(Image)
        .WithCommand("-scheme", "http", "-port", "4443", "-external-url", $"http://127.0.0.1:{_port}", "-public-host", $"127.0.0.1:{_port}")
        .WithPortBinding(_port, 4443)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(4443).ForPath("/storage/v1/b")))
        .Build();

    /// <summary>The settings of a store on a new bucket of the server.</summary>
    public GcsBlobOptions Options(string? prefix = null, int chunkSizeMegabytes = 8) => new()
    {
        Bucket = $"b{IdFactory.System.NewGuid():N}"[..30],
        BaseUri = new Uri($"http://127.0.0.1:{_port}/storage/v1/"),
        Unauthenticated = true,
        Prefix = prefix,
        ChunkSizeMegabytes = chunkSizeMegabytes,
        CreateBucket = true,
        ProjectId = "tests",
    };

    public ValueTask InitializeAsync() => new(_container.StartAsync());

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

public sealed class GcsBlobStoreFixture : BlobStoreFixture
{
    private readonly GcsServer _server = new();
    private GcsBlobStore? _store;

    public override IBlobStore Store => _store ?? throw new InvalidOperationException("The fixture has not started.");

    public override async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        _store = new GcsBlobStore(_server.Options(prefix: "deployment-a"), TimeProvider.System);
    }

    public override async ValueTask DisposeAsync()
    {
        _store?.Dispose();
        await _server.DisposeAsync();
        await base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class GcsBlobStoreConformance(GcsBlobStoreFixture fixture)
    : BlobStoreConformanceTests<GcsBlobStoreFixture>(fixture), IClassFixture<GcsBlobStoreFixture>;

[Trait("Category", "Integration")]
public sealed class GcsBlobStoreTests(GcsServer server) : IClassFixture<GcsServer>
{
    private readonly WorkspaceId _workspace = WorkspaceId.New();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_blob_larger_than_a_chunk__goes_up_in_a_resumable_upload__and_keeps_its_hash()
    {
        using var store = new GcsBlobStore(server.Options(chunkSizeMegabytes: 1), TimeProvider.System);
        var key = BlobKey.Temporary(_workspace, "chunks.bin");
        var content = new byte[(3 * 1024 * 1024) + 17];
        RandomNumberGenerator.Fill(content);

        var info = await store.PutAsync(key, new NonSeekable(content), new BlobPutOptions { ContentType = "application/octet-stream" }, Cancellation);

        info.Length.Should().Be(content.Length);
        info.Hash.Should().Be(ContentHash.OfBytes(content));
        (await ReadAsync(store, key, null)).Should().Equal(content);
        (await ReadAsync(store, key, new ByteRange(2 * 1024 * 1024, 100))).Should().Equal(content.AsSpan(2 * 1024 * 1024, 100).ToArray());
        (await ReadAsync(store, key, new ByteRange(content.Length))).Should().BeEmpty("a range that starts at the end is empty");
        (await store.HeadAsync(key, Cancellation))!.Hash.Should().Be(ContentHash.OfBytes(content), "the hash is added when the upload is complete");
        await FluentActions.Awaiting(() => store.OpenReadAsync(key, new ByteRange(content.Length + 10), Cancellation)).Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task A_resumable_write_without_overwrite__over_an_existing_blob__fails_and_keeps_the_first()
    {
        using var store = new GcsBlobStore(server.Options(chunkSizeMegabytes: 1), TimeProvider.System);
        var key = BlobKey.Temporary(_workspace, "kept.bin");
        await store.PutAsync(key, new MemoryStream(Encoding.UTF8.GetBytes("first")), null, Cancellation);

        var act = () => store.PutAsync(key, new NonSeekable(new byte[(2 * 1024 * 1024) + 1]), new BlobPutOptions { Overwrite = false }, Cancellation);

        await act.Should().ThrowAsync<PermanentPortException>();
        Encoding.UTF8.GetString(await ReadAsync(store, key, null)).Should().Be("first");
    }

    [Fact]
    public async Task Without_a_credential_that_signs__no_read_url_is_offered()
    {
        using var store = new GcsBlobStore(server.Options(), TimeProvider.System);

        store.Capabilities.HasFlag(BlobCapabilities.SignedUrls).Should().BeFalse();
        (await store.CreateReadUrlAsync(BlobKey.Temporary(_workspace, "x"), TimeSpan.FromMinutes(5), Cancellation)).Should().BeNull();
    }

    [Fact]
    public async Task The_health_check__creates_a_missing_bucket_when_asked__and_reports_a_server_it_cannot_reach()
    {
        using var check = new GcsHealthCheck(server.Options());
        using var unreachable = new GcsHealthCheck(new GcsBlobOptions { Bucket = "nowhere", BaseUri = new Uri("http://127.0.0.1:9/storage/v1/"), Unauthenticated = true });

        var created = await check.CheckHealthAsync(new(), Cancellation);
        var again = await check.CheckHealthAsync(new(), Cancellation);
        var failed = await unreachable.CheckHealthAsync(new(), Cancellation);

        created.Description.Should().Contain("created");
        again.Description.Should().Contain("can be read");
        failed.Status.Should().Be(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy);
    }

    private static async Task<byte[]> ReadAsync(IBlobStore store, BlobKey key, ByteRange? range)
    {
        await using var stream = await store.OpenReadAsync(key, range, Cancellation);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, Cancellation);
        return buffer.ToArray();
    }
}

[Trait("Category", "Unit")]
public sealed class GcsSigningTests : IDisposable
{
    private readonly string _keyFile = Path.GetTempFileName();

    // A service account key made for the test, so that nothing that looks like a key is committed.
    public GcsSigningTests()
    {
        using var rsa = RSA.Create(2048);
        File.WriteAllText(_keyFile, JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["type"] = "service_account",
            ["project_id"] = "tests",
            ["private_key_id"] = "k1",
            ["private_key"] = rsa.ExportPkcs8PrivateKeyPem(),
            ["client_email"] = "signer@tests.iam.gserviceaccount.com",
            ["client_id"] = "1",
            ["token_uri"] = "https://oauth2.googleapis.com/token",
        }));
    }

    [Fact]
    public async Task A_service_account_key__signs_a_v4_read_url_for_the_object_under_the_prefix()
    {
        var options = new GcsBlobOptions { Bucket = "bucket", CredentialsFile = _keyFile, Prefix = "deployment-a" };
        using var store = new GcsBlobStore(GcsBlobStore.CreateClient(options), GcsBlobStore.CreateSigner(options), options, TimeProvider.System);
        var key = BlobKey.Temporary(WorkspaceId.New(), "linked.txt");

        var url = await store.CreateReadUrlAsync(key, TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);

        store.Capabilities.HasFlag(BlobCapabilities.SignedUrls).Should().BeTrue();
        url!.Host.Should().Be("storage.googleapis.com");
        url.AbsolutePath.Should().StartWith("/bucket/deployment-a/").And.EndWith("linked.txt");
        url.Query.Should().Contain("X-Goog-Signature=").And.Contain("X-Goog-Expires=300");
    }

    [Fact]
    public void An_emulator_without_credentials__signs_nothing()
    {
        GcsBlobStore.CreateSigner(new GcsBlobOptions { Bucket = "b", Unauthenticated = true }).Should().BeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, typeof(PermanentPortException))]
    [InlineData(HttpStatusCode.PreconditionFailed, typeof(PermanentPortException))]
    [InlineData(HttpStatusCode.Forbidden, typeof(AuthenticationPortException))]
    [InlineData(HttpStatusCode.TooManyRequests, typeof(ThrottledPortException))]
    [InlineData(HttpStatusCode.BadGateway, typeof(TransientPortException))]
    [InlineData(HttpStatusCode.BadRequest, typeof(PermanentPortException))]
    public void A_service_error__becomes_the_ports_error_of_its_kind(HttpStatusCode status, Type expected)
    {
        GcsBlobStore.Translate(new GoogleApiException("storage", "refused") { HttpStatusCode = status }, null).Should().BeOfType(expected);
    }

    public void Dispose() => File.Delete(_keyFile);
}
