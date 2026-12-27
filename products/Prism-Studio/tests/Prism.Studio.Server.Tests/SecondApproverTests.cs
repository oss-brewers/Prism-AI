using System.Net;
using Npgsql;
using Prism.Studio.TestSupport;
using static Prism.Studio.Server.Tests.PublishRoutesTests;
using static Prism.Studio.Server.Tests.WorkspaceRoutesTests;

namespace Prism.Studio.Server.Tests;

/// <summary>T6.6: where the workspace's publishing rules ask for a second person, a publication waits in the inbox under <c>st:</c> and is applied by
/// the decision of an approver who is not the publisher; a rejection publishes nothing.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class SecondApproverTests(PostgreSqlFixture postgres)
{
    private const string Inbox = "/api/v1/workspaces/acme/inbox";

    private static async Task<long> VersionsAsync(ServerRig rig)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM prism_studio.design_versions", connection);
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    [Fact]
    public async Task The_publisher_cannot_approve_their_own_a_rejection_publishes_nothing_and_an_approval_publishes_once()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, _, design) = await DesignAsync(rig);
        var (bea, beaId) = await SignUpAsync(rig, "Bea");
        await MemberAsync(rig, beaId, "admin");
        (await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { publishing = new { secondApprover = true } })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var hash = await SaveAsync(ada, design, Agent("Help."));

        var (asked, change) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash, notes = "Please." });
        asked.StatusCode.Should().Be(HttpStatusCode.Accepted, change.ToString());
        (await VersionsAsync(rig)).Should().Be(0, "a publication that waits for a second person publishes nothing yet");
        var id = $"st:{change.GetProperty("id").GetString()}";

        var (_, mine) = await ada.SendAsync(HttpMethod.Get, Inbox);
        mine.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == id).GetProperty("canDecide").GetBoolean().Should().BeFalse();
        (await ada.SendAsync(HttpMethod.Post, $"{Inbox}/{id}/decision", new { decision = "approve" })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (_, theirs) = await bea.SendAsync(HttpMethod.Get, Inbox);
        var item = theirs.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == id);
        item.GetProperty("kind").GetString().Should().Be("publication");
        item.GetProperty("canDecide").GetBoolean().Should().BeTrue();
        item.GetProperty("request").GetProperty("design").GetString().Should().Be("helper");
        (await bea.SendAsync(HttpMethod.Post, $"{Inbox}/{id}/decision", new { decision = "approve_with_modification", modified = new { } })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (rejected, _) = await bea.SendAsync(HttpMethod.Post, $"{Inbox}/{id}/decision", new { decision = "reject", comment = "Not yet." });
        rejected.StatusCode.Should().Be(HttpStatusCode.OK);
        (await VersionsAsync(rig)).Should().Be(0, "a rejection leaves nothing published");
        (await bea.SendAsync(HttpMethod.Post, $"{Inbox}/{id}/decision", new { decision = "approve" })).Response.StatusCode.Should().Be(HttpStatusCode.Conflict, "a change is decided once");

        var (_, again) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
        var (approved, view) = await bea.SendAsync(HttpMethod.Post, $"{Inbox}/st:{again.GetProperty("id").GetString()}/decision", new { decision = "approve" });
        approved.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        (await VersionsAsync(rig)).Should().Be(1);
        (await bea.SendAsync(HttpMethod.Get, Inbox)).Body.GetProperty("items").EnumerateArray().Should().NotContain(i => i.GetProperty("id").GetString()!.StartsWith("st:", StringComparison.Ordinal));
    }
}
