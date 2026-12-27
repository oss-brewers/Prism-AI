using PrismRag.Abstractions.Operations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Platform.Contracts;
using PrismRag.Platform.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Platform.Tests;

// Received from Prism-RAG C3.5 (2026-12-27): taken out of PlatformTests.cs with the audit log.

[Collection(PlatformDatabaseCollection.Name)]
public sealed class AuditLogTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Append__chains_each_record_to_the_one_before__and_the_chain_verifies()
    {
        await using var platform = await PlatformHarness.CreateAsync(server);
        var log = platform.Services.GetRequiredService<IAuditLog>();

        // A time finer than PostgreSQL keeps, as a real clock gives.
        platform.Time.Advance(TimeSpan.FromTicks(1_234_567));

        await log.AppendAsync(new AuditRecord("auth.sign_in", AuditRecord.Success, Actor: UserId.New(), SourceAddress: "10.0.0.1"), Cancellation);
        await log.AppendAsync(new AuditRecord("api_key.create", AuditRecord.Success, WorkspaceId.New(), Details: new Dictionary<string, string> { ["status"] = "201" }), Cancellation);
        await log.AppendAsync(new AuditRecord("auth.sign_in", AuditRecord.Failure), Cancellation);

        await using var scope = platform.Services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<AuditLogReader>();
        var records = await reader.ListAsync(null, null, null, null, null, 10, Cancellation);
        (await platform.CountAsync("SELECT count(*) FROM audit_events a JOIN audit_events b ON b.prev_hash = a.hash")).Should().Be(2);
        records.Select(record => record.Action).Should().Equal("auth.sign_in", "api_key.create", "auth.sign_in");
        (await reader.VerifyAsync(Cancellation)).Should().Be(new AuditVerification(3, Intact: true, FirstBroken: null));
    }

    [Fact]
    public async Task Tampering__with_a_record__is_found_at_that_record()
    {
        await using var platform = await PlatformHarness.CreateAsync(server);
        var log = platform.Services.GetRequiredService<IAuditLog>();
        for (var i = 0; i < 3; i++)
        {
            await log.AppendAsync(new AuditRecord($"action.{i}", AuditRecord.Success), Cancellation);
        }

        // The owner turns the trigger off for a moment, as an intruder with the owner's password could.
        (await platform.OwnerExecuteAsync("""
            ALTER TABLE audit_events DISABLE TRIGGER audit_events_append_only;
            UPDATE audit_events SET outcome = 'failure' WHERE action = 'action.1';
            ALTER TABLE audit_events ENABLE TRIGGER audit_events_append_only;
            """)).Should().BeNull();

        await using var scope = platform.Services.CreateAsyncScope();
        var verification = await scope.ServiceProvider.GetRequiredService<AuditLogReader>().VerifyAsync(Cancellation);

        verification.Intact.Should().BeFalse();
        verification.FirstBroken.Should().Be(2);
    }

    [Fact]
    public async Task Log__is_append_only__for_the_application_and_its_owner_alike()
    {
        await using var platform = await PlatformHarness.CreateAsync(server);
        await platform.Services.GetRequiredService<IAuditLog>().AppendAsync(new AuditRecord("auth.sign_in", AuditRecord.Success), Cancellation);

        var asApplication = await platform.OwnerExecuteAsync("SET ROLE prismrag_app; UPDATE audit_events SET outcome = 'failure'");
        var asOwnerUpdate = await platform.OwnerExecuteAsync("UPDATE audit_events SET outcome = 'failure'");
        var asOwnerDelete = await platform.OwnerExecuteAsync("DELETE FROM audit_events");

        asApplication.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        asOwnerUpdate.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        asOwnerDelete.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        (await platform.CountAsync("SELECT count(*) FROM audit_events WHERE outcome = 'success'")).Should().Be(1);
    }

    [Fact]
    public async Task List_and_export__filter_by_action_workspace_and_time()
    {
        await using var platform = await PlatformHarness.CreateAsync(server);
        var log = platform.Services.GetRequiredService<IAuditLog>();
        var workspace = WorkspaceId.New();
        await log.AppendAsync(new AuditRecord("auth.sign_in", AuditRecord.Success), Cancellation);
        platform.Time.Advance(TimeSpan.FromHours(1));
        await log.AppendAsync(new AuditRecord("workspace.member_remove", AuditRecord.Success, workspace), Cancellation);
        await log.AppendAsync(new AuditRecord("auth.sign_in", AuditRecord.Success, workspace), Cancellation);

        await using var scope = platform.Services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<AuditLogReader>();
        var signIns = await reader.ListAsync("auth.sign_in", null, null, null, null, 10, Cancellation);
        var inWorkspace = await reader.ListAsync(null, workspace, null, null, null, 10, Cancellation);
        var later = await reader.ListAsync(null, null, platform.Time.GetUtcNow(), null, null, 10, Cancellation);
        var page = await reader.ListAsync(null, null, null, null, before: signIns[0].Sequence, 1, Cancellation);
        var exported = new List<AuditEventResponse>();
        await foreach (var record in reader.ExportAsync(null, null, null, platform.Time.GetUtcNow(), Cancellation))
        {
            exported.Add(record);
        }

        signIns.Should().HaveCount(2);
        inWorkspace.Should().HaveCount(2).And.OnlyContain(record => record.Workspace == workspace);
        later.Should().HaveCount(2);
        page.Should().ContainSingle().Which.Action.Should().Be("workspace.member_remove");
        exported.Should().ContainSingle().Which.Action.Should().Be("auth.sign_in");
    }
}
