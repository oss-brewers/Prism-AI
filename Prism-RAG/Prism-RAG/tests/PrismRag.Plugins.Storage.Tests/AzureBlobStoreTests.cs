using System.Net;
using System.Text;
using Azure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Conformance;
using PrismRag.Plugins.Storage.AzureBlob;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using Testcontainers.Azurite;

namespace PrismRag.Plugins.Storage.Tests;

/// <summary>The Azure Storage emulator in a container, with a container of its own for each store made on it.</summary>
public sealed class AzureServer : IAsyncLifetime
{
    /// <summary>The image, pinned.</summary>
    public const string Image = "mcr.microsoft.com/azure-storage/azurite:3.38.0";

    private readonly AzuriteContainer _container = new AzuriteBuilder(Image).WithInMemoryPersistence().WithCommand("--skipApiVersionCheck").Build();

    /// <summary>The settings of a store on a new container of the emulator.</summary>
    public AzureBlobOptions Options(string? prefix = null, int blockSizeMegabytes = 8) => new()
    {
        Container = $"c{IdFactory.System.NewGuid():N}"[..30],
        ConnectionString = _container.GetConnectionString(),
        Prefix = prefix,
        BlockSizeMegabytes = blockSizeMegabytes,
        CreateContainer = true,
    };

    public ValueTask InitializeAsync() => new(_container.StartAsync());

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}

public sealed class AzureBlobStoreFixture : BlobStoreFixture
{
    private readonly AzureServer _server = new();
    private AzureBlobStore? _store;

    public override IBlobStore Store => _store ?? throw new InvalidOperationException("The fixture has not started.");

