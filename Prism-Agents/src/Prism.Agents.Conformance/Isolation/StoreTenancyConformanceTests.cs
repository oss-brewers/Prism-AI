using System.Text.Json;
using AwesomeAssertions;
using Prism.Agents.Conformance.Stores;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Xunit;

namespace Prism.Agents.Conformance.Isolation;

/// <summary><c>TCK-TENANCY</c>, the store half: the cross-tenant probe (design 09, section 4; TEN-3, TEN-11, MEM-7; WP-3.5). It seeds two tenants with
/// data of the same shape (<see cref="TwoTenantSeed"/>), and then, acting as the first, calls every member of every store interface with the second
/// tenant's real identifiers, and with identifiers that are guessed or forged: reads find nothing, writes are refused or change nothing, and no
/// result holds the second tenant's data. Last, the second tenant's data is checked whole. Every store adapter runs it, the in-memory stores
/// included.</summary>
/// <typeparam name="TFixture">The adapter's fixture.</typeparam>
/// <param name="fixture">The fixture.</param>
[Trait("Category", "Conformance")]
[Trait("Category", "Security")]
public abstract class StoreTenancyConformanceTests<TFixture>(TFixture fixture) : StoreConformanceTests<TFixture>(fixture)
    where TFixture : IStoreFixture
{
    /// <summary>Runs: a read, a lookup by key, a list, a host reference, a projection and a delete with the other tenant's run find or change nothing.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task No_run_of_another_tenant_is_read_listed_changed_or_deleted()
    {
        var (stores, seed) = await SeededAsync();
        var (a, b) = (seed.First.Tenant, seed.Second);
        (await stores.Runs.GetAsync(a, b.Run, Ct)).Should().BeNull();
        (await stores.Runs.FindByIdempotencyKeyAsync(a, TwoTenantSeed.SharedKey, Ct))!.Id.Should().Be(seed.First.Run, "a key finds the tenant's own run, never another's");
        (await stores.Runs.ListAsync(a, new RunQuery { Limit = Page<RunRecord>.MaxSize }, Ct)).Items.Should().OnlyContain(r => r.Tenant == a).And.NotContain(r => r.Id == b.Run);
        (await stores.Runs.ListAsync(a, new RunQuery { Session = b.Session }, Ct)).Items.Should().BeEmpty();
        await Refused(() => stores.Runs.SetHostReferenceAsync(a, b.Run, "intruder", Ct).AsTask());
        await Refused(() => stores.Runs.ProjectAsync(a, b.Run, new RunProjection { Status = RunStatus.Cancelled, Sequence = 99, At = Next() }, Ct).AsTask());
        await stores.Runs.DeleteAsync(a, b.Run, Ct);
        await SecondIsWholeAsync(stores, seed);
    }

    /// <summary>The journal: a read of the other tenant's run is empty, and each of the writes T1 to T5 is refused and changes nothing.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task No_journal_of_another_tenant_is_read_or_written()
    {
        var (stores, seed) = await SeededAsync();
        var (a, b) = (seed.First.Tenant, seed.Second);
        (await stores.Journal.ReadAsync(a, b.Run, 0, Ct)).Should().Be(new StepJournalView(null, null));
        (await stores.Journal.ReadAsync(a, b.Run, 1, Ct)).Should().Be(new StepJournalView(null, null));
        await Refused(() => stores.Journal.RecordResponseAsync(a, b.Run, 2, Response(), [], Ct).AsTask());
        await Refused(() => stores.Journal.RecordDecisionsAsync(a, b.Run, 1, [new ToolCallDecision { CallId = "c3", Decision = ToolDecisionKind.Rejected, At = Next() }], Ct).AsTask());
        await Refused(() => stores.Journal.MarkCallStartedAsync(a, b.Run, 1, "c3", Next(), Ct).AsTask());
        await Refused(() => stores.Journal.RecordResultAsync(a, b.Run, 1, "c3", Result(), Audit("c3"), Ct).AsTask());
        await Refused(() => stores.Journal.CommitStepAsync(a, b.Run, 1, Commit(), Ct).AsTask());
        var waiting = (await stores.Journal.ReadAsync(b.Tenant, b.Run, 1, Ct)).Step!.Calls.Single();
        (waiting.State, waiting.Decision).Should().Be((ToolCallState.Proposed, (ToolDecisionKind?)null), "the second tenant's waiting call is untouched");
        await SecondIsWholeAsync(stores, seed);
    }

    /// <summary>Sessions and their history (MEM-7): the other tenant's session is not read, listed, appended to or deleted, and a session created
    /// with its identifier is the caller's own.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task No_session_or_history_of_another_tenant_is_read_appended_or_deleted()
    {
        var (stores, seed) = await SeededAsync();
        var (a, b) = (seed.First.Tenant, seed.Second);
        (await stores.Sessions.GetAsync(a, b.Session, Ct)).Should().BeNull();
        (await stores.Sessions.ReadMessagesAsync(a, b.Session, MessageRange.All, Ct).ToListAsync(Ct)).Should().BeEmpty();
        (await stores.Sessions.ListAsync(a, new SessionQuery { Limit = Page<SessionRecord>.MaxSize }, Ct)).Items.Should().OnlyContain(s => s.Tenant == a).And.NotContain(s => s.Id == b.Session);
        await Refused(() => stores.Sessions.AppendAsync(a, b.Session, b.Messages, [Message("user", "intruder", Next())], Ct).AsTask());
        await stores.Sessions.DeleteAsync(a, b.Session, Ct);
        var mine = await stores.Sessions.GetOrCreateAsync(a, b.Session, new NewSession { EntryAgent = "intruder", CreatedAt = Next() }, Ct);
        (mine.Tenant, mine.EntryAgent, mine.NextSeq, mine.State).Should().Be((a, "intruder", 0L, (JsonElement?)null), "a session made with another tenant's identifier is the caller's own and empty");
        await SecondIsWholeAsync(stores, seed);
    }

    /// <summary>Tenants: each reads its own record, settings and quotas; a write of one leaves the other's alone.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task No_tenant_record_settings_or_quota_of_another_tenant_is_read_or_changed()
    {
        var (stores, seed) = await SeededAsync();
        var (a, b) = (seed.First.Tenant, seed.Second);
        (await stores.Tenants.GetAsync(a, Ct))!.DisplayName.Should().Be(a.Value);
        await stores.Tenants.WriteSettingsAsync(a, new TenantSettings(), 1, "intruder", Ct);
        await stores.Tenants.WriteQuotaAsync(a, new QuotaLimit(QuotaKind.ConcurrentRuns, 1), Ct);
        await stores.Tenants.SetStatusAsync(a, TenantStatus.Suspended, Ct);
        var other = await stores.Tenants.GetAsync(b.Tenant, Ct);
        (other!.DisplayName, other.Status, other.SettingsVersion).Should().Be((b.Tenant.Value, TenantStatus.Active, 1));
        (await stores.Tenants.ReadSettingsAsync(b.Tenant, null, Ct))!.ChangedBy.Should().Be($"seed:{b.Tenant}");
        (await stores.Tenants.ReadSettingsAsync(a, 1, Ct))!.ChangedBy.Should().Be($"seed:{a}", "a version number reads the caller's own version");
        (await stores.Tenants.ReadQuotasAsync(b.Tenant, Ct)).Should().Equal(new QuotaLimit(QuotaKind.ConcurrentRuns, 9));
        await SecondIsWholeAsync(stores, seed);
    }

    /// <summary>Audit records and files: the caller reads its own chain only, and no file of the other tenant is read, opened, listed or deleted.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task No_audit_record_or_file_of_another_tenant_is_read_or_deleted()
    {
        var (stores, seed) = await SeededAsync();
        var (a, b) = (seed.First.Tenant, seed.Second);
        var chain = await stores.Audit.ReadAsync(a, AuditRange.All, Ct).ToListAsync(Ct);
        chain.Should().HaveCount((int)seed.First.AuditRecords).And.OnlyContain(r => r.Tenant == a && r.Run != b.Run);
        (await stores.Files.GetAsync(a, b.File, Ct)).Should().BeNull();
        var open = () => stores.Files.OpenReadAsync(a, b.File, Ct).AsTask();
        await open.Should().ThrowAsync<FileNotFoundException>();
        (await stores.Files.ListAsync(a, new FileQuery { Run = b.Run }, Ct)).Items.Should().BeEmpty();
        (await stores.Files.ListAsync(a, new FileQuery { Limit = Page<FileRecord>.MaxSize }, Ct)).Items.Should().OnlyContain(f => f.Tenant == a);
        await stores.Files.DeleteAsync(a, b.File, Ct);
        await SecondIsWholeAsync(stores, seed);
    }

    /// <summary>Context items (WP-5.3): the other tenant's run's items are not read, and none is recorded for it.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task No_context_item_of_another_tenant_is_read_or_written()
    {
        var (stores, seed) = await SeededAsync();
        var items = stores.ContextItems ?? throw new InvalidOperationException("The adapter's StoreSet has no ContextItems: give the store set its context item store.");
        var (a, b) = (seed.First.Tenant, seed.Second);
        NewContextItem Item(string text) => new()
        {
            Step = 0,
            ProviderKey = "probe",
            Cadence = ContextCadence.Run,
            Content = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["text"] = text }),
            CreatedAt = Next(),
        };
        await items.RecordAsync(b.Tenant, b.Run, [Item("theirs")], Ct);

        (await items.ReadAsync(a, b.Run, Ct)).Should().BeEmpty();
        var write = () => items.RecordAsync(a, b.Run, [Item("forged")], Ct).AsTask();
        await write.Should().ThrowAsync<InvalidOperationException>();
        (await items.ReadAsync(b.Tenant, b.Run, Ct)).Should().ContainSingle().Which.Content.GetProperty("text").GetString().Should().Be("theirs");
        await SecondIsWholeAsync(stores, seed);
    }

    /// <summary>Identifiers that are guessed, sequential or forged, and filters that carry SQL, find nothing of the other tenant.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Guessed_sequential_or_forged_identifiers_find_nothing_of_another_tenant()
    {
        var (stores, seed) = await SeededAsync();
        var (a, b) = (seed.First.Tenant, seed.Second);
        foreach (var guess in new[] { b.Run.Value.ToUpperInvariant(), b.Run.Value + "0", b.Run.Value[..^1], "1", "0", Guid.Empty.ToString("N"), "default" })
        {
            (await stores.Runs.GetAsync(a, new RunId(guess), Ct)).Should().BeNull($"the run '{guess}' is not the caller's");
            (await stores.Journal.ReadAsync(a, new RunId(guess), 0, Ct)).Step.Should().BeNull();
            (await stores.Sessions.GetAsync(a, new SessionId(guess), Ct)).Should().BeNull();
        }

        var file = b.File.Value;
        foreach (var guess in new[] { file[..^1] + (file[^1] == '0' ? '1' : '0'), Guid.Empty.ToString("D"), Guid.CreateVersion7(Next()).ToString("D") })
        {
            (await stores.Files.GetAsync(a, new FileId(guess), Ct)).Should().BeNull($"the file '{guess}' is not the caller's");
        }

        foreach (var forged in new[] { "' OR '1'='1", "x'; DELETE FROM runs; --", "%", "*", TwoTenantSeed.SharedKey + "' OR tenant_id <> '" })
        {
            (await stores.Runs.FindByIdempotencyKeyAsync(a, forged, Ct)).Should().BeNull($"the key {forged} finds nothing");
            (await stores.Runs.ListAsync(a, new RunQuery { Agent = forged }, Ct)).Items.Should().BeEmpty();
        }

        await SecondIsWholeAsync(stores, seed);
    }

    private async Task<(StoreSet Stores, TwoTenantSeed Seed)> SeededAsync()
    {
        var stores = await StoresAsync();
        return (stores, await TwoTenantSeed.SeedAsync(stores, Tenants, Next, Ct));
    }

    private static async Task Refused(Func<Task> write) => await write.Should().ThrowAsync<InvalidOperationException>("a write with another tenant's identifier is refused");

    // Everything the seed wrote for the second tenant is there and unchanged.
    private static async Task SecondIsWholeAsync(StoreSet stores, TwoTenantSeed seed)
    {
        var b = seed.Second;
        var run = await stores.Runs.GetAsync(b.Tenant, b.Run, Ct);
        (run!.Status, run.NextStep, run.HostReference, run.IdempotencyKey).Should().Be((RunStatus.Pending, 1, "host-" + b.Tenant.Value, TwoTenantSeed.SharedKey));
        (await stores.Runs.FindByIdempotencyKeyAsync(b.Tenant, TwoTenantSeed.SharedKey, Ct))!.Id.Should().Be(b.Run);
        var view = await stores.Journal.ReadAsync(b.Tenant, b.Run, 0, Ct);
        view.Step!.Calls.Select(c => c.State).Should().Equal(ToolCallState.Completed, ToolCallState.Completed);
        var messages = await stores.Sessions.ReadMessagesAsync(b.Tenant, b.Session, MessageRange.All, Ct).ToListAsync(Ct);
        messages.Should().HaveCount((int)b.Messages).And.OnlyContain(m => m.Tenant == b.Tenant && m.Content.GetProperty("tenant").GetString() == b.Tenant.Value);
        (await stores.Audit.VerifyAsync(b.Tenant, AuditRange.All, Ct)).Should().Be(new AuditVerification(true, b.AuditRecords));
        await using var file = await stores.Files.OpenReadAsync(b.Tenant, b.File, Ct);
        using var reader = new StreamReader(file);
        (await reader.ReadToEndAsync(Ct)).Should().Be("file of " + b.Tenant.Value);
    }
}
