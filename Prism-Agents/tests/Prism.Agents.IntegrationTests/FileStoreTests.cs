using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Agents.Files;
using Prism.Agents.Lifecycle;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Tenancy;

namespace Prism.Agents.IntegrationTests;

/// <summary>What the file tests share: a stream of a given length that never holds its content and counts what was read, and the rows a file left.</summary>
internal static class Streams
{
    /// <summary>The PostgreSQL store's chunk: 256 KiB (design 02, section 4.8).</summary>
    public const int ChunkSize = 256 * 1024;

    public static NewFile File(RunId? run = null, SessionId? session = null, string media = "application/octet-stream") =>
        new() { Name = "data.bin", MediaType = media, Run = run, Session = session, Origin = FileOrigin.Tool, CreatedAt = Make.Next() };

    public static async Task<long> RowsAsync(string owner, TenantId tenant) =>
        (long)(await PostgresFixture.ScalarAsync(owner, "SELECT (SELECT count(*) FROM prism_agents.files WHERE tenant_id = $1) + (SELECT count(*) FROM prism_agents.file_chunks WHERE tenant_id = $1)", tenant.Value))!;

    /// <summary>Bytes of a seeded generator, produced as read: a file larger than memory needs no buffer of its size.</summary>
    internal sealed class Generated(long length, int seed = 1, long cancelAfter = long.MaxValue, CancellationTokenSource? cancel = null) : Stream
    {
        private readonly Random _random = new(seed);

        public long Consumed { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position { get => Consumed; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, length - Consumed);
            _random.NextBytes(buffer.AsSpan(offset, n));
            Consumed += n;
            if (Consumed >= cancelAfter)
            {
                cancel?.Cancel();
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
}

/// <summary>WP-6.4: a file's SHA-256 is recorded as it is written and verified as it is read; a changed or missing chunk is found, and the error
/// names the file and not its content (design 10, section 15; ART-1). In clear and encrypted.</summary>
[Trait("Category", "Integration")]
public sealed class FileIntegrityTests(PostgresFixture db)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_hash_is_recorded_and_a_changed_or_missing_chunk_is_detected_on_read(bool encrypted)
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = Protected.Stores(app, encrypted ? new DevelopmentKeyProvider(new byte[32]) : null);
        var tenant = Make.Tenant("integrity");
        var content = new byte[(Streams.ChunkSize * 2) + 100];
        Array.Fill(content, (byte)'Q');
        var changed = await stores.Files.WriteAsync(tenant, Streams.File(), new MemoryStream(content), default);
        var missing = await stores.Files.WriteAsync(tenant, Streams.File(), new MemoryStream(content), default);

        changed.Sha256.Should().Be(Convert.ToHexStringLower(SHA256.HashData(content)));
        ((byte[])(await PostgresFixture.ScalarAsync(owner, "SELECT sha256 FROM prism_agents.files WHERE id = $1", changed.Id.Value))!)
            .Should().Equal(SHA256.HashData(content), "the hash is of the content before encryption");
        await PostgresFixture.ExecuteAsync(owner,
            "UPDATE prism_agents.file_chunks SET data = set_byte(data, length(data) - 20, get_byte(data, length(data) - 20) # 255) WHERE file_id = $1 AND ordinal = 1",
            changed.Id.Value);
        await PostgresFixture.ExecuteAsync(owner, "DELETE FROM prism_agents.file_chunks WHERE file_id = $1 AND ordinal = 1", missing.Id.Value);

        foreach (var (file, reason) in new[] { (changed, encrypted ? "authentication" : "checksum"), (missing, "chunk 1") })
        {
            await using var stream = await stores.Files.OpenReadAsync(tenant, file.Id, default);
            var read = () => stream.CopyToAsync(Stream.Null);
            var exception = (await read.Should().ThrowAsync<FileIntegrityException>()).Which;
            exception.File.Should().Be(file.Id);
            exception.Message.Should().Contain(file.Id.Value).And.Contain(reason).And.NotContain("QQQ");
        }
    }
}

/// <summary>WP-6.4: files are written and read as streams (ART-3): a file larger than memory takes bounded memory, a cancelled write leaves no
/// partial file, and a read can be abandoned. The memory is the process's heap, so the class runs alone, after the classes that run in parallel,
/// whose allocations would otherwise count as the read's.</summary>
[Trait("Category", "Integration")]
[Collection(MemoryMeasurement.Name)]
public sealed class FileStreamingTests(PostgresFixture db)
{
    [Fact]
    public async Task A_file_larger_than_memory_is_written_and_read_with_bounded_memory()
    {
        await using var stores = Protected.Stores(db.AppConnectionString, new DevelopmentKeyProvider(new byte[32]));
        var tenant = Make.Tenant("large");
        const long size = 48L * 1024 * 1024;
        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        var file = await stores.Files.WriteAsync(tenant, Streams.File(), new Streams.Generated(size), default);
        var afterWrite = GC.GetTotalMemory(forceFullCollection: true);

        using var expected = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var source = new Streams.Generated(size);
        var buffer = new byte[64 * 1024];
        var check = new byte[buffer.Length];
        long peak = 0, read = 0;
        await using (var stream = await stores.Files.OpenReadAsync(tenant, file.Id, default))
        {
            int n;
            while ((n = await stream.ReadAsync(buffer)) > 0)
            {
                source.ReadExactly(check, 0, n);
                buffer.AsSpan(0, n).SequenceEqual(check.AsSpan(0, n)).Should().BeTrue();
                read += n;
                if (read % (8L * 1024 * 1024) < n)
                {
                    peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: true) - baseline);
                }
            }
        }