    public override async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        _store = new AzureBlobStore(_server.Options(prefix: "deployment-a"), TimeProvider.System);
    }

    public override async ValueTask DisposeAsync()
    {
        _store?.Dispose();
        await _server.DisposeAsync();
        await base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class AzureBlobStoreConformance(AzureBlobStoreFixture fixture)
    : BlobStoreConformanceTests<AzureBlobStoreFixture>(fixture), IClassFixture<AzureBlobStoreFixture>;

[Trait("Category", "Integration")]
public sealed class AzureBlobStoreTests(AzureServer server) : IClassFixture<AzureServer>
{
    private readonly WorkspaceId _workspace = WorkspaceId.New();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_signed_url__reads_the_blob_without_credentials__and_a_changed_one_is_refused()
    {
        using var store = new AzureBlobStore(server.Options(), TimeProvider.System);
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
    public async Task A_blob_larger_than_a_block__is_staged_in_blocks__and_reads_back_whole_and_by_range_with_its_hash()
    {
        using var store = new AzureBlobStore(server.Options(blockSizeMegabytes: 1), TimeProvider.System);
        var key = BlobKey.Temporary(_workspace, "blocks.bin");
        var content = new byte[(3 * 1024 * 1024) + 17];
        System.Security.Cryptography.RandomNumberGenerator.Fill(content);

        var info = await store.PutAsync(key, new NonSeekable(content), new BlobPutOptions { ContentType = "application/octet-stream" }, Cancellation);

        info.Length.Should().Be(content.Length);
        info.Hash.Should().Be(ContentHash.OfBytes(content));
        (await ReadAsync(store, key, null)).Should().Equal(content);
        (await ReadAsync(store, key, new ByteRange(2 * 1024 * 1024, 100))).Should().Equal(content.AsSpan(2 * 1024 * 1024, 100).ToArray());
        (await ReadAsync(store, key, new ByteRange(content.Length))).Should().BeEmpty("a range that starts at the end is empty");
        (await store.HeadAsync(key, Cancellation))!.Hash.Should().Be(ContentHash.OfBytes(content), "the hash is committed with the blocks");
        await FluentActions.Awaiting(() => store.OpenReadAsync(key, new ByteRange(content.Length + 10), Cancellation)).Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task A_write_in_blocks_without_overwrite__over_an_existing_blob__fails_and_keeps_the_first()
    {
        using var store = new AzureBlobStore(server.Options(blockSizeMegabytes: 1), TimeProvider.System);
        var key = BlobKey.Temporary(_workspace, "kept.bin");
        await store.PutAsync(key, Text("first"), null, Cancellation);

        var act = () => store.PutAsync(key, new NonSeekable(new byte[(2 * 1024 * 1024) + 1]), new BlobPutOptions { Overwrite = false }, Cancellation);

        await act.Should().ThrowAsync<PermanentPortException>();
        Encoding.UTF8.GetString(await ReadAsync(store, key, null)).Should().Be("first");
    }

    [Fact]
    public async Task A_listing_of_a_container_not_made_yet__is_empty__and_two_prefixes_do_not_see_each_other()
    {
        var options = server.Options(prefix: "first");
        using var first = new AzureBlobStore(options, TimeProvider.System);
        (await ListAsync(first)).Should().BeEmpty("the container is made with the first write");

        using var second = new AzureBlobStore(new AzureBlobOptions { Container = options.Container, ConnectionString = options.ConnectionString, Prefix = "/second/" }, TimeProvider.System);
        var key = BlobKey.Temporary(_workspace, "mine.txt");
        await first.PutAsync(key, Text("first"), null, Cancellation);

        (await second.HeadAsync(key, Cancellation)).Should().BeNull();
        (await ListAsync(second)).Should().BeEmpty();
        (await ListAsync(first)).Select(info => info.Key).Should().Equal(key);
    }

    [Fact]
    public async Task The_health_check__creates_a_missing_container_when_asked__and_reports_one_it_cannot_read()
    {
        var options = server.Options();
        var check = new AzureBlobHealthCheck(options);
        var missing = new AzureBlobHealthCheck(new AzureBlobOptions { Container = "missing", ConnectionString = options.ConnectionString });

        var created = await check.CheckHealthAsync(new(), Cancellation);
        var again = await check.CheckHealthAsync(new(), Cancellation);
        var failed = await missing.CheckHealthAsync(new(), Cancellation);

        created.Description.Should().Contain("created");
        again.Status.Should().Be(HealthStatus.Healthy);
        again.Description.Should().Contain("can be read");
        failed.Status.Should().Be(HealthStatus.Unhealthy);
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
public sealed class AzureBlobErrorTests
{
    [Theory]
    [InlineData(404, typeof(PermanentPortException))]
    [InlineData(409, typeof(PermanentPortException))]
    [InlineData(412, typeof(PermanentPortException))]
    [InlineData(403, typeof(AuthenticationPortException))]
    [InlineData(503, typeof(ThrottledPortException))]
    [InlineData(500, typeof(TransientPortException))]
    [InlineData(0, typeof(TransientPortException))]
    [InlineData(400, typeof(PermanentPortException))]
    public void A_service_error__becomes_the_ports_error_of_its_kind(int status, Type expected)
    {
        AzureBlobStore.Translate(new RequestFailedException(status, "refused"), BlobKey.Temporary(WorkspaceId.New(), "x")).Should().BeOfType(expected);
    }

    [Fact]
    public void Settings_without_a_connection_string_or_an_address__are_refused()
    {
        var act = () => AzureBlobStore.CreateContainerClient(new AzureBlobOptions { Container = "c" });

        act.Should().Throw<InvalidOperationException>().WithMessage("*ServiceUri*");
    }

    [Fact]
    public void An_address__is_reached_with_the_hosts_identity__and_signs_urls_with_a_delegation_key()
    {
        var client = AzureBlobStore.CreateContainerClient(new AzureBlobOptions { Container = "c", ServiceUri = new Uri("https://account.blob.core.windows.net"), ManagedIdentityClientId = "client" });

        client.Uri.Should().Be(new Uri("https://account.blob.core.windows.net/c"));
        client.CanGenerateSasUri.Should().BeFalse("a token credential signs nothing itself; a user delegation key does");
    }
}
