using PrismRag.Abstractions.Operations;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Platform.Application;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Platform.Tests;

/// <summary>
/// The retention job through the whole API host (FR-ADM-012; design document 02, section 11), its clock a fake one: what
/// is older than its workspace's period goes and what is newer stays; a workspace's own period wins over the platform's;
/// deleted assistants and temporary blobs go after theirs; and the audit log's months beyond its retention are dropped.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PlatformDatabaseCollection.Name)]
public sealed class RetentionJobsTests(PostgresFixture server) : IAsyncLifetime
{
    private DataLifecycleApi _api = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _api = await DataLifecycleApi.StartAsync(server, workers: false);

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task Conversations_older_than_the_period__are_purged__newer_kept__and_a_workspaces_own_period_wins()
    {
        var first = await _api.SignUpAsync("First");
        var second = await _api.SignUpAsync("Second");
        var (firstOld, firstNew) = await ConversationsAsync(first, ageDays: 40);
        var (secondOld, secondNew) = await ConversationsAsync(second, ageDays: 40);
        await _api.Services.GetRequiredService<ISettings>().SetAsync(RetentionPolicy.ConversationsDays, 30, null, Cancellation);
        second.Browser.Workspace = second.Personal;
        var overridden = await DataLifecycleApi.ReadAsync<List<RetentionSettingResponse>>(await second.Browser.SendAsync(HttpMethod.Put, $"/api/v1/workspaces/{second.Personal}/retention/conversations", new SetRetentionRequest(60)));

        var pass = await JobAt(TimeProvider.System.GetUtcNow()).RunAsync(Cancellation);
        var firstLeft = await ConversationIdsAsync(first.Personal);
        var secondLeft = await ConversationIdsAsync(second.Personal);
        await second.Browser.SendAsync(HttpMethod.Put, $"/api/v1/workspaces/{second.Personal}/retention/conversations", new SetRetentionRequest(null));
        await JobAt(TimeProvider.System.GetUtcNow()).RunAsync(Cancellation);

        overridden.Single(setting => setting.Category == "conversations").Should().BeEquivalentTo(new { Value = 60, PlatformValue = 30, Overridden = true, Unit = "days" });
        firstLeft.Should().BeEquivalentTo([firstNew]);
        secondLeft.Should().BeEquivalentTo([secondOld, secondNew], "the workspace keeps its conversations for 60 days");
        (await ConversationIdsAsync(second.Personal)).Should().BeEquivalentTo([secondNew], "without its own period the platform's applies");
        pass.Single(line => line.Purger == "conversations").Removed.Should().Be(1);
        (await _api.ScalarAsync("SELECT count(*) FROM messages WHERE conversation_id = @p0", ConversationId.Parse(firstOld).Value)).Should().Be(0);
    }