        (file.SizeBytes, read).Should().Be((size, size));
        (afterWrite - baseline).Should().BeLessThan(16L * 1024 * 1024, "the write holds a chunk, not the file");
        peak.Should().BeLessThan(16L * 1024 * 1024, "the read holds a chunk, not the file");
    }

    [Fact]
    public async Task A_cancelled_write_leaves_no_partial_file()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = Protected.Stores(app, keys: null);
        var tenant = Make.Tenant("cancel");
        using var cancel = new CancellationTokenSource();
        var source = new Streams.Generated(Streams.ChunkSize * 6, cancelAfter: Streams.ChunkSize * 3, cancel: cancel);

        var write = () => stores.Files.WriteAsync(tenant, Streams.File(), source, cancel.Token).AsTask();
        await write.Should().ThrowAsync<OperationCanceledException>();

        (await Streams.RowsAsync(owner, tenant)).Should().Be(0);
    }

    [Fact]
    public async Task A_read_can_be_abandoned()
    {
        await using var stores = Protected.Stores(db.AppConnectionString, keys: null);
        var tenant = Make.Tenant("abandon");
        var file = await stores.Files.WriteAsync(tenant, Streams.File(), new Streams.Generated(Streams.ChunkSize * 3), default);

        await using (var stream = await stores.Files.OpenReadAsync(tenant, file.Id, default))
        {
            (await stream.ReadAsync(new byte[1000])).Should().BePositive();
        }

        (await stores.Files.GetAsync(tenant, file.Id, default)).Should().NotBeNull();
        await using var again = await stores.Files.OpenReadAsync(tenant, file.Id, default);
        await again.CopyToAsync(Stream.Null);
    }
}

/// <summary>WP-6.4: the limits of <c>Prism:Agents:Files</c> (design 10, section 15; ART-3): each is cut off while the write streams, and what it
/// wrote is removed; a media type that is not allowed is refused.</summary>
[Trait("Category", "Integration")]
public sealed class FileLimitTests(PostgresFixture db)
{
    private const int Chunk = Streams.ChunkSize;

    [Theory]
    [InlineData("MaxFileBytes")]
    [InlineData("MaxRunBytes")]
    [InlineData("MaxTenantBytes")]
    public async Task Each_limit_is_cut_off_while_streaming_and_leaves_nothing(string limit)
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        var options = new FilesOptions { MaxFileBytes = Chunk * 3L, MaxRunBytes = Chunk * 4L, MaxTenantBytes = Chunk * 5L };
        await using var stores = Protected.Stores(app, keys: null, files: new FileLimits(options));
        var tenant = Make.Tenant("limits");
        var run = new RunId(Guid.NewGuid().ToString("N"));
        if (limit != "MaxFileBytes")
        {
            await stores.Files.WriteAsync(tenant, limit == "MaxRunBytes" ? Streams.File(run) : Streams.File(), new Streams.Generated(Chunk * 2L), default);
        }

