using System.Security.Cryptography;
using System.Text;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conformance;

/// <summary>
/// <c>TCK-BLOB</c>: what every <see cref="IBlobStore"/> must do. Derive one class per store and supply a fixture.
/// </summary>
/// <typeparam name="TFixture">The fixture that creates the store.</typeparam>
public abstract class BlobStoreConformanceTests<TFixture>(TFixture fixture) : ConformanceTests<TFixture>(fixture)
    where TFixture : BlobStoreFixture
{
    private readonly WorkspaceId _workspace = WorkspaceId.New();

    private IBlobStore Store => Fixture.Store;

    [Fact]
    public async Task Put_then_get__returns_the_same_bytes()
    {
        var key = BlobKey.Temporary(_workspace, "plain.bin");
        var content = RandomNumberGenerator.GetBytes(100_000);

        var info = await Store.PutAsync(key, new MemoryStream(content), new BlobPutOptions { ContentType = "application/octet-stream" }, Cancellation);
        var read = await ReadAllAsync(key);

        read.Should().Equal(content);
        info.Key.Should().Be(key);
        info.Length.Should().Be(content.Length);
        var head = await Store.HeadAsync(key, Cancellation);
        head.Should().NotBeNull();
        head!.Length.Should().Be(content.Length);
        head.ContentType.Should().Be("application/octet-stream");
    }

    [Fact]
    public async Task Put_then_get__an_empty_blob__is_empty()
    {
        var key = BlobKey.Temporary(_workspace, "empty.bin");

        var info = await Store.PutAsync(key, new MemoryStream(), null, Cancellation);

        info.Length.Should().Be(0);
        (await ReadAllAsync(key)).Should().BeEmpty();
    }

    [Fact]
    public async Task Put_then_get__a_large_object__streams_with_bounded_memory()
    {
        var key = BlobKey.Temporary(_workspace, "large.bin");
        var length = Fixture.LargeObjectBytes;
        using var source = new PatternStream(length);
        var before = GC.GetTotalMemory(forceFullCollection: true);

        var info = await Store.PutAsync(key, source, null, Cancellation);
        var during = GC.GetTotalMemory(forceFullCollection: false);

        info.Length.Should().Be(length);
        await using var stream = await Store.OpenReadAsync(key, null, Cancellation);
        var hash = await SHA256.HashDataAsync(stream, Cancellation);
        hash.Should().Equal(source.Hash, "what was read back is what was written");

        if (!Fixture.HoldsContentInMemory)
        {
            (during - before).Should().BeLessThan(64L * 1024 * 1024, "a store streams a large object and does not hold it in memory");
        }

        await Store.DeleteAsync(key, Cancellation);
    }

    [Fact]
    public async Task OpenRead__a_range__returns_only_those_bytes()
    {
        Requires(Store.Capabilities, BlobCapabilities.RangedReads);
        var key = BlobKey.Temporary(_workspace, "ranged.bin");
        var content = Enumerable.Range(0, 200_000).Select(index => (byte)(index % 251)).ToArray();
        await Store.PutAsync(key, new MemoryStream(content), null, Cancellation);

        (await ReadAllAsync(key, new ByteRange(1_000, 500))).Should().Equal(content[1_000..1_500]);
        (await ReadAllAsync(key, new ByteRange(199_990))).Should().Equal(content[199_990..], "a range without a length runs to the end");
        (await ReadAllAsync(key, new ByteRange(199_990, 500))).Should().Equal(content[199_990..], "a range that overruns the blob stops at its end");
        (await ReadAllAsync(key, new ByteRange(0, 1))).Should().Equal(content[..1]);
    }

    [Fact]
    public async Task Head__of_a_missing_blob__returns_null()
    {
        (await Store.HeadAsync(BlobKey.Temporary(_workspace, "missing.bin"), Cancellation)).Should().BeNull();
    }

    [Fact]
    public async Task OpenRead__of_a_missing_blob__fails_permanently()
    {
        var act = () => Store.OpenReadAsync(BlobKey.Temporary(_workspace, "missing.bin"), null, Cancellation);

        await act.Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task Put__over_an_existing_blob__replaces_it()
    {
        var key = BlobKey.Temporary(_workspace, "overwritten.txt");
        await Store.PutAsync(key, Text("first version"), null, Cancellation);

        var info = await Store.PutAsync(key, Text("second"), new BlobPutOptions { Overwrite = true }, Cancellation);

        info.Length.Should().Be(6);
        Encoding.UTF8.GetString(await ReadAllAsync(key)).Should().Be("second");
    }

    [Fact]
    public async Task Put__without_overwrite_over_an_existing_blob__fails_and_keeps_the_first()
    {
        var key = BlobKey.Temporary(_workspace, "kept.txt");
        await Store.PutAsync(key, Text("first"), new BlobPutOptions { Overwrite = false }, Cancellation);

        var act = () => Store.PutAsync(key, Text("second"), new BlobPutOptions { Overwrite = false }, Cancellation);

        await act.Should().ThrowAsync<PermanentPortException>();
        Encoding.UTF8.GetString(await ReadAllAsync(key)).Should().Be("first");
    }

    [Fact]
    public async Task Delete__is_idempotent()
    {
        var key = BlobKey.Temporary(_workspace, "deleted.txt");
        await Store.PutAsync(key, Text("gone soon"), null, Cancellation);

        (await Store.DeleteAsync(key, Cancellation)).Should().BeTrue();
        (await Store.DeleteAsync(key, Cancellation)).Should().BeFalse("there was nothing left to delete, and that is not an error");
        (await Store.HeadAsync(key, Cancellation)).Should().BeNull();
    }

    [Fact]
    public async Task List__by_prefix__returns_only_that_prefix()
    {
        var other = WorkspaceId.New();
        var document = DocumentId.New();
        var parsed = BlobKey.StageResult(_workspace, document, "parse", "k1", "parsed.json");
        var chunks = BlobKey.StageResult(_workspace, document, "chunk", "k1", "chunks.jsonl");
        var elsewhere = BlobKey.StageResult(_workspace, DocumentId.New(), "parse", "k1", "parsed.json");
        var foreign = BlobKey.StageResult(other, document, "parse", "k1", "parsed.json");
        foreach (var key in new[] { parsed, chunks, elsewhere, foreign })
        {
            await Store.PutAsync(key, Text(key.Value), null, Cancellation);
        }

        var ofDocument = await ListAsync(BlobPrefix.ForDocument(_workspace, document));
        var ofWorkspace = await ListAsync(BlobPrefix.ForWorkspace(_workspace));
        var ofNothing = await ListAsync(BlobPrefix.ForDocument(_workspace, DocumentId.New()));

        ofDocument.Select(info => info.Key).Should().BeEquivalentTo([parsed, chunks]);
        ofWorkspace.Select(info => info.Key).Should().Contain([parsed, chunks, elsewhere]).And.NotContain(foreign);
        ofNothing.Should().BeEmpty();
    }

    [Fact]
    public async Task Copy__creates_an_independent_blob_with_the_same_content()
    {
        var source = BlobKey.Temporary(_workspace, "source.txt");
        var destination = BlobKey.Temporary(_workspace, "destination.txt");
        await Store.PutAsync(source, Text("copied"), new BlobPutOptions { ContentType = "text/plain" }, Cancellation);

        await Store.CopyAsync(source, destination, Cancellation);
        await Store.DeleteAsync(source, Cancellation);

        Encoding.UTF8.GetString(await ReadAllAsync(destination)).Should().Be("copied");
        (await Store.HeadAsync(destination, Cancellation))!.ContentType.Should().Be("text/plain");
    }

    [Fact]
    public async Task Copy__of_a_missing_blob__fails_permanently()
    {
        var act = () => Store.CopyAsync(BlobKey.Temporary(_workspace, "missing.txt"), BlobKey.Temporary(_workspace, "copy.txt"), Cancellation);

        await act.Should().ThrowAsync<PermanentPortException>();
    }

    [Theory]
    [InlineData("with space.txt")]
    [InlineData("Ünïcödé-文件-ファイル.txt")]
    [InlineData("percent%20and+plus&ampersand=equals.txt")]
    [InlineData("hash#question?semi;colon.txt")]
    public async Task Keys__with_unicode_spaces_and_reserved_characters__round_trip(string name)
    {
        var key = BlobKey.Artifact(_workspace, "artifact", name);
        await Store.PutAsync(key, Text(name), null, Cancellation);

        Encoding.UTF8.GetString(await ReadAllAsync(key)).Should().Be(name);
        (await ListAsync(BlobPrefix.ForWorkspace(_workspace))).Select(info => info.Key).Should().Contain(key, "a listing returns the key exactly as it was written");
        (await Store.DeleteAsync(key, Cancellation)).Should().BeTrue();
    }

    [Fact]
    public async Task CreateReadUrl__returns_null_unless_the_store_signs_urls()
    {
        var key = BlobKey.Temporary(_workspace, "linked.txt");
        await Store.PutAsync(key, Text("linked"), null, Cancellation);

        var url = await Store.CreateReadUrlAsync(key, TimeSpan.FromMinutes(5), Cancellation);

        if (Store.Capabilities.HasFlag(BlobCapabilities.SignedUrls))
        {
            url.Should().NotBeNull();
            url!.IsAbsoluteUri.Should().BeTrue();
        }
        else
        {
            url.Should().BeNull();
        }
    }

    private static MemoryStream Text(string text) => new(Encoding.UTF8.GetBytes(text));

    private async Task<byte[]> ReadAllAsync(BlobKey key, ByteRange? range = null)
    {
        await using var stream = await Store.OpenReadAsync(key, range, Cancellation);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, Cancellation);
        return buffer.ToArray();
    }

    private async Task<List<BlobInfo>> ListAsync(BlobPrefix prefix)
    {
        var infos = new List<BlobInfo>();
        await foreach (var info in Store.ListAsync(prefix, Cancellation))
        {
            infos.Add(info);
        }

        return infos;
    }

    /// <summary>
    /// A stream of a given length that is produced as it is read and cannot seek, so that the kit itself
    /// never holds the large object. It hashes what it hands out.
    /// </summary>
    private sealed class PatternStream(long length) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private long _position;
        private byte[]? _digest;

        public byte[] Hash => _digest ??= _hash.GetHashAndReset();

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var take = (int)Math.Min(buffer.Length, length - _position);
            for (var index = 0; index < take; index++)
            {
                buffer[index] = (byte)(((_position + index) * 31) ^ ((_position + index) >> 8));
            }

            _hash.AppendData(buffer[..take]);
            _position += take;
            return take;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hash.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
