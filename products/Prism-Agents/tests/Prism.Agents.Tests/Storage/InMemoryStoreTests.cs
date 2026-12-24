using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Storage.InMemory;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Tests.Storage;

/// <summary>WP-1.3: what only the in-memory stores can show, through access past the interfaces: a tampered audit chain is found, a corrupted
/// file is reported, and the capacity per tenant evicts the oldest finished runs and idle sessions (design 02, section 11).</summary>
[Trait("Category", "Unit")]
public sealed class InMemoryStoreTests
{
    private static readonly TenantId Tenant = new("tenant-a");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("changed", 3L)]
    [InlineData("removed", 4L)]
    [InlineData("inserted", 3L)]
    public async Task Verification_reports_the_first_broken_link(string tampering, long broken)
    {
        var stores = new InMemoryStores(_time);
        for (var i = 1; i <= 5; i++)
        {
            await stores.Audit.AppendAsync(Tenant, Draft($"call-{i}"), Ct);
        }

        stores.Audit.Tamper(Tenant, chain =>
        {
            switch (tampering)
            {
                case "changed":
                    chain[2] = chain[2] with { Outcome = "failed" };
                    break;
                case "removed":
                    chain.RemoveAt(3);
                    break;
                default:
                    chain.Insert(2, chain[1] with { Id = "forged" });
                    break;
            }
        });
        var result = await stores.Audit.VerifyAsync(Tenant, AuditRange.All, Ct);
        (result.Intact, result.FirstBrokenSequence).Should().Be((false, broken));
        result.Reason.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task A_changed_link_is_found_even_when_the_records_own_hash_is_recomputed()
    {
        var stores = new InMemoryStores(_time);
        await stores.Audit.AppendAsync(Tenant, Draft("a"), Ct);
        await stores.Audit.AppendAsync(Tenant, Draft("b"), Ct);
        stores.Audit.Tamper(Tenant, chain => chain[1] = chain[1] with { PrevHash = new string('0', 64) });
        (await stores.Audit.VerifyAsync(Tenant, AuditRange.All, Ct)).FirstBrokenSequence.Should().Be(2);
    }

    [Fact]
    public async Task A_corrupted_file_is_reported_as_the_last_byte_is_read()
    {
        var stores = new InMemoryStores(_time);
        var record = await stores.Files.WriteAsync(Tenant, new NewFile { Name = "a.bin", MediaType = "application/octet-stream", CreatedAt = _time.GetUtcNow() },
            new MemoryStream(new byte[300_000]), Ct);
        stores.Files.Corrupt(Tenant, record.Id);
        await using var stream = await stores.Files.OpenReadAsync(Tenant, record.Id, Ct);
        var read = async () => await stream.CopyToAsync(Stream.Null, Ct);
        (await read.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.FileCorrupt);
        (stream.CanRead, stream.CanSeek, stream.CanWrite, stream.Length).Should().Be((true, false, false, 300_000L));
        var seek = () => stream.Seek(0, SeekOrigin.Begin);
        seek.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public async Task Past_the_capacity_the_oldest_finished_runs_are_evicted_first()
    {
        var stores = new InMemoryStores(_time, new InMemoryStoreOptions { MaxRunsPerTenant = 2, MaxSessionsPerTenant = 10 });
        var first = await CreateAsync(stores, "r1");
        var second = await CreateAsync(stores, "r2");
        await stores.Runs.ProjectAsync(Tenant, second, new RunProjection { Status = RunStatus.Completed, Sequence = 1, At = Tick() }, Ct);
        await CreateAsync(stores, "r3");
        (await stores.Runs.GetAsync(Tenant, second, Ct)).Should().BeNull("the oldest finished run is evicted");
        (await stores.Runs.GetAsync(Tenant, first, Ct)).Should().NotBeNull("a run in flight is never evicted");
        await CreateAsync(stores, "r4");
        (await stores.Runs.ListAsync(Tenant, new RunQuery(), Ct)).Items.Should().HaveCount(3, "past the capacity with every run in flight, nothing is evicted");
    }

    [Fact]
    public async Task Past_the_capacity_the_least_recently_updated_idle_sessions_are_evicted()
    {
        var stores = new InMemoryStores(_time, new InMemoryStoreOptions { MaxSessionsPerTenant = 2 });
        var busy = await CreateAsync(stores, "r1");
        var idle = new SessionId("idle");
        await stores.Sessions.GetOrCreateAsync(Tenant, idle, new NewSession { EntryAgent = "support", CreatedAt = Tick() }, Ct);
        await stores.Sessions.GetOrCreateAsync(Tenant, new SessionId("new"), new NewSession { EntryAgent = "support", CreatedAt = Tick() }, Ct);
        (await stores.Sessions.GetAsync(Tenant, idle, Ct)).Should().BeNull();
        (await stores.Sessions.GetAsync(Tenant, (await stores.Runs.GetAsync(Tenant, busy, Ct))!.Session, Ct)).Should().NotBeNull("a session with a run in flight is kept");
    }

    [Fact]
    public async Task A_cursor_the_store_did_not_write_and_a_page_out_of_range_are_refused()
    {
        var stores = new InMemoryStores(_time);
        var foreign = () => stores.Runs.ListAsync(Tenant, new RunQuery { Cursor = "not a cursor" }, Ct).AsTask();
        await foreign.Should().ThrowAsync<ArgumentException>();
        var tooLarge = () => stores.Runs.ListAsync(Tenant, new RunQuery { Limit = 201 }, Ct).AsTask();
        await tooLarge.Should().ThrowAsync<ArgumentOutOfRangeException>();
        var none = () => stores.Files.ListAsync(Tenant, new FileQuery { Limit = 0 }, Ct).AsTask();
        await none.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task A_write_to_what_does_not_exist_is_refused()
    {
        var stores = new InMemoryStores(_time);
        var host = () => stores.Runs.SetHostReferenceAsync(Tenant, new RunId("missing"), "h", Ct).AsTask();
        await host.Should().ThrowAsync<InvalidOperationException>();
        var project = () => stores.Runs.ProjectAsync(Tenant, new RunId("missing"), new RunProjection { Status = RunStatus.Running, Sequence = 1, At = Tick() }, Ct).AsTask();
        await project.Should().ThrowAsync<InvalidOperationException>();
        var append = () => stores.Sessions.AppendAsync(Tenant, new SessionId("missing"), 0, [], Ct).AsTask();
        await append.Should().ThrowAsync<InvalidOperationException>();
        var settings = () => stores.Tenants.WriteSettingsAsync(Tenant, new TenantSettings(), 0, "operator", Ct).AsTask();
        await settings.Should().ThrowAsync<InvalidOperationException>();
        var status = () => stores.Tenants.SetStatusAsync(Tenant, TenantStatus.Suspended, Ct).AsTask();
        await status.Should().ThrowAsync<InvalidOperationException>();
        var noTenant = () => stores.Runs.CreateAsync(default, new NewRun
        {
            Id = new RunId("r"),
            Session = new SessionId("s"),
            SessionDefaults = new NewSession { EntryAgent = "a", CreatedAt = Tick() },
            AgentName = "a",
            AgentVersion = "1",
            ConfigHash = "c",
            Limits = RunLimits.Default,
            CreatedAt = Tick(),
        }, Ct).AsTask();
        await noTenant.Should().ThrowAsync<ArgumentException>("every operation names a tenant (TEN-3)");
        var noFileTenant = () => stores.Files.WriteAsync(default, new NewFile { Name = "a", MediaType = "text/plain", CreatedAt = Tick() }, new MemoryStream(), Ct).AsTask();
        await noFileTenant.Should().ThrowAsync<ArgumentException>();
        await stores.Runs.DeleteAsync(new TenantId("nobody"), new RunId("missing"), Ct);
        await stores.Sessions.DeleteAsync(new TenantId("nobody"), new SessionId("missing"), Ct);
    }

    [Fact]
    public async Task The_version_store_keeps_the_first_hash_and_moves_last_seen_forward()
    {
        var versions = new InMemoryAgentVersionStore();
        var seen = new AgentVersionRecord { AgentName = "support", Version = "1", ConfigHash = "aaa", Definition = JsonElement.Parse("{}"), FirstSeenAt = Tick(), LastSeenAt = Tick() };
        await versions.RecordAsync(seen, Ct);
        var later = Tick();
        var again = await versions.RecordAsync(seen with { ConfigHash = "bbb", FirstSeenAt = later, LastSeenAt = later }, Ct);
        (again.ConfigHash, again.FirstSeenAt, again.LastSeenAt).Should().Be(("aaa", seen.FirstSeenAt, later));
        (await versions.GetAsync("support", "2", Ct)).Should().BeNull();
        (await versions.ListAsync("billing", Ct)).Should().BeEmpty();
    }

    private DateTimeOffset Tick()
    {
        _time.Advance(TimeSpan.FromSeconds(1));
        return _time.GetUtcNow();
    }

    private async Task<RunId> CreateAsync(InMemoryStores stores, string id)
    {
        var at = Tick();
        var run = new RunId(id);
        await stores.Runs.CreateAsync(Tenant, new NewRun
        {
            Id = run,
            Session = new SessionId("s-" + id),
            SessionDefaults = new NewSession { EntryAgent = "support", CreatedAt = at },
            AgentName = "support",
            AgentVersion = "1",
            ConfigHash = "c",
            Limits = RunLimits.Default,
            CreatedAt = at,
        }, Ct);
        return run;
    }

    private AuditRecordDraft Draft(string target) => new()
    {
        ActorKind = "agent",
        ActorId = "support",
        Action = "tool.call",
        TargetKind = "tool",
        TargetId = target,
        Outcome = "succeeded",
        At = Tick(),
        Details = new Dictionary<string, string> { ["b"] = "2", ["a"] = "1" },
    };
}
