using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Files;
using Prism.Agents.Storage;
using Prism.Agents.Storage.InMemory;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Tests.Files;

/// <summary>WP-6.4: the access rule of the file store (design 10, section 15; ART-4): a file belongs to a tenant, and an identifier from another
/// tenant finds nothing: it cannot be read, listed, deleted or written over.</summary>
[Trait("Category", "Component")]
public sealed class FileAccessTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_identifier_guessed_from_another_tenant_finds_nothing_and_changes_nothing()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents();
        await using var provider = services.BuildServiceProvider();
        var files = provider.GetRequiredService<IFileStore>();
        var (acme, globex) = (new TenantId("acme"), new TenantId("globex"));
        var run = RunId.New(TimeProvider.System);
        var file = await files.WriteAsync(acme, new NewFile { Name = "invoice.pdf", MediaType = "application/pdf", Run = run, CreatedAt = DateTimeOffset.UnixEpoch }, new MemoryStream([1, 2, 3]), Ct);

        (await files.GetAsync(globex, file.Id, Ct)).Should().BeNull();
        var open = () => files.OpenReadAsync(globex, file.Id, Ct).AsTask();
        await open.Should().ThrowAsync<FileNotFoundException>();
        (await files.ListAsync(globex, new FileQuery { Run = run }, Ct)).Items.Should().BeEmpty();
        await files.DeleteAsync(globex, file.Id, Ct);
        (await files.GetAsync(acme, file.Id, Ct)).Should().BeEquivalentTo(file, "another tenant's delete does not reach it");
    }
}

/// <summary>WP-6.4: the limits of <c>Prism:Agents:Files</c> on the in-memory store, as on the PostgreSQL store (<c>FileLimitTests</c>): each limit
/// is cut off while the write streams and leaves nothing, a media type that is not allowed is refused before a byte is read, and a write that is
/// cancelled or fails leaves nothing; a file that fails its checksum names the file.</summary>
[Trait("Category", "Unit")]
public sealed class InMemoryFileStoreTests
{
    private static readonly TenantId Acme = new("acme");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("file")]
    [InlineData("run")]
    [InlineData("tenant")]
    public async Task Each_limit_cuts_the_write_off_and_leaves_nothing(string limit)
    {
        var options = new FilesOptions { MaxFileBytes = 600_000, MaxRunBytes = 1_000_000, MaxTenantBytes = 1_500_000 };
        var stores = new InMemoryStores(new FakeTimeProvider(), files: new FileLimits(options));
        var run = RunId.New(TimeProvider.System);
        var (held, size) = limit switch
        {
            "file" => (0, 700_000),
            "run" => (500_000, 550_000),
            _ => (0, 550_000),
        };
        if (held > 0)
        {
            await stores.Files.WriteAsync(Acme, File(run), new MemoryStream(new byte[held]), Ct);
        }

        if (limit == "tenant")
        {
            await stores.Files.WriteAsync(Acme, File(null), new MemoryStream(new byte[500_000]), Ct);
            await stores.Files.WriteAsync(Acme, File(null), new MemoryStream(new byte[500_000]), Ct);
        }

        var source = new CountingStream(size);
        var write = () => stores.Files.WriteAsync(Acme, File(run), source, Ct).AsTask();
        var error = (await write.Should().ThrowAsync<AgentException>()).Which.Error;
        error.Code.Should().Be(AgentErrorCodes.FileLimitExceeded);
        error.Message.Should().Contain(limit switch { "file" => "MaxFileBytes", "run" => "MaxRunBytes", _ => "MaxTenantBytes" });
        source.Consumed.Should().BeLessThan(size + 1, "the write stops at the chunk that passes the allowance");
        (await stores.Files.ListAsync(Acme, new FileQuery { Run = run }, Ct)).Items.Should().HaveCount(held > 0 ? 1 : 0);
    }

    [Fact]
    public async Task A_media_type_that_is_not_allowed_is_refused_before_a_byte_is_read()
    {
        var stores = new InMemoryStores(new FakeTimeProvider(), files: new FileLimits(new FilesOptions { AllowedMediaTypes = ["text/*"] }));
        var source = new CountingStream(10);
        var write = () => stores.Files.WriteAsync(Acme, File(null) with { MediaType = "application/x-msdownload" }, source, Ct).AsTask();
        (await write.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.FileMediaTypeNotAllowed);
        source.Consumed.Should().Be(0);
        (await stores.Files.WriteAsync(Acme, File(null) with { MediaType = "text/plain" }, new MemoryStream([1]), Ct)).SizeBytes.Should().Be(1);
    }

    [Fact]
    public async Task A_cancelled_write_leaves_no_file()
    {
        var stores = new InMemoryStores(new FakeTimeProvider());
        using var cancel = new CancellationTokenSource();
        var source = new CountingStream(2_000_000, after: 600_000, then: cancel.Cancel);
        var write = () => stores.Files.WriteAsync(Acme, File(null), source, cancel.Token).AsTask();
        await write.Should().ThrowAsync<OperationCanceledException>();
        (await stores.Files.ListAsync(Acme, new FileQuery(), Ct)).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task A_file_that_fails_its_checksum_throws_the_integrity_exception_with_the_file()
    {
        var stores = new InMemoryStores(new FakeTimeProvider());
        var record = await stores.Files.WriteAsync(Acme, File(null), new MemoryStream([1, 2, 3]), Ct);
        stores.Files.Corrupt(Acme, record.Id);
        await using var stream = await stores.Files.OpenReadAsync(Acme, record.Id, Ct);
        var read = () => stream.CopyToAsync(Stream.Null, Ct);
        (await read.Should().ThrowAsync<FileIntegrityException>()).Which.File.Should().Be(record.Id);
    }

    private static NewFile File(RunId? run) => new() { Name = "data.bin", MediaType = "application/octet-stream", Run = run, CreatedAt = DateTimeOffset.UnixEpoch };
}

/// <summary>A stream of zeros of a given length that counts what was read, and can act once a number of bytes has been read.</summary>
internal sealed class CountingStream(long length, long after = long.MaxValue, Action? then = null) : Stream
{
    public long Consumed { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => length;

    public override long Position { get => Consumed; set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var n = (int)Math.Min(count, length - Consumed);
        Array.Clear(buffer, offset, n);
        Consumed += n;
        if (Consumed >= after)
        {
            then?.Invoke();
            then = null;
        }

        return n;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
