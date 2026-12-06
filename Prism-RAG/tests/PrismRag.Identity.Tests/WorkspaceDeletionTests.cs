using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Storage;
using PrismRag.Identity.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Identity.Tests;

/// <summary>
/// The deletion of a workspace (design document 02, section 11; FR-ID-042; WP-9.1) through the whole API, with the
/// workers that run its job: once it completes, no table holds a row of the workspace, the index holds no record of it
/// and the blob store no blob under its prefix, while another workspace keeps all of its own; and the completion is in
/// the audit log.
/// </summary>
[Trait("Category", "Integration")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class WorkspaceDeletionTests(PostgresFixture server) : IAsyncLifetime
{
    /// <summary>
    /// The tables that keep a deleted workspace's id on purpose: the audit log, which is append-only and kept for its
    /// retention period (design document 02, section 11), and the delivery records of messages and jobs, which name the
    /// workspace they were published in and which the outbox and the queue remove by their own retention.
    /// </summary>
    private static readonly HashSet<string> _kept = new(StringComparer.Ordinal) { "audit_events", "outbox_messages", "jobs", "job_queue" };

    private LifecycleApi _api = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _api = await LifecycleApi.StartAsync(server, workers: true);

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task No_rows_records_or_blobs_remain_for_the_workspace__another_keeps_its_own__and_the_completion_is_audited()
    {
        var owner = await _api.SignUpAsync("Owner");
        var member = await _api.SignUpAsync("Member");
        var doomed = await LifecycleApi.TeamAsync(owner, "Doomed", (member, "editor"));
        var kept = await LifecycleApi.TeamAsync(owner, "Kept", (member, "editor"));
        var (doomedDataset, dimensions) = await SeedAsync(owner, member, doomed);
        var (keptDataset, _) = await SeedAsync(owner, member, kept);
        // The usage meter saves a batch and then adds it to the quota counters (WP-9.3): a deletion between the two would
        // leave a counter of the deleted workspace, and the other workspace's counters would grow after they were read. The
        // seeding's usage is let settle first.
        await UsageSettledAsync(doomed);
        await UsageSettledAsync(kept);
        var keptRows = await _api.RowsWithAsync("workspace_id", kept.Value);
        var keptRecords = await _api.RecordsAsync(dimensions, kept, keptDataset);
        (await _api.RecordsAsync(dimensions, doomed, doomedDataset)).Should().BePositive();
        (await BlobsAsync(doomed)).Should().BePositive();

        owner.Browser.Workspace = null;
        var deletion = await owner.Browser.DeleteAsync($"/api/v1/workspaces/{doomed}");
        await _api.CompletedAsync("workspace.deletion_completed", doomed.ToString());

        deletion.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await _api.RowsWithAsync("workspace_id", doomed.Value)).Where(table => table.Value > 0 && !_kept.Contains(table.Key)).Should().BeEmpty("no table keeps a row of a deleted workspace");
        (await _api.ScalarAsync("SELECT count(*) FROM workspaces WHERE id = @p0", doomed.Value)).Should().Be(0);
        (await _api.RecordsAsync(dimensions, doomed, doomedDataset)).Should().Be(0);
        (await BlobsAsync(doomed)).Should().Be(0);
        // The usage meter writes its records in the background, so the other workspace's usage may still grow; nothing of it goes.
        var keptAfter = await _api.RowsWithAsync("workspace_id", kept.Value);
        keptAfter.Where(table => table.Key != "usage_events").Should().Equal(keptRows.Where(table => table.Key != "usage_events"), "another workspace keeps every row");
        keptAfter["usage_events"].Should().BeGreaterThanOrEqualTo(keptRows["usage_events"], "another workspace keeps its usage");
        (await _api.RecordsAsync(dimensions, kept, keptDataset)).Should().Be(keptRecords);
        (await BlobsAsync(kept)).Should().BePositive();
        (await _api.ScalarAsync(
            "SELECT count(*) FROM audit_events WHERE action = 'workspace.deletion_completed' AND outcome = 'success' AND workspace_id = @p0 AND actor = @p1 AND target_kind = 'workspace'",
            doomed.Value,
            owner.Id.Value)).Should().Be(1);
    }

    [Fact]
    public async Task The_deletion_job_of_a_workspace_already_removed__completes_without_doing_anything()
    {
        var owner = await _api.SignUpAsync("Owner");
        var doomed = await LifecycleApi.TeamAsync(owner, "Doomed");
        (await owner.Browser.DeleteAsync($"/api/v1/workspaces/{doomed}")).StatusCode.Should().Be(HttpStatusCode.Accepted);
        await _api.CompletedAsync("workspace.deletion_completed", doomed.ToString());

        // Delivered again, as a job may be after a lost lease: the workspace is gone, so nothing is done or recorded twice.
        await using (var scope = _api.Host.App.Services.CreateAsyncScope())
        {
            var handler = scope.ServiceProvider.GetRequiredService<Application.WorkspaceDeletionJobHandler>();
            var envelope = Application.WorkspaceDeletionJob.Envelope(doomed, owner.Id, IdFactory.System);
            var outcome = await handler.HandleAsync(Application.WorkspaceDeletionJob.FromEnvelope(envelope), new PrismRag.Infrastructure.Jobs.JobContext(envelope, 2, 5), Cancellation);
            outcome.Should().Be(PrismRag.Infrastructure.Jobs.JobOutcome.Completed);
        }

        (await _api.ScalarAsync("SELECT count(*) FROM audit_events WHERE action = 'workspace.deletion_completed' AND target_id = @p0", doomed.ToString())).Should().Be(1);
    }

    // A dataset with an indexed document, an assistant with a conversation, a key and a pending invitation.
    private static async Task<(string Dataset, int Dimensions)> SeedAsync(ApiUser owner, ApiUser member, WorkspaceId workspace)
    {
        var (dataset, dimensions) = await LifecycleApi.DatasetAsync(owner, workspace);
        var document = await LifecycleApi.UploadAsync(member, workspace, dataset, "handbook.txt", "Annual leave is twenty-five days.", parse: true);
        await LifecycleApi.IndexedAsync(member, workspace, dataset, document);
        var instance = $"chat-{IdFactory.System.NewGuid():N}";
        owner.Browser.Workspace = workspace;
        (await owner.Browser.PostAsync("/api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = instance, apiKey = ScriptedModelProvider.ValidKey })).StatusCode.Should().Be(HttpStatusCode.Created);
        var assistant = (await LifecycleApi.ReadAsync<JsonElement>(await owner.Browser.PostAsync("/api/v1/assistants", new { name = "Helper", chatModel = $"{ScriptedModelProvider.ChatModel}@{instance}@{ScriptedModelProvider.ProviderId}" }))).GetProperty("id").GetString();
        (await owner.Browser.PostAsync($"/api/v1/assistants/{assistant}/conversations", new { title = "Questions" })).StatusCode.Should().Be(HttpStatusCode.Created);
        (await owner.Browser.PostAsync("/api/v1/api-keys", new CreateApiKeyRequest("reader", ["datasets:read"]))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await owner.Browser.PostAsync($"/api/v1/workspaces/{workspace}/invitations", new InviteMemberRequest($"pending-{IdFactory.System.NewGuid():N}@example.com"))).StatusCode.Should().Be(HttpStatusCode.Created);
        return (dataset, dimensions);
    }

    // Settled when two reads of the workspace's usage records and quota counters, longer apart than the meter's flush
    // interval, agree.
    private async Task UsageSettledAsync(WorkspaceId workspace)
    {
        const string Usage = "SELECT (SELECT count(*) FROM usage_events WHERE workspace_id = @p0) + (SELECT coalesce(sum(used), 0) FROM quota_usage WHERE workspace_id = @p0)";
        var last = -1L;
        await Eventually.BecomesTrueAsync(
            async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(3), Cancellation);
                var now = await _api.ScalarAsync(Usage, workspace.Value);
                var settled = now == last;
                last = now;
                return settled;
            },
            "the seeding's usage is written and counted",
            TimeSpan.FromMinutes(1),
            Cancellation);
    }

    private async Task<int> BlobsAsync(WorkspaceId workspace)
    {
        var count = 0;
        await foreach (var _ in _api.Host.App.Services.GetRequiredService<IBlobStore>().ListAsync(BlobPrefix.ForWorkspace(workspace), Cancellation))
        {
            count++;
        }

        return count;
    }
}
