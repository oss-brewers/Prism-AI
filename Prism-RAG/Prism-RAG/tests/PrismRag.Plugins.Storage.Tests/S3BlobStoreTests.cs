using System.Net;
using System.Text;
using Amazon.S3;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Conformance;
using PrismRag.Plugins.Storage.S3;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Storage.Tests;

/// <summary>An S3-compatible server in a container (RustFS, Apache-2.0), with a bucket of its own for each store made on it.</summary>
public sealed class S3Server : IAsyncLifetime
{
    /// <summary>The image, pinned.</summary>
    public const string Image = "rustfs/rustfs:1.0.7";

    /// <summary>The server's access key id, for these tests only.</summary>
    public const string KeyId = "prismrag-tests";

    /// <summary>The server's secret, for these tests only.</summary>
    public const string Phrase = "s3-server-" + "test-only";

    private readonly IContainer _container = new ContainerBuilder(Image)
        .WithEnvironment("RUSTFS_ACCESS_KEY", KeyId)
        .WithEnvironment("RUSTFS_SECRET_KEY", Phrase)
        .WithPortBinding(9000, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(9000))
        .Build();

    /// <summary>The address of the server.</summary>
    public Uri ServiceUrl => new($"http://{_container.Hostname}:{_container.GetMappedPublicPort(9000)}");

    /// <summary>The settings of a store on a new bucket of the server.</summary>
    public S3BlobOptions Options(string? prefix = null, int partSizeMegabytes = 16) => new()
    {
        Bucket = $"b{IdFactory.System.NewGuid():N}"[..30],
        ServiceUrl = ServiceUrl,
        AccessKeyId = KeyId,
        SecretAccessKey = Phrase,
        Prefix = prefix,
        PartSizeMegabytes = partSizeMegabytes,
        CreateBucket = true,
    };

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();

        // The port opens before the server answers; a store that can list its bucket has a server.
        using var store = new S3BlobStore(Options(), TimeProvider.System);
        await Eventually(async () => await store.HeadAsync(BlobKey.Temporary(WorkspaceId.New(), "probe"), CancellationToken.None) is null);
    }

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    private static async Task Eventually(Func<Task<bool>> probe)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (await probe())
                {
                    return;
                }
            }
            catch (PortException) when (attempt < 60)
            {
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500));
        }
    }
}

public sealed class S3BlobStoreFixture : BlobStoreFixture
{
    private readonly S3Server _server = new();
    private S3BlobStore? _store;

    public override IBlobStore Store => _store ?? throw new InvalidOperationException("The fixture has not started.");