    [Fact]
    public async Task Deleted_assistants_and_temporary_blobs__go_after_their_period__newer_ones_stay()
    {
        var owner = await _api.SignUpAsync("Owner");
        var other = await _api.SignUpAsync("Other");
        await DataLifecycleApi.ModelsAsync(owner, owner.Personal);
        var gone = await DataLifecycleApi.AssistantAsync(owner, owner.Personal, "Deleted long ago");
        var recent = await DataLifecycleApi.AssistantAsync(owner, owner.Personal, "Deleted today");
        (await owner.Browser.SendAsync(HttpMethod.Delete, $"/api/v1/assistants/{gone}", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await owner.Browser.SendAsync(HttpMethod.Delete, $"/api/v1/assistants/{recent}", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await _api.ExecuteAsync("UPDATE assistants SET deleted_at = now() - interval '8 days' WHERE id = @p0", AssistantId.Parse(gone).Value);
        var blobs = _api.Services.GetRequiredService<IBlobStore>();
        var ownerPart = BlobKey.Temporary(owner.Personal, "upload-part-00001");
        var otherPart = BlobKey.Temporary(other.Personal, "upload-part-00001");
        await blobs.PutAsync(ownerPart, new MemoryStream([1, 2, 3]), null, Cancellation);
        await blobs.PutAsync(otherPart, new MemoryStream([1, 2, 3]), null, Cancellation);
        other.Browser.Workspace = other.Personal;
        (await other.Browser.SendAsync(HttpMethod.Put, $"/api/v1/workspaces/{other.Personal}/retention/temporaryBlobs", new SetRetentionRequest(48))).StatusCode.Should().Be(HttpStatusCode.OK);

        var pass = await JobAt(TimeProvider.System.GetUtcNow().AddHours(25)).RunAsync(Cancellation);

        (await _api.ScalarAsync("SELECT count(*) FROM assistants WHERE id = @p0", AssistantId.Parse(gone).Value)).Should().Be(0);
        (await _api.ScalarAsync("SELECT count(*) FROM assistants WHERE id = @p0", AssistantId.Parse(recent).Value)).Should().Be(1, "a resource deleted a day ago is kept for seven");
        (await blobs.HeadAsync(ownerPart, Cancellation)).Should().BeNull("a temporary blob is kept for 24 hours");
        (await blobs.HeadAsync(otherPart, Cancellation)).Should().NotBeNull("that workspace keeps its temporary blobs for 48 hours");
        pass.Single(line => line.Purger == "conversations.deleted_assistants").Removed.Should().Be(1);
        pass.Single(line => line.Purger == "platform.temporary_blobs").Removed.Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Partition_drops__the_audit_months_beyond_its_retention__and_a_retention_of_nothing_keeps_the_log_whole()
    {
        var now = TimeProvider.System.GetUtcNow();
        var current = PartitionOf(now);
        (await PartitionExistsAsync(current)).Should().BeTrue("the migration makes the current month's partition");
        var settings = _api.Services.GetRequiredService<ISettings>();
        await settings.SetAsync(RetentionPolicy.AuditMonths, 0, null, Cancellation);

        var whole = await JobAt(now.AddMonths(30)).RunAsync(Cancellation);
        var keptWhole = await PartitionExistsAsync(current);
        await settings.SetAsync(RetentionPolicy.AuditMonths, 24, null, Cancellation);
        var withinRetention = await JobAt(now.AddMonths(12)).RunAsync(Cancellation);
        var keptWithin = await PartitionExistsAsync(current);
        var beyond = await JobAt(now.AddMonths(30)).RunAsync(Cancellation);

        whole.Should().NotContain(line => line.Purger == "audit");
        keptWhole.Should().BeTrue();
        withinRetention.Single(line => line.Purger == "audit").Removed.Should().Be(0);
        keptWithin.Should().BeTrue();
        beyond.Single(line => line.Purger == "audit").Removed.Should().BeGreaterThanOrEqualTo(1);
        (await PartitionExistsAsync(current)).Should().BeFalse("a month 30 months old is beyond a retention of 24");
    }

    private static string PartitionOf(DateTimeOffset at) => $"{RetentionJobs.AuditTable}_{at.UtcDateTime:yyyy_MM}";

    private RetentionJobs JobAt(DateTimeOffset now) => new(
        _api.Services.GetServices<IRetentionPurger>(),
        _api.Services.GetRequiredService<ISettings>(),
        new RetentionOptions(),
        new FakeTimeProvider(now),
        NullLogger<RetentionJobs>.Instance,
        _api.Services.GetService<PartitionMaintenance>());

    private async Task<bool> PartitionExistsAsync(string name) =>
        await _api.ScalarAsync("SELECT count(*) FROM pg_class WHERE relname = @p0", name) > 0;

    // An assistant with two conversations, the first of them last active the days given ago; their ids, old and new.
    private async Task<(string Old, string New)> ConversationsAsync(ApiUser owner, int ageDays)
    {
        await DataLifecycleApi.ModelsAsync(owner, owner.Personal);
        var assistant = await DataLifecycleApi.AssistantAsync(owner, owner.Personal, "Helper");
        var old = (await DataLifecycleApi.ReadAsync<JsonElement>(await owner.Browser.PostAsync($"/api/v1/assistants/{assistant}/conversations", new { }))).GetProperty("id").GetString()!;
        var recent = (await DataLifecycleApi.ReadAsync<JsonElement>(await owner.Browser.PostAsync($"/api/v1/assistants/{assistant}/conversations", new { }))).GetProperty("id").GetString()!;
        await _api.ExecuteAsync(
            $"UPDATE conversations SET created_at = now() - interval '{ageDays} days', last_message_at = now() - interval '{ageDays} days' WHERE id = @p0",
            ConversationId.Parse(old).Value);
        return (old, recent);
    }

    private async Task<List<string>> ConversationIdsAsync(WorkspaceId workspace)
    {
        await using var connection = new Npgsql.NpgsqlConnection(_api.Database);
        await connection.OpenAsync(Cancellation);
        await using var command = new Npgsql.NpgsqlCommand("SELECT id FROM conversations WHERE workspace_id = @workspace ORDER BY created_at", connection);
        command.Parameters.AddWithValue("workspace", workspace.Value);
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Cancellation);
        while (await reader.ReadAsync(Cancellation))
        {
            ids.Add(ConversationId.FromGuid(reader.GetGuid(0)).ToString());
        }

        return ids;
    }
}
