using System.Text;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Storage;
using PrismRag.Plugins.Storage.FileSystem;
using PrismRag.Plugins.Storage.S3;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Storage.Tests;

/// <summary>
/// <c>prism-rag admin storage migrate</c> (WP-9.6): the blobs of a file-system store copied into an S3-compatible one, each
/// verified by its hash; a migration that stopped carries on where it was, and a copy that reads back different fails.
/// </summary>
[Trait("Category", "Integration")]
public sealed class StorageMigrationTests(S3Server server) : IClassFixture<S3Server>, IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("prismrag-migration-");

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_blob_of_both_roots__is_copied_with_its_media_type_and_verified__and_a_second_run_skips_them_all()
    {
        var source = Source();
        using var target = new S3BlobStore(server.Options(), TimeProvider.System);
        var workspace = WorkspaceId.New();
        var keys = new[] { BlobKey.Temporary(workspace, "a.txt"), BlobKey.Artifact(workspace, "artifact", "report with spaces.md"), BlobKey.ModelPack("c-balanced", "layout.onnx") };
        foreach (var key in keys)
        {
            await source.PutAsync(key, Text(key.Value), new BlobPutOptions { ContentType = "text/plain" }, Cancellation);
        }

        var first = await BlobMigrator.CopyAsync(source, target, BlobPrefix.Roots, null, Cancellation);
        var second = await BlobMigrator.CopyAsync(source, target, BlobPrefix.Roots, null, Cancellation);

        first.Should().Be(new BlobMigrationResult(3, 0, keys.Sum(key => (long)Encoding.UTF8.GetByteCount(key.Value))));
        second.Should().Be(new BlobMigrationResult(0, 3, 0));
        foreach (var key in keys)
        {
            (await ReadAsync(target, key)).Should().Be(key.Value);
            (await target.HeadAsync(key, Cancellation))!.ContentType.Should().Be("text/plain");
        }
    }

    [Fact]
    public async Task A_migration_that_stopped_halfway__carries_on_where_it_was()
    {
        var source = Source();
        using var target = new S3BlobStore(server.Options(), TimeProvider.System);
        var workspace = WorkspaceId.New();
        for (var index = 0; index < 150; index++)
        {
            await source.PutAsync(BlobKey.Temporary(workspace, $"blob-{index:D3}.txt"), Text($"content {index}"), null, Cancellation);
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var stopped = () => BlobMigrator.CopyAsync(source, target, [BlobPrefix.ForWorkspace(workspace)], async (_, _) =>
        {
            // The host stops after the first hundred blobs.
            await stop.CancelAsync();
        }, stop.Token);
        await stopped.Should().ThrowAsync<OperationCanceledException>();
        var resumed = await BlobMigrator.CopyAsync(source, target, [BlobPrefix.ForWorkspace(workspace)], null, Cancellation);

        resumed.Copied.Should().BeInRange(49, 50, "the hundred before the stop are held already");
        (resumed.Copied + resumed.Skipped).Should().Be(150);
    }

    [Fact]
    public async Task A_copy_that_reads_back_different_from_its_source__fails_the_migration()
    {
        var source = Source();
        var key = BlobKey.Temporary(WorkspaceId.New(), "fragile.txt");
        await source.PutAsync(key, Text("the original"), null, Cancellation);
        var target = new Altering(new FileSystemBlobStore(new FileSystemBlobOptions { Root = Path.Combine(_root.FullName, "target"), FsyncOnWrite = false }, TimeProvider.System));

        var act = () => BlobMigrator.CopyAsync(source, target, BlobPrefix.Roots, null, Cancellation);

        await act.Should().ThrowAsync<PermanentPortException>().WithMessage("*differs from its source*");
    }

    public void Dispose() => _root.Delete(recursive: true);

    private static MemoryStream Text(string text) => new(Encoding.UTF8.GetBytes(text));

    private static async Task<string> ReadAsync(IBlobStore store, BlobKey key)
    {
        await using var stream = await store.OpenReadAsync(key, null, Cancellation);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(Cancellation);
    }

    private FileSystemBlobStore Source() => new(new FileSystemBlobOptions { Root = Path.Combine(_root.FullName, $"source-{IdFactory.System.NewGuid():N}"), FsyncOnWrite = false }, TimeProvider.System);

    /// <summary>A store whose writes keep one byte other than what was sent, as a faulty disk or proxy might.</summary>
    private sealed class Altering(IBlobStore inner) : IBlobStore
    {
        public BlobCapabilities Capabilities => inner.Capabilities;

        public async Task<BlobInfo> PutAsync(BlobKey key, Stream content, BlobPutOptions? options, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            var bytes = buffer.ToArray();
            bytes[0] ^= 0xFF;
            return await inner.PutAsync(key, new MemoryStream(bytes), options, cancellationToken);
        }

        public Task<Stream> OpenReadAsync(BlobKey key, ByteRange? range, CancellationToken cancellationToken) => inner.OpenReadAsync(key, range, cancellationToken);

        public Task<BlobInfo?> HeadAsync(BlobKey key, CancellationToken cancellationToken) => inner.HeadAsync(key, cancellationToken);

        public Task<bool> DeleteAsync(BlobKey key, CancellationToken cancellationToken) => inner.DeleteAsync(key, cancellationToken);

        public IAsyncEnumerable<BlobInfo> ListAsync(BlobPrefix prefix, CancellationToken cancellationToken) => inner.ListAsync(prefix, cancellationToken);

        public Task CopyAsync(BlobKey source, BlobKey destination, CancellationToken cancellationToken) => inner.CopyAsync(source, destination, cancellationToken);

        public Task<Uri?> CreateReadUrlAsync(BlobKey key, TimeSpan lifetime, CancellationToken cancellationToken) => inner.CreateReadUrlAsync(key, lifetime, cancellationToken);
    }
}
