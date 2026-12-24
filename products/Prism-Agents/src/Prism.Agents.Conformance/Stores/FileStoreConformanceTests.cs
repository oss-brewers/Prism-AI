using System.Security.Cryptography;
using AwesomeAssertions;
using Prism.Agents.Storage;
using Xunit;

namespace Prism.Agents.Conformance.Stores;

/// <summary><c>TCK-STORE</c> for <see cref="IFileStore"/> (design 03, section 6): content is written and read as a stream with its size and
/// SHA-256, a file larger than a chunk round-trips, another tenant finds nothing and deletes nothing, listing is paged, and a deleted file is
/// gone. A corrupted chunk, the limits of <c>Prism:Agents:Files</c> and encryption need access past the interface or settings of the store, and
/// are each adapter's own cases (WP-6.4: <c>FileIntegrityTests</c>, <c>FileLimitTests</c>, <c>FileStreamingTests</c>).</summary>
/// <typeparam name="TFixture">The adapter's fixture.</typeparam>
/// <param name="fixture">The fixture.</param>
[Trait("Category", "Conformance")]
public abstract class FileStoreConformanceTests<TFixture>(TFixture fixture) : StoreConformanceTests<TFixture>(fixture)
    where TFixture : IStoreFixture
{
    /// <summary>A file is written from a stream and read back, with its size and checksum, including one larger than a chunk.</summary>
    /// <param name="size">The size of the content.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData((256 * 1024 * 3) + 17)]
    public async Task A_file_round_trips_with_its_size_and_checksum(int size)
    {
        var stores = await StoresAsync();
        var content = new byte[size];
        new Random(size).NextBytes(content);
        var record = await stores.Files.WriteAsync(Tenants.First, NewFile(), new MemoryStream(content), Ct);
        (record.Tenant, record.SizeBytes, record.Sha256).Should().Be((Tenants.First, (long)size, Convert.ToHexStringLower(SHA256.HashData(content))));
        await using var stream = await stores.Files.OpenReadAsync(Tenants.First, record.Id, Ct);
        var copy = new MemoryStream();
        await stream.CopyToAsync(copy, Ct);
        copy.ToArray().Should().Equal(content);
        (await stores.Files.GetAsync(Tenants.First, record.Id, Ct)).Should().BeEquivalentTo(record);
    }

    /// <summary>A read with another tenant's identifier finds nothing.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_read_with_another_tenants_identifier_finds_nothing()
    {
        var stores = await StoresAsync();
        var record = await stores.Files.WriteAsync(Tenants.First, NewFile(), new MemoryStream([1, 2, 3]), Ct);
        (await stores.Files.GetAsync(Tenants.Second, record.Id, Ct)).Should().BeNull();
        var open = () => stores.Files.OpenReadAsync(Tenants.Second, record.Id, Ct).AsTask();
        await open.Should().ThrowAsync<FileNotFoundException>();
        (await stores.Files.ListAsync(Tenants.Second, new FileQuery(), Ct)).Items.Should().BeEmpty();
    }

    /// <summary>Listing is paged newest first and filtered by run; a deleted file is gone.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Listing_is_paged_and_a_deleted_file_is_gone()
    {
        var stores = await StoresAsync();
        var run = new RunId(Guid.NewGuid().ToString("N"));
        var written = new List<FileRecord>();
        for (var i = 0; i < 3; i++)
        {
            written.Add(await stores.Files.WriteAsync(Tenants.First, NewFile(run), new MemoryStream([(byte)i]), Ct));
        }

        await stores.Files.WriteAsync(Tenants.First, NewFile(), new MemoryStream([9]), Ct);
        var first = await stores.Files.ListAsync(Tenants.First, new FileQuery { Run = run, Limit = 2 }, Ct);
        var second = await stores.Files.ListAsync(Tenants.First, new FileQuery { Run = run, Limit = 2, Cursor = first.NextCursor }, Ct);
        first.Items.Concat(second.Items).Select(f => f.Id).Should().Equal(written.AsEnumerable().Reverse().Select(f => f.Id));
        second.NextCursor.Should().BeNull();
        await stores.Files.DeleteAsync(Tenants.First, written[0].Id, Ct);
        (await stores.Files.GetAsync(Tenants.First, written[0].Id, Ct)).Should().BeNull();
    }

    /// <summary>Another tenant's delete with a file's identifier changes nothing (ART-4).</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Another_tenant_cannot_delete_a_file()
    {
        var stores = await StoresAsync();
        var record = await stores.Files.WriteAsync(Tenants.First, NewFile(), new MemoryStream([1, 2, 3]), Ct);
        await stores.Files.DeleteAsync(Tenants.Second, record.Id, Ct);
        (await stores.Files.GetAsync(Tenants.First, record.Id, Ct)).Should().BeEquivalentTo(record);
        await using var stream = await stores.Files.OpenReadAsync(Tenants.First, record.Id, Ct);
        var copy = new MemoryStream();
        await stream.CopyToAsync(copy, Ct);
        copy.ToArray().Should().Equal(1, 2, 3);
    }

    private NewFile NewFile(RunId? run = null) => new() { Name = "report.csv", MediaType = "text/csv", Run = run, Origin = FileOrigin.Tool, CreatedAt = Next() };
}
