using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Prism.Agents.Audit;
using Prism.Agents.Memory;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Gateway.Storage;
using Prism.Gateway.Usage;

namespace Prism.Agents.Tests.Tenants;

/// <summary>WP-3.10, <c>DeletionCompletenessTests</c> on the in-memory stores and the in-process host (design 02, section 10; MEM-6, TEN-8; the
/// PostgreSQL half is in <c>Prism.Agents.IntegrationTests</c>): after deleting a run, a session, a user and a tenant, nothing that names them is
/// left in any store or in the run host, every registered eraser was called, Prism Gateway was asked to forget their tags, and the audit records
/// remain and verify.</summary>
[Trait("Category", "Security")]
public sealed class DeletionCompletenessTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_deleted_session_leaves_no_message_run_file_or_host_record_and_its_tags_are_forgotten()
    {
        var ledger = Substitute.For<IUsageLedger>();
        await using var rig = await LifecycleRig.CreateAsync(b => b.WithServices(s => s.AddSingleton(ledger)));
        var acme = await rig.TenantAsync("acme");
        var session = SessionId.New(rig.Host.Time);
        var first = await rig.RunAsync(acme, "session text one", session);
        var second = await rig.RunAsync(acme, "session text two", session);
        var child = await rig.RunAsync(acme, "child text", parent: second);
        await rig.FileAsync(acme, session: session);
        await rig.FileAsync(acme, child.Id);
        var kept = await rig.RunAsync(acme, "kept text");

        await rig.Admin.DeleteSessionAsync(LifecycleRig.Caller(acme), acme, session, Ct);

        (await rig.Sessions.GetAsync(acme, session, Ct)).Should().BeNull();
        foreach (var gone in new[] { first, second, child })
        {
            (await rig.Runs.GetAsync(acme, gone.Id, Ct)).Should().BeNull();
        }

        (await rig.Sessions.GetAsync(acme, child.Session, Ct)).Should().BeNull("the child run's own session goes with it");
        (await rig.Files.ListAsync(acme, new FileQuery(), Ct)).Items.Should().BeEmpty();
        (await rig.Runs.GetAsync(acme, kept.Id, Ct)).Should().NotBeNull();
        await ledger.Received(1).RemoveTagsAsync("acme", Arg.Is<UsageTagFilter>(f => f.SessionId == session.Value), Arg.Any<CancellationToken>());
        await ledger.Received(1).RemoveTagsAsync("acme", Arg.Is<UsageTagFilter>(f => f.RunId == child.Id.Value), Arg.Any<CancellationToken>());
        var record = (await rig.AuditOfAsync(acme)).Single(r => r.Action == AuditActions.DataDelete);
        (record.TargetKind, record.TargetId, record.Details["runs"]).Should().Be(("session", session.Value, "3"));
        (await rig.Audit.VerifyAsync(acme, AuditRange.All, Ct)).Intact.Should().BeTrue();
    }

    [Fact]
    public async Task A_deleted_user_leaves_no_session_or_run_every_eraser_is_called_and_the_gateway_forgets_the_user()
    {
        var ledger = Substitute.For<IUsageLedger>();
        var eraser = Substitute.For<IUserDataEraser>();
        await using var rig = await LifecycleRig.CreateAsync(b => b.WithServices(s => { s.AddSingleton(ledger); s.AddSingleton(eraser); }));
        var acme = await rig.TenantAsync("acme");
        var bea = new UserId("user:bea");
        var own = await rig.RunAsync(acme, "bea's own session", user: bea);
        var theirs = await rig.RunAsync(acme, "someone's session");
        var inTheirs = await rig.RunAsync(acme, "bea in someone's session", theirs.Session, user: bea);
        var other = await rig.RunAsync(acme, "carl's session", user: new UserId("user:carl"));

        await rig.Admin.DeleteUserDataAsync(LifecycleRig.Caller(acme), acme, bea, Ct);

        (await rig.Sessions.GetAsync(acme, own.Session, Ct)).Should().BeNull();
        (await rig.Runs.GetAsync(acme, own.Id, Ct)).Should().BeNull();
        (await rig.Runs.GetAsync(acme, inTheirs.Id, Ct)).Should().BeNull("a run that acted for the user goes, wherever it is");
        (await rig.Runs.GetAsync(acme, theirs.Id, Ct)).Should().NotBeNull();
        (await rig.Runs.GetAsync(acme, other.Id, Ct)).Should().NotBeNull();
        (await rig.Data.ListRunsOfUserAsync(acme, bea, 10, Ct)).Should().BeEmpty();
        await eraser.Received(1).EraseAsync(acme, bea, Arg.Any<CancellationToken>());
        await ledger.Received(1).RemoveTagsAsync("acme", Arg.Is<UsageTagFilter>(f => f.UserId == bea.Value), Arg.Any<CancellationToken>());

        await rig.Admin.DeleteUserMemoryAsync(LifecycleRig.Caller(acme), acme, new UserId("user:carl"), Ct);
        await eraser.Received(1).EraseAsync(acme, new UserId("user:carl"), Arg.Any<CancellationToken>());
        (await rig.Runs.GetAsync(acme, other.Id, Ct)).Should().NotBeNull("deleting a user's memory deletes the memory alone");
        (await rig.AuditOfAsync(acme)).Where(r => r.Action == AuditActions.DataDelete).Select(r => r.Details["scope"]).Should().Equal("data", "memory");
    }

    [Fact]
    public async Task A_run_or_a_session_in_flight_is_not_deleted_under_it()
    {
        await using var rig = await LifecycleRig.CreateAsync();
        var acme = await rig.TenantAsync("acme");
        var live = await rig.RunAsync(acme, "in flight", ended: false, user: new UserId("user:bea"));
        var caller = LifecycleRig.Caller(acme);

        var run = async () => await rig.Admin.DeleteRunAsync(caller, acme, live.Id, Ct);
        var session = async () => await rig.Admin.DeleteSessionAsync(caller, acme, live.Session, Ct);
        var user = async () => await rig.Admin.DeleteUserDataAsync(caller, acme, new UserId("user:bea"), Ct);

        (await run.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotEnded);
        (await session.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.SessionBusy);
        (await user.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.SessionBusy);
        (await rig.Runs.GetAsync(acme, live.Id, Ct)).Should().NotBeNull();
    }

    [Fact]
    public async Task A_deleted_tenant_leaves_no_row_of_its_own_but_its_record_operations_and_audit_chain()
    {
        var ledger = Substitute.For<IUsageLedger>();
        var settings = Substitute.For<ITenantSettingsStore>();
        var eraser = Substitute.For<IUserDataEraser>();
        await using var rig = await LifecycleRig.CreateAsync(b => b
            .WithOptions(o => o.Tenancy.DeletionGrace = TimeSpan.Zero)
            .WithServices(s => { s.AddSingleton(ledger); s.AddSingleton(settings); s.AddSingleton(eraser); }));
        var acme = await rig.TenantAsync("acme");
        var caller = LifecycleRig.Caller(acme);
        await rig.Admin.UpdateSettingsAsync(caller, acme, new TenantSettings { CaptureContent = false }, 0, Ct);
        await rig.Admin.UpdateQuotasAsync(caller, acme, [new QuotaLimit(QuotaKind.ConcurrentRuns, 2)], Ct);
        var run = await rig.RunAsync(acme, "acme order", user: new UserId("user:bea"));
        await rig.FileAsync(acme, run.Id);
        await rig.FileAsync(acme, content: "a file of no run");
        var operation = await rig.Admin.RequestDeletionAsync(caller, acme, Ct);

        (await rig.Retention.RunOnceAsync(Ct)).DeletionsCompleted.Should().Be(1);

        (await rig.Runs.ListAsync(acme, new RunQuery(), Ct)).Items.Should().BeEmpty();
        (await rig.Sessions.ListAsync(acme, new SessionQuery(), Ct)).Items.Should().BeEmpty();
        (await rig.Files.ListAsync(acme, new FileQuery(), Ct)).Items.Should().BeEmpty();
        (await rig.Tenants.ReadSettingsAsync(acme, 1, Ct)).Should().BeNull();
        (await rig.Tenants.ReadQuotasAsync(acme, Ct)).Should().BeEmpty();
        var record = (await rig.Tenants.GetAsync(acme, Ct))!;
        (record.Status, record.DisplayName, record.SettingsVersion).Should().Be((TenantStatus.Deleted, (string?)null, 0));
        (await rig.Data.GetOperationAsync(acme, operation, Ct))!.State.Should().Be(OperationState.Completed);
        await eraser.Received(1).EraseTenantAsync(acme, Arg.Any<CancellationToken>());
        await ledger.Received(1).DeleteTenantAsync("acme", Arg.Any<CancellationToken>());
        await settings.Received(1).DeleteAsync("acme", Arg.Any<CancellationToken>());
        (await rig.Audit.VerifyAsync(acme, AuditRange.All, Ct)).Intact.Should().BeTrue("the audit records remain and verify");
        (await rig.AuditOfAsync(acme)).Should().Contain(r => r.Action == AuditActions.TenantDelete && r.Details["phase"] == "completed");
    }
}
