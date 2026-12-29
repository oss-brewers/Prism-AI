using System.Net;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T11.3 through the server: a workspace's administrator reads its usage from the gateway's ledger, by app among the rest and as CSV, and
/// a viewer, a builder and a key do not; usage across workspaces, and the operator's list of workspaces with their use, are the operator's alone.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Security")]
public sealed class UsageRoutesTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Call(FakeModelPlane models, WorkspaceId workspace, string model, long tokens, string? run, decimal? cost) =>
        models.RecordUsage(workspace, new UsageRecordView(Guid.NewGuid().ToString("N"), "Chat", model.Split('/')[0], model)
        {
            InputTokens = tokens,
            OutputTokens = tokens / 4,
            Cost = cost,
            Currency = cost is null ? null : "GBP",
            Feature = "studio.agent",
            OccurredAt = DateTimeOffset.UtcNow.AddMinutes(-10),
            RunId = run,
        });

    [Fact]
    public async Task An_administrator_reads_the_workspaces_usage_and_a_viewer_a_builder_and_a_key_do_not()
    {
        var (rig, models) = await ModelRig.CreateAsync(postgres);
        await using var _ = rig;
        var run = await rig.LinkedRunAsync();
        Call(models, ServerRig.Acme, "acme-ai/fast", 1000, run, 0.0025m);
        Call(models, ServerRig.Acme, "acme-ai/unpriced", 400, run, null);
        Call(models, ServerRig.Acme, "acme-ai/smart", 200, "run_without_a_link", 0.0025m);
        Call(models, new WorkspaceId("globex"), "acme-ai/smart", 9000, null, 0.1m);

        var (read, sums) = await rig.SendAsync(HttpMethod.Get, "usage/sums?by=app", ServerRig.Admin);
        read.StatusCode.Should().Be(HttpStatusCode.OK, sums.ToString());
        var rows = sums.GetProperty("rows").EnumerateArray().ToDictionary(r => r.GetProperty("key").GetString()!);
        rows.Keys.Should().BeEquivalentTo(["plain", "other"]);
        rows["plain"].GetProperty("calls").GetInt64().Should().Be(2);
        rows["plain"].GetProperty("cost").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null, "one call had no price");
        rows["plain"].GetProperty("pricedCost").GetString().Should().Be("0.0025");
        sums.GetProperty("total").GetProperty("calls").GetInt64().Should().Be(3, "globex's call is not acme's");
        sums.GetProperty("total").GetProperty("unpricedCalls").GetInt64().Should().Be(1);

        var (series, days) = await rig.SendAsync(HttpMethod.Get, "usage", ServerRig.Admin);
        series.StatusCode.Should().Be(HttpStatusCode.OK, days.ToString());
        days.GetProperty("items").EnumerateArray().Sum(d => d.GetProperty("calls").GetInt64()).Should().Be(3);

        var csv = await rig.Client.SendAsync(rig.Request(HttpMethod.Get, "usage/sums?by=model&format=csv", ServerRig.Admin), Ct);
        csv.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        (await csv.Content.ReadAsStringAsync(Ct)).Should().StartWith("key,label,cost,").And.Contain("acme-ai/unpriced,acme-ai/unpriced,,,GBP,1,");

        foreach (var key in new[] { ServerRig.Viewer, ServerRig.Builder, ServerRig.Key })
        {
            (await rig.SendAsync(HttpMethod.Get, "usage/sums", key)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden, key);
            (await rig.SendAsync(HttpMethod.Get, "usage", key)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden, key);
        }

        (await rig.SendAsync(HttpMethod.Get, "usage/sums?by=colour", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await rig.SendAsync(HttpMethod.Get, "/api/v1/admin/usage", ServerRig.Admin)).Response.StatusCode.Should().NotBe(HttpStatusCode.OK, "a workspace's administrator is no operator");
    }

    [Fact]
    public async Task Only_the_operator_reads_usage_across_workspaces_and_each_workspaces_use()
    {
        var (rig, models) = await ModelRig.CreateAsync(postgres);
        await using var _ = rig;
        Call(models, ServerRig.Acme, "acme-ai/fast", 1000, null, 0.0025m);
        Call(models, new WorkspaceId("globex"), "acme-ai/unpriced", 9000, null, null);

        var (owner, ownerId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Olu");
        await WorkspaceRoutesTests.MemberAsync(rig, ownerId, "owner");
        (await owner.SendAsync(HttpMethod.Get, "/api/v1/admin/usage")).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (mine, ownSums) = await owner.SendAsync(HttpMethod.Get, "/api/v1/workspaces/acme/usage/sums");
        mine.StatusCode.Should().Be(HttpStatusCode.OK, ownSums.ToString());
        ownSums.GetProperty("total").GetProperty("calls").GetInt64().Should().Be(1, "the owner sees acme alone");

        var (op, opId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Operator");
        await WorkspaceRoutesTests.ExecuteAsync(rig, "UPDATE prism_studio.users SET is_operator = true WHERE id = @u", ("u", opId));
        (op, var signedIn) = await WorkspaceRoutesTests.SignInAsync(rig, await EmailAsync(rig, opId));
        signedIn.Should().Be(opId);

        var (across, page) = await op.SendAsync(HttpMethod.Get, "/api/v1/admin/usage");
        across.StatusCode.Should().Be(HttpStatusCode.OK, page.ToString());
        var items = page.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("key").GetString()!);
        items.Keys.Should().BeEquivalentTo(["acme", "globex"]);
        items["globex"].GetProperty("cost").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        (await op.SendAsync(HttpMethod.Get, "/api/v1/admin/usage?by=app")).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (listed, workspaces) = await op.SendAsync(HttpMethod.Get, "/api/v1/admin/workspaces");
        listed.StatusCode.Should().Be(HttpStatusCode.OK, workspaces.ToString());
        var acme = workspaces.GetProperty("items").EnumerateArray().Single(w => w.GetProperty("slug").GetString() == "acme");
        acme.GetProperty("usage").GetProperty("calls").GetInt64().Should().Be(1);
        acme.GetProperty("usage").GetProperty("cost").GetString().Should().Be("0.0025");
    }

    private static async Task<string> EmailAsync(ServerRig rig, Guid user)
    {
        await using var connection = new Npgsql.NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand("SELECT email::text FROM prism_studio.users WHERE id = @u", connection);
        command.Parameters.AddWithValue("u", user);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }
}