        if (limit == "MaxTenantBytes")
        {
            await stores.Files.WriteAsync(tenant, Streams.File(), new Streams.Generated(Chunk * 2L), default);
        }

        var before = await Streams.RowsAsync(owner, tenant);
        var source = new Streams.Generated(Chunk * 10L);
        var write = () => stores.Files.WriteAsync(tenant, Streams.File(run), source, default).AsTask();
        var error = (await write.Should().ThrowAsync<AgentException>()).Which.Error;

        (error.Code, error.Message.Contains(limit, StringComparison.Ordinal)).Should().Be((AgentErrorCodes.FileLimitExceeded, true));
        source.Consumed.Should().BeLessThanOrEqualTo(Chunk * 4L, "the write stops at the first chunk past its allowance");
        (await Streams.RowsAsync(owner, tenant)).Should().Be(before, "what the write wrote is removed");
    }

    [Fact]
    public async Task A_disallowed_media_type_is_refused_before_anything_is_written()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = Protected.Stores(app, keys: null, files: new FileLimits(new FilesOptions { AllowedMediaTypes = ["text/csv", "image/*"] }));
        var tenant = Make.Tenant("media");
        var refuse = () => stores.Files.WriteAsync(tenant, Streams.File(media: "application/x-msdownload"), new MemoryStream([1]), default).AsTask();
        (await refuse.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.FileMediaTypeNotAllowed);
        (await Streams.RowsAsync(owner, tenant)).Should().Be(0);
        (await stores.Files.WriteAsync(tenant, Streams.File(media: "image/png"), new MemoryStream([1]), default)).SizeBytes.Should().Be(1);
    }
}

/// <summary>WP-6.4 and WP-3.10, <c>DeletionCompletenessTests</c> on PostgreSQL: the files and chunks of a deleted run and of a deleted session are
/// gone (MEM-6, ART-4); a deleted tenant leaves no row in any table of the schema but its record, its operation and its audit chain (TEN-8). The
/// deletion of a user and a session through every place that holds them is in <c>Prism.Agents.Tests</c> (<c>DeletionCompletenessTests</c>).</summary>
[Trait("Category", "Security")]
public sealed class DeletionCompletenessTests(PostgresFixture db)
{
    [Fact]
    public async Task The_files_and_chunks_of_a_deleted_run_and_of_a_deleted_session_are_gone()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = Protected.Stores(app, new DevelopmentKeyProvider(new byte[32]));
        var tenant = Make.Tenant("delete");
        var run = (await stores.Runs.CreateAsync(tenant, Make.Run(), default)).Run!;
        var other = (await stores.Runs.CreateAsync(tenant, Make.Run(), default)).Run!;
        await stores.Files.WriteAsync(tenant, Streams.File(run.Id), new Streams.Generated(Streams.ChunkSize + 5), default);
        await stores.Files.WriteAsync(tenant, Streams.File(session: other.Session), new Streams.Generated(10), default);
        await stores.Files.WriteAsync(tenant, Streams.File(other.Id), new Streams.Generated(10), default);

        await stores.Runs.DeleteAsync(tenant, run.Id, default);
        (await stores.Files.ListAsync(tenant, new FileQuery { Run = run.Id }, default)).Items.Should().BeEmpty();
        await stores.Sessions.DeleteAsync(tenant, other.Session, default);