    public override async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        _store = new S3BlobStore(_server.Options(prefix: "deployment-a"), TimeProvider.System);
    }

    public override async ValueTask DisposeAsync()
    {
        _store?.Dispose();
        await _server.DisposeAsync();
        await base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class S3BlobStoreConformance(S3BlobStoreFixture fixture)
    : BlobStoreConformanceTests<S3BlobStoreFixture>(fixture), IClassFixture<S3BlobStoreFixture>;

[Trait("Category", "Integration")]
public sealed class S3BlobStoreTests(S3Server server) : IClassFixture<S3Server>
{
    private readonly WorkspaceId _workspace = WorkspaceId.New();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_signed_url__reads_the_blob_without_credentials__and_a_changed_one_is_refused()
    {
        using var store = new S3BlobStore(server.Options(), TimeProvider.System);
        var key = BlobKey.Temporary(_workspace, "linked.txt");
        await store.PutAsync(key, Text("signed content"), new BlobPutOptions { ContentType = "text/plain" }, Cancellation);

        var url = await store.CreateReadUrlAsync(key, TimeSpan.FromMinutes(5), Cancellation);
        await using var services = new ServiceCollection().AddHttpClient().BuildServiceProvider();
        var http = services.GetRequiredService<IHttpClientFactory>().CreateClient();
        var read = await http.GetStringAsync(url, Cancellation);
        using var tampered = await http.GetAsync(new Uri(url!.ToString().Replace("linked.txt", "other.txt", StringComparison.Ordinal)), Cancellation);

        read.Should().Be("signed content");
        tampered.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task An_object_larger_than_a_part__is_uploaded_in_parts__and_reads_back_whole_and_by_range()
    {
        using var store = new S3BlobStore(server.Options(partSizeMegabytes: 5), TimeProvider.System);
        var key = BlobKey.Temporary(_workspace, "parts.bin");
        var content = new byte[(12 * 1024 * 1024) + 17];
        System.Security.Cryptography.RandomNumberGenerator.Fill(content);

        var info = await store.PutAsync(key, new NonSeekable(content), new BlobPutOptions { ContentType = "application/octet-stream" }, Cancellation);

        info.Length.Should().Be(content.Length);
        info.Hash.Should().Be(ContentHash.OfBytes(content));
        (await ReadAsync(store, key, null)).Should().Equal(content);
        (await ReadAsync(store, key, new ByteRange(10 * 1024 * 1024, 100))).Should().Equal(content.AsSpan(10 * 1024 * 1024, 100).ToArray());
        (await ReadAsync(store, key, new ByteRange(content.Length))).Should().BeEmpty("a range that starts at the end is empty");
        (await store.HeadAsync(key, Cancellation))!.Length.Should().Be(content.Length);
    }

    [Fact]
    public async Task A_copy_in_parts__has_the_content__the_type_and_the_metadata_of_its_source()
    {
        // S3 copies at most 5 GiB in one request; the limits are lowered to what a test can copy (a part is at least 5 MiB).
        using var store = new S3BlobStore(server.Options(), TimeProvider.System) { SingleCopyLimit = 5 * 1024 * 1024, CopyPartSize = 5 * 1024 * 1024 };
        var (source, copy) = (BlobKey.Temporary(_workspace, "large.bin"), BlobKey.Temporary(_workspace, "large-copy.bin"));
        var content = new byte[(12 * 1024 * 1024) + 17];
        System.Security.Cryptography.RandomNumberGenerator.Fill(content);
        await store.PutAsync(source, new NonSeekable(content), new BlobPutOptions { ContentType = "application/pdf" }, Cancellation);

        await store.CopyAsync(source, copy, Cancellation);

        (await ReadAsync(store, copy, null)).Should().Equal(content);
        var info = (await store.HeadAsync(copy, Cancellation))!;
        info.ContentType.Should().Be("application/pdf");
        info.Hash.Should().Be(ContentHash.OfBytes(content), "a copy keeps the metadata of its source, the hash among it, whatever its size");
    }

    [Fact]
    public async Task A_write_in_parts_without_overwrite__over_an_existing_blob__fails_and_keeps_the_first()
    {
        using var store = new S3BlobStore(server.Options(partSizeMegabytes: 5), TimeProvider.System);
        var key = BlobKey.Temporary(_workspace, "kept.bin");
        await store.PutAsync(key, Text("first"), null, Cancellation);

        var act = () => store.PutAsync(key, new NonSeekable(new byte[6 * 1024 * 1024]), new BlobPutOptions { Overwrite = false }, Cancellation);

        await act.Should().ThrowAsync<PermanentPortException>();
        Encoding.UTF8.GetString(await ReadAsync(store, key, null)).Should().Be("first");
    }

    [Fact]
    public async Task A_whole_object__keeps_its_hash_and_metadata__and_a_range_beyond_the_end_is_refused()
    {
        using var store = new S3BlobStore(server.Options(), TimeProvider.System);
        var key = BlobKey.Temporary(_workspace, "described.txt");
        await store.PutAsync(key, Text("described"), new BlobPutOptions { Metadata = new Dictionary<string, string> { ["source"] = "upload" } }, Cancellation);

        var head = await store.HeadAsync(key, Cancellation);
        var beyond = () => store.OpenReadAsync(key, new ByteRange(100), Cancellation);

        head!.Hash.Should().Be(ContentHash.OfString("described"));
        await beyond.Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task Two_stores_with_their_own_prefixes_on_one_bucket__do_not_see_each_others_blobs()
    {
        var options = server.Options(prefix: "first");
        using var first = new S3BlobStore(options, TimeProvider.System);
        using var second = new S3BlobStore(new S3BlobOptions { Bucket = options.Bucket, ServiceUrl = options.ServiceUrl, AccessKeyId = options.AccessKeyId, SecretAccessKey = options.SecretAccessKey, Prefix = "/second/" }, TimeProvider.System);
        var key = BlobKey.Temporary(_workspace, "mine.txt");
        await first.PutAsync(key, Text("first"), null, Cancellation);

        (await second.HeadAsync(key, Cancellation)).Should().BeNull();
        (await ListAsync(second)).Should().BeEmpty();
        (await ListAsync(first)).Select(info => info.Key).Should().Equal(key);
    }

    [Fact]
    public async Task The_health_check__creates_a_missing_bucket_when_asked__and_reports_a_server_it_cannot_reach()
    {
        var options = server.Options();
        using var check = new S3HealthCheck(options);
        using var unreachable = new S3HealthCheck(new S3BlobOptions { Bucket = "nowhere", ServiceUrl = new Uri("http://127.0.0.1:9"), AccessKeyId = S3Server.KeyId, SecretAccessKey = S3Server.Phrase });

        var created = await check.CheckHealthAsync(new(), Cancellation);
        var again = await check.CheckHealthAsync(new(), Cancellation);
        var failed = await unreachable.CheckHealthAsync(new(), Cancellation);

        created.Status.Should().Be(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy);
        created.Description.Should().Contain("created");
        again.Description.Should().Contain("can be read");
        failed.Status.Should().Be(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task Credentials_the_server_does_not_know__are_refused_as_an_authentication_failure()
    {
        var options = server.Options();
        using var known = new S3BlobStore(options, TimeProvider.System);
        await known.PutAsync(BlobKey.Temporary(_workspace, "made.txt"), Text("bucket made"), null, Cancellation);
        using var store = new S3BlobStore(new S3BlobOptions { Bucket = options.Bucket, ServiceUrl = options.ServiceUrl, AccessKeyId = "unknown", SecretAccessKey = "unknown-" + "phrase" }, TimeProvider.System);

        var act = () => store.PutAsync(BlobKey.Temporary(_workspace, "refused.txt"), Text("no"), null, Cancellation);

        await act.Should().ThrowAsync<AuthenticationPortException>();
    }

    private static MemoryStream Text(string text) => new(Encoding.UTF8.GetBytes(text));

    private static async Task<byte[]> ReadAsync(IBlobStore store, BlobKey key, ByteRange? range)
    {
        await using var stream = await store.OpenReadAsync(key, range, Cancellation);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, Cancellation);
        return buffer.ToArray();
    }

    private async Task<List<BlobInfo>> ListAsync(IBlobStore store)
    {
        var infos = new List<BlobInfo>();
        await foreach (var info in store.ListAsync(BlobPrefix.ForWorkspace(_workspace), Cancellation))
        {
            infos.Add(info);
        }

        return infos;
    }
}

[Trait("Category", "Unit")]
public sealed class S3ErrorTests
{
    [Theory]
    [InlineData(HttpStatusCode.NotFound, null, typeof(PermanentPortException))]
    [InlineData(HttpStatusCode.PreconditionFailed, null, typeof(PermanentPortException))]
    [InlineData(HttpStatusCode.Forbidden, null, typeof(AuthenticationPortException))]
    [InlineData(HttpStatusCode.ServiceUnavailable, "SlowDown", typeof(ThrottledPortException))]
    [InlineData(HttpStatusCode.TooManyRequests, null, typeof(ThrottledPortException))]
    [InlineData(HttpStatusCode.InternalServerError, null, typeof(TransientPortException))]
    [InlineData(HttpStatusCode.BadRequest, null, typeof(PermanentPortException))]
    public void A_service_error__becomes_the_ports_error_of_its_kind(HttpStatusCode status, string? code, Type expected)
    {
        var error = new AmazonS3Exception("refused") { StatusCode = status, ErrorCode = code };

        S3BlobStore.Translate(error, BlobKey.Temporary(WorkspaceId.New(), "x")).Should().BeOfType(expected);
    }

    [Fact]
    public void A_network_failure__is_transient()
    {
        S3BlobStore.Translate(new Amazon.Runtime.AmazonClientException("no route"), null).Should().BeOfType<TransientPortException>();
    }

    [Fact]
    public void A_key_id_without_its_secret__is_refused_when_the_client_is_made()
    {
        var act = () => S3BlobStore.CreateClient(new S3BlobOptions { Bucket = "b", AccessKeyId = "id" });

        act.Should().Throw<InvalidOperationException>().WithMessage("*SecretAccessKey*");
    }

    [Fact]
    public void The_secret__is_read_from_its_file__and_amazon_s3_is_reached_in_the_region()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "from-the-" + "file\n");
            using var client = S3BlobStore.CreateClient(new S3BlobOptions { Bucket = "b", Region = "eu-west-2", AccessKeyId = "id", SecretAccessKeyFile = file });

            client.Config.RegionEndpoint.Should().Be(Amazon.RegionEndpoint.EUWest2);
            ((AmazonS3Config)client.Config).ForcePathStyle.Should().BeFalse();
        }
        finally
        {
            File.Delete(file);
        }
    }
}

/// <summary>A stream that cannot seek or tell its length, as an upload from a request body is.</summary>
internal sealed class NonSeekable(byte[] content) : Stream
{
    private int _position;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var take = Math.Min(Math.Min(count, 65_536), content.Length - _position);
        content.AsSpan(_position, take).CopyTo(buffer.AsSpan(offset));
        _position += take;
        return take;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
