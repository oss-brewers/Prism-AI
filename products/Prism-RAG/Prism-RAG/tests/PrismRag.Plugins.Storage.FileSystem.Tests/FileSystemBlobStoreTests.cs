using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Storage;
using PrismRag.Conformance;
using PrismRag.Infrastructure.Plugins;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Storage.FileSystem.Tests;

/// <summary>A directory of its own under the temporary folder, removed afterwards.</summary>
public sealed class TemporaryDirectory : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "prismrag-blobs-" + IdFactory.System.NewGuid().ToString("N"));

    public void Dispose()
    {
        // On Windows a scanner or the indexer may hold a file just written for a moment: the removal is tried again,
        // and a directory that still cannot go is left to the temporary folder rather than failing the tests that used it.
        for (var attempt = 1; Directory.Exists(Path); attempt++)
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && attempt < 10)
            {
                Thread.Sleep(200);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return;
            }
        }
    }
}

/// <summary>The store on a temporary directory, with the kit's 256 MiB large object.</summary>
public sealed class FileSystemBlobStoreFixture : BlobStoreFixture
{
    private readonly TemporaryDirectory _directory = new();

    public FileSystemBlobStoreFixture() => Store = new FileSystemBlobStore(new FileSystemBlobOptions { Root = _directory.Path }, TimeProvider.System);

    public override IBlobStore Store { get; }

