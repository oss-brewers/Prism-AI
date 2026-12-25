using System.Net;
using Npgsql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T4.5: <c>GET /provisioning</c> shows where the workspace stands, and <c>DELETE</c> of the workspace, by its owner alone, starts the
/// deletion as an operation to follow.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class LifecycleRoutesTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_member_reads_where_the_workspace_stands()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);

        var (response, body) = await rig.SendAsync(HttpMethod.Get, "provisioning", ServerRig.Viewer);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.GetProperty("state").GetString().Should().Be("active");
        body.GetProperty("workspace").GetString().Should().Be("acme");
    }

    [Theory]
    [InlineData(ServerRig.Admin)]
    [InlineData(ServerRig.Builder)]
    [InlineData(ServerRig.Key)]
    public async Task Only_the_owner_deletes_the_workspace(string key)
    {
        await using var rig = await ServerRig.CreateAsync(postgres);

        (await rig.SendAsync(HttpMethod.Delete, "/api/v1/workspaces/acme", key)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await rig.SendAsync(HttpMethod.Get, "provisioning", ServerRig.Viewer)).Body.GetProperty("state").GetString().Should().Be("active");
    }

    [Fact]
    public async Task The_owner_starts_the_deletion_and_follows_it()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);

        var (response, body) = await rig.SendAsync(HttpMethod.Delete, "/api/v1/workspaces/acme", ServerRig.OwnerKey);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        response.Headers.Location!.OriginalString.Should().Be("/api/v1/workspaces/acme/provisioning");
        body.GetProperty("kind").GetString().Should().Be("delete");
        body.GetProperty("state").GetString().Should().Be("running");
        var (_, view) = await rig.SendAsync(HttpMethod.Get, "provisioning", ServerRig.OwnerKey);
        view.GetProperty("state").GetString().Should().Be("deleting");
        view.GetProperty("operation").GetProperty("id").GetString().Should().Be(body.GetProperty("id").GetString());

        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var apps = new NpgsqlCommand("SELECT count(*) FROM prism_studio.apps WHERE workspace_id = 'acme' AND state = 'enabled'", connection);
        ((long)(await apps.ExecuteScalarAsync(TestContext.Current.CancellationToken))!).Should().Be(0, "the apps stop accepting requests at once");
        (await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", ServerRig.Builder, new { input = new { text = "x" } })).Response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }
}