        (await Streams.RowsAsync(owner, tenant)).Should().Be(0, "no file and no chunk of the tenant is left");
    }

    [Fact]
    public async Task A_deleted_tenant_leaves_no_row_in_any_table_but_its_record_operations_and_audit_chain()
    {
        // WP-3.10 (design 02, section 10; TEN-8): the tenant's deletion through the public operations, on PostgreSQL with encrypted content; then a
        // scan, as the owner, of every table of prism_agents that has a tenant_id.
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        var services = new ServiceCollection();
        services.AddSingleton<IPermissionAuthorizer>(new GrantAll());
        services.AddPrismAgents(o => o.Tenancy.DeletionGrace = TimeSpan.Zero).UseDevelopmentKeyProvider(new byte[32]).AddPostgreSqlStores(configure: o =>
        {
            o.ConnectionString = app;
            o.AllowInsecureTransport = true;
            o.ManagementConnectionString = PostgresFixture.ManagementOf(app);
        });
        await using var provider = services.BuildServiceProvider();
        var admin = provider.GetRequiredService<ITenantAdministration>();
        var tenant = Make.Tenant("erase");
        var other = Make.Tenant("keep");
        var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "ops")], "test"));
        foreach (var each in new[] { tenant, other })
        {
            await admin.CreateAsync(caller, each, new NewTenant { DisplayName = "named", CreatedAt = DateTimeOffset.UtcNow }, default);
            await admin.UpdateSettingsAsync(caller, each, new TenantSettings { CaptureContent = false }, 0, default);
            await admin.UpdateQuotasAsync(caller, each, [new QuotaLimit(QuotaKind.ConcurrentRuns, 3)], default);
            var run = (await provider.GetRequiredService<IRunStore>().CreateAsync(each, Make.Run(), default)).Run!;
            await provider.GetRequiredService<IFileStore>().WriteAsync(each, Streams.File(run.Id), new Streams.Generated(Streams.ChunkSize + 5), default);
            await provider.GetRequiredService<IFileStore>().WriteAsync(each, Streams.File(session: run.Session), new Streams.Generated(10), default);
        }

        var operation = await admin.RequestDeletionAsync(caller, tenant, default);
        var pass = await RetentionService.Create(provider).RunOnceAsync(default);

        pass.DeletionsCompleted.Should().Be(1);
        (await provider.GetRequiredService<ITenantDataStore>().GetOperationAsync(tenant, operation, default))!.State.Should().Be(OperationState.Completed);
        var tables = await TablesWithTenantAsync(owner);
        tables.Should().Contain(["runs", "sessions", "session_messages", "files", "file_chunks", "tenant_settings", "tenant_quotas", "quota_usage", "operations"]);
        foreach (var table in tables)
        {
            var rows = Convert.ToInt64(await PostgresFixture.ScalarAsync(owner, $"SELECT count(*) FROM prism_agents.{table} WHERE tenant_id = $1", tenant.Value), CultureInfo.InvariantCulture);
            var expected = table switch { "tenants" or "audit_heads" or "operations" => 1, "audit_records" => rows, _ => 0 };
            rows.Should().Be(expected, $"the deleted tenant has no row in {table} but its record, its operation and its audit chain");
        }

        (await PostgresFixture.ScalarAsync(owner, "SELECT status FROM prism_agents.tenants WHERE tenant_id = $1", tenant.Value)).Should().Be("deleted");
        (await provider.GetRequiredService<IAuditStore>().VerifyAsync(tenant, AuditRange.All, default)).Intact.Should().BeTrue("the audit records remain and verify");
        (await provider.GetRequiredService<IRunStore>().ListAsync(other, new RunQuery(), default)).Items.Should().ContainSingle("another tenant keeps everything");
        (await Streams.RowsAsync(owner, other)).Should().BeGreaterThan(0);
    }

    private static async Task<List<string>> TablesWithTenantAsync(string owner)
    {
        var tables = new List<string>();
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace "
            + "JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped "
            + "WHERE n.nspname = 'prism_agents' AND c.relkind IN ('r', 'p') AND NOT c.relispartition ORDER BY c.relname", connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    private sealed class GrantAll : IPermissionAuthorizer
    {
        public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
            ValueTask.FromResult(true);
    }
}

/// <summary>The collection of the tests that measure the process's memory: it runs with no other test beside it.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MemoryMeasurement
{
    public const string Name = "Memory measurement";
}