    public override ValueTask DisposeAsync()
    {
        _directory.Dispose();
        return base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class FileSystemBlobStoreConformance(FileSystemBlobStoreFixture fixture)
    : BlobStoreConformanceTests<FileSystemBlobStoreFixture>(fixture), IClassFixture<FileSystemBlobStoreFixture>;

[Trait("Category", "Unit")]
public sealed class FileSystemBlobStoreTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();
    private readonly WorkspaceId _workspace = WorkspaceId.New();
    private readonly FileSystemBlobStore _store;

    public FileSystemBlobStoreTests() => _store = new FileSystemBlobStore(new FileSystemBlobOptions { Root = _directory.Path, FsyncOnWrite = false }, TimeProvider.System);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("../outside")]
    [InlineData("ws/../../outside")]
    [InlineData("ws/./x")]
    [InlineData("ws//x")]
    public void Path__a_key_with_dot_or_empty_segments__is_refused(string key)
    {
        BlobKey.TryParse(key, out _).Should().BeFalse("the port never makes such a key");

        var act = () => _store.PathOf(key);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Path__every_key__lies_under_the_root_and_holds_no_separator_or_reserved_name()
    {
        var key = BlobKey.Artifact(_workspace, "artifact", "a:b*c?d\"e<f>g|h/CON/con.txt/nul/trailing.");

        var path = _store.PathOf(key);

        path.Should().StartWith(_directory.Path + System.IO.Path.DirectorySeparatorChar);
        var names = path[(_directory.Path.Length + 1)..].Split(System.IO.Path.DirectorySeparatorChar);
        var forbidden = new[] { '\\', ':', '*', '?', '"', '<', '>', '|' };
        names.Should().OnlyContain(name => name.IndexOfAny(forbidden) < 0);
        names.Should().NotContain(["con", "con.txt", "nul"]).And.NotContain(name => name.EndsWith('.'));
    }

    [Theory]
    [InlineData("Report.txt", "report.txt")]
    [InlineData("ÉTÉ", "été")]
    public void Escape__names_that_differ_only_in_case__stay_distinct(string upper, string lower) =>
        FileSystemBlobStore.Escape(upper).Should().NotBe(FileSystemBlobStore.Escape(lower));

    [Fact]
    public async Task Escape__a_segment_longer_than_a_file_name_may_be__still_round_trips()
    {
        var name = new string('x', 300) + ".txt";
        var key = BlobKey.Artifact(_workspace, "artifact", name);

        await _store.PutAsync(key, Text("long"), null, Cancellation);

        FileSystemBlobStore.Escape(name).Length.Should().BeLessThanOrEqualTo(200);
        (await ReadAsync(key)).Should().Be("long");
        (await ListAsync()).Should().Contain(key);
    }

    [Fact]
    public async Task Put__concurrent_writers_of_one_key__leave_one_complete_blob()
    {
        var key = BlobKey.Temporary(_workspace, "contended.bin");
        var contents = Enumerable.Range(1, 8).Select(writer => Enumerable.Repeat((byte)writer, writer * 100_000).ToArray()).ToArray();

        await Task.WhenAll(contents.Select(content => Task.Run(() => PutAsTheCallerDoesAsync(key, content), Cancellation)));

        await using var stream = await _store.OpenReadAsync(key, null, Cancellation);
        using var read = new MemoryStream();
        await stream.CopyToAsync(read, Cancellation);
        var written = contents.Should().ContainSingle(content => content.Length == read.Length).Subject;
        read.ToArray().Should().Equal(written, "the blob is one writer's content, whole");
        (await _store.HeadAsync(key, Cancellation))!.Hash.Should().Be(ContentHash.OfBytes(written));
        LeftOver().Should().BeEmpty();
    }

    [Fact]
    public async Task Put__a_stream_that_fails_midway__leaves_no_blob_and_no_partial_file()
    {
        var key = BlobKey.Temporary(_workspace, "interrupted.bin");

        var act = () => _store.PutAsync(key, new FailingStream(300_000), null, Cancellation);

        await act.Should().ThrowAsync<IOException>();
        (await _store.HeadAsync(key, Cancellation)).Should().BeNull();
        LeftOver().Should().BeEmpty();
    }

    [Fact]
    public async Task Put__a_stream_that_fails_midway__keeps_the_blob_it_was_replacing()
    {
        var key = BlobKey.Temporary(_workspace, "kept.txt");
        await _store.PutAsync(key, Text("the old version"), null, Cancellation);

        var act = () => _store.PutAsync(key, new FailingStream(300_000), null, Cancellation);

        await act.Should().ThrowAsync<IOException>();
        (await ReadAsync(key)).Should().Be("the old version");
    }

    [Fact]
    public async Task Put__cancelled__leaves_no_partial_file()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        var act = () => _store.PutAsync(BlobKey.Temporary(_workspace, "cancelled.bin"), new MemoryStream(new byte[300_000]), null, cancel.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        LeftOver().Should().BeEmpty();
    }

    [Fact]
    public async Task Put__metadata_and_hash__are_kept_and_carried_by_a_copy()
    {
        var key = BlobKey.Temporary(_workspace, "described.txt");
        var copy = BlobKey.Temporary(_workspace, "described-copy.txt");
        var metadata = new Dictionary<string, string> { ["source"] = "upload", ["pages"] = "3" };

        var info = await _store.PutAsync(key, Text("described"), new BlobPutOptions { ContentType = "text/plain", Metadata = metadata }, Cancellation);
        await _store.CopyAsync(key, copy, Cancellation);

        info.Hash.Should().Be(ContentHash.OfString("described"));
        info.ETag.Should().Be($"\"{ContentHash.OfString("described").ToHex()}\"");
        var copied = await _store.HeadAsync(copy, Cancellation);
        copied!.ContentType.Should().Be("text/plain");
        copied.Hash.Should().Be(info.Hash);
        (await ReadAsync(copy)).Should().Be("described");
    }

    [Fact]
    public async Task Read__a_damaged_file__fails_permanently_naming_it()
    {
        var key = BlobKey.Temporary(_workspace, "damaged.bin");
        await _store.PutAsync(key, Text("whole"), null, Cancellation);
        await File.WriteAllBytesAsync(_store.PathOf(key), [1, 2, 3], Cancellation);

        var act = () => _store.HeadAsync(key, Cancellation);

        await act.Should().ThrowAsync<PermanentPortException>().WithMessage("*damaged*");
    }

    [Fact]
    public async Task List__ignores_temporary_files_left_by_a_crash()
    {
        var key = BlobKey.Temporary(_workspace, "real.txt");
        await _store.PutAsync(key, Text("real"), null, Cancellation);
        await File.WriteAllTextAsync(_store.PathOf(key) + "!tmp!abandoned", "half a blob", Cancellation);

        (await ListAsync()).Should().Equal(key);
    }

    [Fact]
    public async Task OpenRead__a_range_starting_past_the_end__fails_permanently()
    {
        var key = BlobKey.Temporary(_workspace, "short.txt");
        await _store.PutAsync(key, Text("short"), null, Cancellation);

        var act = () => _store.OpenReadAsync(key, new ByteRange(6), Cancellation);

        await act.Should().ThrowAsync<PermanentPortException>().WithMessage("*beyond*");
    }

    [Fact]
    public async Task OpenRead__while_the_blob_is_replaced__keeps_reading_what_it_opened()
    {
        var key = BlobKey.Temporary(_workspace, "replaced.txt");
        await _store.PutAsync(key, Text("first version"), null, Cancellation);

        var reading = await _store.OpenReadAsync(key, null, Cancellation);
        Exception? refused = null;
        try
        {
            await _store.PutAsync(key, Text("second"), null, Cancellation);
        }
        catch (TransientPortException exception)
        {
            refused = exception;
        }

        using (var reader = new StreamReader(reading))
        {
            (await reader.ReadToEndAsync(Cancellation)).Should().Be("first version", "a reader goes on reading what it opened");
        }

        if (OperatingSystem.IsWindows())
        {
            // Windows does not replace an open file: the write is refused as transient, and succeeds once the reader is done.
            refused.Should().NotBeNull();
            await _store.PutAsync(key, Text("second"), null, Cancellation);
        }
        else
        {
            refused.Should().BeNull();
        }

        (await ReadAsync(key)).Should().Be("second");
        LeftOver().Should().BeEmpty();
    }

    [Fact]
    public async Task OpenRead__the_stream__reads_synchronously_too_and_refuses_to_write_or_seek()
    {
        var key = BlobKey.Temporary(_workspace, "sync.txt");
        await _store.PutAsync(key, Text("synchronous"), null, Cancellation);

        await using var stream = await _store.OpenReadAsync(key, new ByteRange(0, 4), Cancellation);
        var buffer = new byte[16];
        var read = ReadSynchronously(stream, buffer);
#pragma warning disable CA1835 // The array overload is what this case is about: callers may use it.
        var more = await stream.ReadAsync(buffer, 0, buffer.Length, Cancellation);
#pragma warning restore CA1835

        Encoding.UTF8.GetString(buffer, 0, read).Should().Be("sync");
        more.Should().Be(0, "the range ends after four bytes");
        stream.Length.Should().Be(4);
        stream.Position.Should().Be(4);
        stream.CanRead.Should().BeTrue();
        stream.CanWrite.Should().BeFalse();
        stream.CanSeek.Should().BeFalse();
        FluentActions.Invoking(() => stream.Position = 0).Should().Throw<NotSupportedException>();
        FluentActions.Invoking(() => stream.Seek(0, SeekOrigin.Begin)).Should().Throw<NotSupportedException>();
        FluentActions.Invoking(() => stream.SetLength(1)).Should().Throw<NotSupportedException>();
        FluentActions.Invoking(() => stream.Write(buffer, 0, 1)).Should().Throw<NotSupportedException>();
    }

    [Fact]
    public async Task Arguments__an_empty_key_or_prefix__are_refused()
    {
        var head = () => _store.HeadAsync(default, Cancellation);
        var list = async () =>
        {
            await foreach (var _ in _store.ListAsync(default, Cancellation))
            {
            }
        };

        await head.Should().ThrowAsync<ArgumentException>().WithMessage("*key is empty*");
        await list.Should().ThrowAsync<ArgumentException>().WithMessage("*needs a prefix*");
    }

    [Fact]
    public void Options__a_root_that_cannot_be_created__is_refused_naming_the_setting()
    {
        var file = System.IO.Path.Combine(_directory.Path, "a-file");
        Directory.CreateDirectory(_directory.Path);
        File.WriteAllText(file, "not a directory");

        var act = () => new FileSystemBlobStore(new FileSystemBlobOptions { Root = System.IO.Path.Combine(file, "blobs") }, TimeProvider.System);

        act.Should().Throw<InvalidOperationException>().WithMessage("*setting Root*");
    }

    [Fact]
    public void Plugin__the_host_serves_the_blob_store_from_it_and_requires_a_root()
    {
        var services = new ServiceCollection();
        services.AddPrismRagPlugins(Settings(("Prism:Rag:Plugins:BlobStore:Options:Root", _directory.Path)), new Environment(), Catalog());
        using var provider = services.BuildServiceProvider();
        var missing = () => new ServiceCollection().AddPrismRagPlugins(Settings(), new Environment(), Catalog());

        provider.GetRequiredService<PortResolver<IBlobStore>>().Resolve().Should().BeOfType<FileSystemBlobStore>().Which.Root.Should().Be(_directory.Path);
        new StorageFileSystemPlugin().Manifest.Implements.Should().Equal(PortId.BlobStore);
        missing.Should().Throw<PluginLoadException>().WithMessage("*Root*");
    }

    public void Dispose() => _directory.Dispose();

    // The synchronous members are what the case is about, so they are called outside an async method.
    private static int ReadSynchronously(Stream stream, byte[] buffer)
    {
        var read = stream.Read(buffer, 0, buffer.Length);
        stream.Flush();
        return read;
    }

    private static MemoryStream Text(string text) => new(Encoding.UTF8.GetBytes(text));

    /// <summary>
    /// A write as the store's callers make it: Windows refuses a rename over a file another writer is renaming or a
    /// scanner holds, the store tries again for about two seconds, and a write still refused then is transient, for the
    /// caller to try again. On a loaded machine eight writers of one key can take longer than that, so the writer here
    /// tries again until it is through, within a minute.
    /// </summary>
    private async Task PutAsTheCallerDoesAsync(BlobKey key, byte[] content)
    {
        var deadline = TimeProvider.System.GetTimestamp() + (TimeProvider.System.TimestampFrequency * 60);
        while (true)
        {
            try
            {
                await _store.PutAsync(key, new MemoryStream(content), null, Cancellation);
                return;
            }
            catch (TransientPortException) when (TimeProvider.System.GetTimestamp() < deadline)
            {
                // Refused while another writer held the file: try again.
            }
        }
    }

    private async Task<string> ReadAsync(BlobKey key)
    {
        await using var stream = await _store.OpenReadAsync(key, null, Cancellation);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(Cancellation);
    }

    private async Task<List<BlobKey>> ListAsync()
    {
        var keys = new List<BlobKey>();
        await foreach (var info in _store.ListAsync(BlobPrefix.ForWorkspace(_workspace), Cancellation))
        {
            keys.Add(info.Key);
        }

        return keys;
    }

    private string[] LeftOver() =>
        Directory.Exists(_directory.Path)
            ? Directory.GetFiles(_directory.Path, "*!tmp!*", SearchOption.AllDirectories)
            : [];

    private static PluginCatalog Catalog() => PluginCatalog.FromAssemblies(typeof(StorageFileSystemPlugin).Assembly);

    private static IConfiguration Settings(params (string Key, string? Value)[] more)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Prism:Rag:Plugins:Load:Enabled:0"] = StorageFileSystemPlugin.PluginId,
            ["Prism:Rag:Plugins:BlobStore:Provider"] = StorageFileSystemPlugin.ProviderKey,
        };
        foreach (var (key, value) in more)
        {
            values[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    /// <summary>A stream that hands out some bytes and then fails, as a dropped upload does.</summary>
    private sealed class FailingStream(int failAfter) : Stream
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
            if (_position >= failAfter)
            {
                throw new IOException("The connection was reset.");
            }

            var take = Math.Min(count, failAfter - _position);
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

    private sealed class Environment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "PrismRag.Plugins.Storage.FileSystem.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
