using Npgsql;
using Prism.Agents.Spikes.Audit;
using Prism.Agents.Tenancy;

// Lifted from Prism-RAG tests/PrismRag.Platform.Tests/PlatformTests.cs (AuditLogTests): the three cases of the chain. What changed, and why, is
// marked "Spike:". Left behind: List_and_export__filter_by_action_workspace_and_time, which tests AuditLogReader.ListAsync and ExportAsync
// (EF Core queries over Prism-RAG's schema, with its filters, its paging and its export shape); WP-3.8's IAuditReader and export are its own.
namespace Prism.Agents.Spikes.Audit.Tests;

[Trait("Category", "Integration")] // Spike: Prism-RAG's Platform tests carry the project's tier; here the trait of an integration test.
[Collection(PlatformDatabaseCollection.Name)]
public sealed class AuditLogTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Append__chains_each_record_to_the_one_before__and_the_chain_verifies()
    {
        await using var platform = await PlatformHarness.CreateAsync(server);
        var log = platform.Log; // Spike: platform.Services.GetRequiredService<IAuditLog>().

        // A time finer than PostgreSQL keeps, as a real clock gives.
        platform.Time.Advance(TimeSpan.FromTicks(1_234_567));

        await log.AppendAsync(new AuditRecord("auth.sign_in", AuditRecord.Success, Actor: UserId.Parse("user-1"), SourceAddress: "10.0.0.1"), Cancellation); // Spike: UserId.New().
        await log.AppendAsync(new AuditRecord("api_key.create", AuditRecord.Success, TenantId.Parse("tenant-a"), Details: new Dictionary<string, string> { ["status"] = "201" }), Cancellation); // Spike: WorkspaceId.New().
        await log.AppendAsync(new AuditRecord("auth.sign_in", AuditRecord.Failure), Cancellation);

        var reader = platform.Reader; // Spike: a scope's AuditLogReader.
        var records = await platform.ActionsAsync(); // Spike: reader.ListAsync(null, null, null, null, null, 10, Cancellation), left behind.
        (await platform.CountAsync("SELECT count(*) FROM audit_events a JOIN audit_events b ON b.prev_hash = a.hash")).Should().Be(2);
        records.Should().Equal("auth.sign_in", "api_key.create", "auth.sign_in"); // Spike: records.Select(record => record.Action).
        (await reader.VerifyAsync(Cancellation)).Should().Be(new AuditVerification(3, Intact: true, FirstBroken: null));
    }

    [Fact]
    public async Task Tampering__with_a_record__is_found_at_that_record()
    {
        await using var platform = await PlatformHarness.CreateAsync(server);
        var log = platform.Log; // Spike: platform.Services.GetRequiredService<IAuditLog>().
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

        var verification = await platform.Reader.VerifyAsync(Cancellation); // Spike: a scope's AuditLogReader.

        verification.Intact.Should().BeFalse();
        verification.FirstBroken.Should().Be(2);
    }

    [Fact]
    public async Task Log__is_append_only__for_the_application_and_its_owner_alike()
    {
        await using var platform = await PlatformHarness.CreateAsync(server);
        await platform.Log.AppendAsync(new AuditRecord("auth.sign_in", AuditRecord.Success), Cancellation); // Spike: platform.Services.GetRequiredService<IAuditLog>().

        var asApplication = await platform.OwnerExecuteAsync("SET ROLE prismrag_app; UPDATE audit_events SET outcome = 'failure'");
        var asOwnerUpdate = await platform.OwnerExecuteAsync("UPDATE audit_events SET outcome = 'failure'");
        var asOwnerDelete = await platform.OwnerExecuteAsync("DELETE FROM audit_events");

        asApplication.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        asOwnerUpdate.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        asOwnerDelete.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        (await platform.CountAsync("SELECT count(*) FROM audit_events WHERE outcome = 'success'")).Should().Be(1);
    }
}
