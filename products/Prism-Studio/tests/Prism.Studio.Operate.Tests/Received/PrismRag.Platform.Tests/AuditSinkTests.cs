using PrismRag.Abstractions.Hosting;
using PrismRag.Platform.Application;
using PrismRag.Platform.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Tests;

/// <summary>The knowledge side's audit records reach the platform's audit log (C1.3).</summary>
[Trait("Category", "Unit")]
public sealed class AuditSinkTests
{
    [Fact]
    public async Task A_knowledge_record__is_appended_once__with_every_field_mapped()
    {
        var log = new RecordingLog();
        var sink = new PlatformAuditSink(log);
        var tenant = WorkspaceId.New();
        var actor = UserId.New();
        var record = new KnowledgeAuditRecord(tenant, "user", actor.ToString(), "dataset.sharing_change", "dataset", "d1", KnowledgeAuditRecord.Success, DateTimeOffset.UnixEpoch)
        {
            SourceAddress = "10.0.0.1",
            Details = new Dictionary<string, string>(StringComparer.Ordinal) { ["sharingScope"] = "workspace" },
        };

        await sink.WriteAsync(record, TestContext.Current.CancellationToken);

        var written = Assert.Single(log.Records);
        Assert.Equal("dataset.sharing_change", written.Action);
        Assert.Equal(AuditRecord.Success, written.Outcome);
        Assert.Equal(tenant, written.Workspace);
        Assert.Equal(actor, written.Actor);
        Assert.Equal(("dataset", "d1"), (written.TargetKind, written.TargetId));
        Assert.Equal("10.0.0.1", written.SourceAddress);
        Assert.Equal("workspace", written.Details!["sharingScope"]);
    }

    [Fact]
    public async Task A_record_without_a_user__has_no_actor()
    {
        var log = new RecordingLog();

        await new PlatformAuditSink(log).WriteAsync(new KnowledgeAuditRecord(null, "system", null, "upload.quarantined", "upload", "u1", KnowledgeAuditRecord.Success, DateTimeOffset.UnixEpoch), TestContext.Current.CancellationToken);

        Assert.Null(Assert.Single(log.Records).Actor);
    }

    private sealed class RecordingLog : IAuditLog
    {
        public List<AuditRecord> Records { get; } = [];

        public Task AppendAsync(AuditRecord record, CancellationToken cancellationToken)
        {
            Records.Add(record);
            return Task.CompletedTask;
        }
    }
}
