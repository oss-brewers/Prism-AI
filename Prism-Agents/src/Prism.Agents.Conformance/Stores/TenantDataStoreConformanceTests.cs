using AwesomeAssertions;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Xunit;

namespace Prism.Agents.Conformance.Stores;

/// <summary><c>TCK-STORE</c> for <see cref="ITenantDataStore"/> (design 02, section 10; WP-3.10): what retention finds past its time and nothing
/// in flight, a user's runs, the erasure of a tenant that leaves its record, operations and audit chain and touches no other tenant, and operations
/// that move only from the state their writer read. Every member finds nothing of another tenant.</summary>
/// <typeparam name="TFixture">The adapter's fixture.</typeparam>
/// <param name="fixture">The fixture.</param>
[Trait("Category", "Conformance")]
public abstract class TenantDataStoreConformanceTests<TFixture>(TFixture fixture) : StoreConformanceTests<TFixture>(fixture)
    where TFixture : IStoreFixture
{
    /// <summary>Root runs that ended before the time are listed oldest first, with their tree; a tree with a run in flight, a run that ended after
    /// the time and a child are not; another tenant finds none of them.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Expired_root_runs_are_listed_oldest_first_and_a_tree_in_flight_is_not()
    {
        var (stores, data) = await DataAsync();
        var first = await EndedAsync(stores, NewRun());
        var second = await EndedAsync(stores, NewRun());
        var child = await EndedAsync(stores, Child(second));
        var busy = await EndedAsync(stores, NewRun());
        await stores.Runs.CreateAsync(Tenants.First, Child(busy), Ct);
        var cut = Next();
        await EndedAsync(stores, NewRun());

        var expired = await data.ListExpiredRunsAsync(Tenants.First, cut, 10, Ct);

        expired.Should().Equal([first.Id, second.Id], "root runs whose tree has ended, oldest first; not a child, nor a tree in flight, nor a run that ended after");
        expired.Should().NotContain(child.Id);
        (await data.ListExpiredRunsAsync(Tenants.First, cut, 1, Ct)).Should().Equal(first.Id);
        (await data.ListExpiredRunsAsync(Tenants.Second, cut, 10, Ct)).Should().BeEmpty();
    }

    /// <summary>Sessions whose expiry has passed are listed, but one a run is advancing; files that expired are listed.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Expired_sessions_and_files_are_listed_and_a_session_in_flight_is_not()
    {
        var (stores, data) = await DataAsync();
        var past = Next();
        var expired = await EndedAsync(stores, NewRun() with { SessionDefaults = new NewSession { EntryAgent = "support", CreatedAt = Next(), ExpiresAt = past } });
        var live = (await stores.Runs.CreateAsync(Tenants.First, NewRun() with { SessionDefaults = new NewSession { EntryAgent = "support", CreatedAt = Next(), ExpiresAt = past } }, Ct)).Run!;
        await EndedAsync(stores, NewRun() with { SessionDefaults = new NewSession { EntryAgent = "support", CreatedAt = Next(), ExpiresAt = Next().AddDays(30) } });
        var file = await stores.Files.WriteAsync(Tenants.First, new NewFile { Name = "a.txt", MediaType = "text/plain", CreatedAt = Next(), ExpiresAt = past }, new MemoryStream([1, 2]), Ct);
        await stores.Files.WriteAsync(Tenants.First, new NewFile { Name = "b.txt", MediaType = "text/plain", CreatedAt = Next() }, new MemoryStream([3]), Ct);
        var now = Next();

        (await data.ListExpiredSessionsAsync(Tenants.First, now, 10, Ct)).Should().Equal([expired.Session], "a session a run is advancing is not expired under it");
        live.Session.Should().NotBe(expired.Session);
        (await data.ListExpiredFilesAsync(Tenants.First, now, now.AddHours(-24), 10, Ct)).Should().Equal(file.Id);
        (await data.ListExpiredSessionsAsync(Tenants.Second, now, 10, Ct)).Should().BeEmpty();
        (await data.ListExpiredFilesAsync(Tenants.Second, now, now, 10, Ct)).Should().BeEmpty();
    }

    /// <summary>A user's runs are listed, oldest first, and no other user's or tenant's.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_users_runs_are_listed_and_no_one_elses()
    {
        var (stores, data) = await DataAsync();
        var bea = new UserId("user:bea");
        var one = (await stores.Runs.CreateAsync(Tenants.First, NewRun() with { User = bea }, Ct)).Run!;
        var two = await EndedAsync(stores, NewRun() with { User = bea });
        await stores.Runs.CreateAsync(Tenants.First, NewRun() with { User = new UserId("user:carl") }, Ct);
        await stores.Runs.CreateAsync(Tenants.Second, NewRun() with { User = bea }, Ct);

        (await data.ListRunsOfUserAsync(Tenants.First, bea, 10, Ct)).Should().Equal(one.Id, two.Id);
        (await data.ListRunsOfUserAsync(Tenants.First, new UserId("user:nobody"), 10, Ct)).Should().BeEmpty();
    }

    /// <summary>Erasing a tenant deletes its runs, sessions, files, settings and quotas, marks its record deleted, and keeps its operations and its
    /// audit chain, which still verifies; another tenant keeps everything.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Erasing_a_tenant_keeps_its_record_operations_and_audit_chain_and_touches_no_other_tenant()
    {
        var (stores, data) = await DataAsync();
        foreach (var tenant in new[] { Tenants.First, Tenants.Second })
        {
            await stores.Tenants.CreateAsync(tenant, new NewTenant { DisplayName = "named", CreatedAt = Next() }, Ct);
            await stores.Tenants.WriteSettingsAsync(tenant, new TenantSettings { CaptureContent = false }, 0, "operator", Ct);
            await stores.Tenants.WriteQuotaAsync(tenant, new QuotaLimit(QuotaKind.ConcurrentRuns, 3), Ct);
            var run = await EndedAsync(stores, NewRun(), tenant);
            await stores.Files.WriteAsync(tenant, new NewFile { Name = "a.txt", MediaType = "text/plain", Run = run.Id, CreatedAt = Next() }, new MemoryStream([1]), Ct);
            await stores.Audit.AppendAsync(tenant, Audit("c1") with { At = Next() }, Ct);
            await data.CreateOperationAsync(tenant, new NewOperation { Id = new OperationId(Guid.NewGuid().ToString("N")), Kind = OperationKind.TenantDeletion, RequestedBy = "operator", RequestedAt = Next() }, Ct);
        }

        var removed = await data.EraseTenantAsync(Tenants.First, Ct);
        var again = await data.EraseTenantAsync(Tenants.First, Ct);

        removed.Should().BePositive();
        again.Should().Be(0, "an erasure can run again");
        (await stores.Runs.ListAsync(Tenants.First, new RunQuery(), Ct)).Items.Should().BeEmpty();
        (await stores.Sessions.ListAsync(Tenants.First, new SessionQuery(), Ct)).Items.Should().BeEmpty();
        (await stores.Files.ListAsync(Tenants.First, new FileQuery(), Ct)).Items.Should().BeEmpty();
        (await stores.Tenants.ReadSettingsAsync(Tenants.First, 1, Ct)).Should().BeNull();
        (await stores.Tenants.ReadQuotasAsync(Tenants.First, Ct)).Should().BeEmpty();
        var record = (await stores.Tenants.GetAsync(Tenants.First, Ct))!;
        (record.Status, record.DisplayName, record.SettingsVersion).Should().Be((TenantStatus.Deleted, (string?)null, 0));
        (await data.ListOperationsAsync(Tenants.First, Ct)).Should().ContainSingle("the operations stay, to report the deletion");
        (await stores.Audit.VerifyAsync(Tenants.First, AuditRange.All, Ct)).Should().Match<AuditVerification>(v => v.Intact && v.Checked == 1);
        (await stores.Runs.ListAsync(Tenants.Second, new RunQuery(), Ct)).Items.Should().ContainSingle();
        (await stores.Files.ListAsync(Tenants.Second, new FileQuery(), Ct)).Items.Should().ContainSingle();
        (await stores.Tenants.GetAsync(Tenants.Second, Ct))!.Status.Should().Be(TenantStatus.Active);
        (await stores.Tenants.ReadQuotasAsync(Tenants.Second, Ct)).Should().ContainSingle();
    }

    /// <summary>An operation is recorded once, read and listed newest first, moved only from the state its writer read, and found by no other
    /// tenant.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task An_operation_moves_only_from_the_state_its_writer_read()
    {
        var (_, data) = await DataAsync();
        var id = new OperationId(Guid.NewGuid().ToString("N"));
        var requested = Next();
        var created = await data.CreateOperationAsync(Tenants.First, new NewOperation
        {
            Id = id,
            Kind = OperationKind.TenantDeletion,
            Target = null,
            RequestedBy = "operator",
            RequestedAt = requested,
            NotBefore = requested.AddDays(7),
            Deadline = requested.AddDays(30),
            Progress = new Dictionary<string, string> { ["previous_status"] = "Active" },
        }, Ct);
        var done = await data.CreateOperationAsync(Tenants.First, new NewOperation
        {
            Id = new OperationId(Guid.NewGuid().ToString("N")),
            Kind = OperationKind.TenantExport,
            State = OperationState.Completed,
            Target = "archive",
            RequestedBy = "operator",
            RequestedAt = Next(),
        }, Ct);

        (created.State, created.NotBefore, created.Deadline, created.Progress["previous_status"]).Should().Be((OperationState.Pending, requested.AddDays(7), requested.AddDays(30), "Active"));
        (done.State, done.Target, done.CompletedAt.HasValue).Should().Be((OperationState.Completed, "archive", true));
        (await data.ListOperationsAsync(Tenants.First, Ct)).Select(o => o.Id).Should().Equal(done.Id, id);
        (await data.UpdateOperationAsync(Tenants.First, id, OperationState.Running, new OperationUpdate { State = OperationState.Completed }, Ct)).Should().BeFalse("it is pending, not running");
        (await data.UpdateOperationAsync(Tenants.First, id, OperationState.Pending, new OperationUpdate
        {
            State = OperationState.Failed,
            Progress = new Dictionary<string, string> { ["previous_status"] = "Active", ["run_host"] = "in-process" },
            Error = "unexpected: a part failed",
        }, Ct)).Should().BeTrue();
        var failed = (await data.GetOperationAsync(Tenants.First, id, Ct))!;
        (failed.State, failed.Error, failed.Progress["run_host"]).Should().Be((OperationState.Failed, "unexpected: a part failed", "in-process"));
        (await data.UpdateOperationAsync(Tenants.First, id, OperationState.Failed, new OperationUpdate { State = OperationState.Running }, Ct)).Should().BeTrue();
        var running = (await data.GetOperationAsync(Tenants.First, id, Ct))!;
        (running.Error, running.Progress.Count).Should().Be(((string?)null, 2), "no progress given keeps the recorded progress, and the error is cleared");
        (await data.GetOperationAsync(Tenants.Second, id, Ct)).Should().BeNull();
        (await data.ListOperationsAsync(Tenants.Second, Ct)).Should().BeEmpty();
        (await data.UpdateOperationAsync(Tenants.Second, id, OperationState.Running, new OperationUpdate { State = OperationState.Completed }, Ct)).Should().BeFalse();
    }

    private async ValueTask<(StoreSet Stores, ITenantDataStore Data)> DataAsync()
    {
        var stores = await StoresAsync();
        return (stores, stores.Data ?? throw new InvalidOperationException("The store set has no ITenantDataStore; the suite of a tenant's data needs one (WP-3.10)."));
    }

    private NewRun Child(RunRecord parent) => NewRun(session: parent.Session) with { RootRun = parent.RootRun, ParentRun = parent.Id, Depth = parent.Depth + 1, SessionDefaults = new NewSession { EntryAgent = "support", CreatedAt = Next() } };

    private async ValueTask<RunRecord> EndedAsync(StoreSet stores, NewRun run, TenantId? tenant = null)
    {
        var owner = tenant ?? Tenants.First;
        var created = (await stores.Runs.CreateAsync(owner, run, Ct)).Run!;
        await stores.Runs.ProjectAsync(owner, created.Id, new RunProjection
        {
            Status = RunStatus.Completed,
            Sequence = 1,
            At = Next(),
            End = new RunEnd { Status = RunStatus.Completed, Reason = RunEndReason.Completed, Output = "done" },
        }, Ct);
        return (await stores.Runs.GetAsync(owner, created.Id, Ct))!;
    }
}
