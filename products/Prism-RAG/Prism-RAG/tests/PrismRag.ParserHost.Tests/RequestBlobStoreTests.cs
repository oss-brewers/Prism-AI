using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.ParserHost.Tests;

[Trait("Category", "Unit")]
public sealed class RequestBlobStoreTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("prismrag-blobs-").FullName;
    private readonly RequestBlobStore _store = new(TimeProvider.System);
    private readonly WorkspaceId _workspace = WorkspaceId.New();
    private readonly DocumentId _document = DocumentId.New();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private BlobKey Image(char digit) => BlobKey.DocumentImage(_workspace, _document, new string(digit, 64), "png");

    private async Task PutAsync(BlobKey key, byte[] content, bool overwrite = true)
    {
        using var stream = new MemoryStream(content);
        await _store.PutAsync(key, stream, new BlobPutOptions { ContentType = "image/png", Overwrite = overwrite }, TestContext.Current.CancellationToken);
    }

    private async Task<byte[]> ReadAsync(BlobKey key, ByteRange? range = null)
    {
        await using var stream = await _store.OpenReadAsync(key, range, TestContext.Current.CancellationToken);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, TestContext.Current.CancellationToken);
        return copy.ToArray();
    }

    [Fact]
    public async Task What_an_operation_stores__goes_to_files_of_its_folder__and_can_be_read_back()
    {
        using var scope = _store.Begin(_folder);

        await PutAsync(Image('a'), [1, 2, 3, 4]);
        await PutAsync(Image('b'), [9]);
        await PutAsync(Image('a'), [5, 6]);

        scope.Blobs.Select(blob => blob.Key).Should().Equal(Image('b').Value, Image('a').Value);
        scope.Blobs.Should().OnlyContain(blob => blob.ContentType == "image/png" && File.Exists(Path.Combine(_folder, blob.File)));
        (await ReadAsync(Image('a'))).Should().Equal(5, 6);
        (await ReadAsync(Image('a'), new ByteRange(1))).Should().Equal(6);
        (await _store.HeadAsync(Image('a'), TestContext.Current.CancellationToken))!.Length.Should().Be(2);
        (await _store.HeadAsync(Image('c'), TestContext.Current.CancellationToken)).Should().BeNull();
        _store.Capabilities.Should().Be(BlobCapabilities.None);
        (await _store.CreateReadUrlAsync(Image('a'), TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Fact]
    public async Task Blobs__are_listed_copied_and_deleted_within_the_operation()
    {
        using var scope = _store.Begin(_folder);
        await PutAsync(Image('a'), [1]);

        await _store.CopyAsync(Image('a'), Image('b'), TestContext.Current.CancellationToken);
        var listed = await _store.ListAsync(BlobPrefix.ForDocument(_workspace, _document), TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
        var elsewhere = await _store.ListAsync(BlobPrefix.ForDocument(_workspace, DocumentId.New()), TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);

        listed.Select(info => info.Key).Should().BeEquivalentTo([Image('a'), Image('b')]);
        elsewhere.Should().BeEmpty();
        (await ReadAsync(Image('b'))).Should().Equal(1);
        (await _store.DeleteAsync(Image('a'), TestContext.Current.CancellationToken)).Should().BeTrue();
        (await _store.DeleteAsync(Image('a'), TestContext.Current.CancellationToken)).Should().BeFalse();
        scope.Blobs.Select(blob => blob.Key).Should().Equal(Image('b').Value);
    }

    [Fact]
    public async Task What_the_operation_did_not_store__cannot_be_read_or_copied__and_a_kept_key_is_not_overwritten()
    {
        using var scope = _store.Begin(_folder);
        await PutAsync(Image('a'), [1]);

        await FluentActions.Awaiting(() => ReadAsync(Image('z'))).Should().ThrowAsync<PermanentPortException>().WithMessage("*only what the operation stored*");
        await FluentActions.Awaiting(() => _store.CopyAsync(Image('z'), Image('y'), TestContext.Current.CancellationToken)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => PutAsync(Image('a'), [2], overwrite: false)).Should().ThrowAsync<PermanentPortException>().WithMessage("*exists*");
    }

    [Fact]
    public async Task Outside_an_operation__nothing_can_be_stored()
    {
        using (_store.Begin(_folder))
        {
        }

        await FluentActions.Awaiting(() => PutAsync(Image('a'), [1])).Should().ThrowAsync<InvalidOperationException>().WithMessage("*only during an operation*");
    }
}
