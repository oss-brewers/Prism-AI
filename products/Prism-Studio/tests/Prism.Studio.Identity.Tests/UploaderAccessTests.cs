using System.Net;
using System.Text.Json;
using PrismRag.Testing.Infrastructure;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// The uploader's rule (FR-ID-022, WP-9.1): a member who uploaded a document and then lost access to its dataset, by
/// leaving the workspace or by the dataset becoming private to another, still reads, renames and deletes that document by
/// its id, and nothing else: not another member's document, nor the dataset's list.
/// </summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class UploaderAccessTests(PostgresFixture server) : IAsyncLifetime
{
    private LifecycleApi _api = null!;

    public async ValueTask InitializeAsync() => _api = await LifecycleApi.StartAsync(server, workers: false);

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task A_removed_member__reads_renames_and_deletes_their_own_upload_by_id_only__and_cannot_list_the_dataset()
    {
        var owner = await _api.SignUpAsync("Owner");
        var member = await _api.SignUpAsync("Member");
        var team = await LifecycleApi.TeamAsync(owner, "Team", (member, "editor"));
        var (dataset, _) = await LifecycleApi.DatasetAsync(owner, team);
        var own = await LifecycleApi.UploadAsync(member, team, dataset, "mine.txt", "The member's notes.");
        var others = await LifecycleApi.UploadAsync(owner, team, dataset, "theirs.txt", "The owner's notes.");
        owner.Browser.Workspace = team;
        (await owner.Browser.DeleteAsync($"/api/v1/workspaces/{team}/members/{member.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        // The member now acts in their personal workspace: their own document is reached by its id alone.
        member.Browser.Workspace = null;
        var read = await member.Browser.GetAsync($"/api/v1/documents/{own}");
        var other = await member.Browser.GetAsync($"/api/v1/documents/{others}");
        var renamed = await member.Browser.PatchAsync($"/api/v1/documents/{own}", new { name = "renamed.txt" });
        var otherRenamed = await member.Browser.PatchAsync($"/api/v1/documents/{others}", new { name = "stolen.txt" });
        member.Browser.Workspace = team;
        var list = await member.Browser.GetAsync($"/api/v1/datasets/{dataset}/documents");
        var throughDataset = await member.Browser.GetAsync($"/api/v1/datasets/{dataset}/documents/{own}");
        member.Browser.Workspace = null;
        var otherDeleted = await member.Browser.DeleteAsync($"/api/v1/documents/{others}");
        var deleted = await member.Browser.DeleteAsync($"/api/v1/documents/{own}");
        var left = await LifecycleApi.ReadAsync<JsonElement>(await owner.Browser.GetAsync($"/api/v1/datasets/{dataset}/documents"));

        read.StatusCode.Should().Be(HttpStatusCode.OK);
        (await LifecycleApi.ReadAsync<JsonElement>(read)).GetProperty("name").GetString().Should().Be("mine.txt");
        (await LifecycleApi.ReadAsync<JsonElement>(renamed)).GetProperty("name").GetString().Should().Be("renamed.txt");
        other.StatusCode.Should().Be(HttpStatusCode.NotFound, "another member's document does not exist for someone who left");
        otherRenamed.StatusCode.Should().Be(HttpStatusCode.NotFound);
        otherDeleted.StatusCode.Should().Be(HttpStatusCode.NotFound);
        list.StatusCode.Should().Be(HttpStatusCode.NotFound, "the dataset's list belongs to its workspace's members");
        throughDataset.StatusCode.Should().Be(HttpStatusCode.NotFound);
        deleted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        left.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()).Should().Equal(others);
    }

    [Fact]
    public async Task A_member_whose_dataset_became_private_to_another__keeps_their_own_upload_only()
    {
        var owner = await _api.SignUpAsync("Owner");
        var member = await _api.SignUpAsync("Member");
        var team = await LifecycleApi.TeamAsync(owner, "Team", (member, "editor"));
        var (dataset, _) = await LifecycleApi.DatasetAsync(owner, team);
        var own = await LifecycleApi.UploadAsync(member, team, dataset, "mine.txt", "The member's notes.");
        var others = await LifecycleApi.UploadAsync(owner, team, dataset, "theirs.txt", "The owner's notes.");
        owner.Browser.Workspace = team;
        var current = await owner.Browser.GetAsync($"/api/v1/datasets/{dataset}");
        owner.Browser.Headers["If-Match"] = current.Headers.ETag!.Tag;
        (await owner.Browser.PatchAsync($"/api/v1/datasets/{dataset}", new { sharingScope = "private" })).StatusCode.Should().Be(HttpStatusCode.OK);
        owner.Browser.Headers.Remove("If-Match");

        member.Browser.Workspace = team;
        var read = await member.Browser.GetAsync($"/api/v1/documents/{own}");
        var other = await member.Browser.GetAsync($"/api/v1/documents/{others}");
        var list = await member.Browser.GetAsync($"/api/v1/datasets/{dataset}/documents");

        read.StatusCode.Should().Be(HttpStatusCode.OK);
        other.StatusCode.Should().Be(HttpStatusCode.NotFound, "a private dataset of another member does not exist for the caller");
        list.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
