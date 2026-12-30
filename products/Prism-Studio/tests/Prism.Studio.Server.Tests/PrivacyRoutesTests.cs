using System.Net;
using Prism.Studio.TestSupport;
using static Prism.Studio.Server.Tests.WorkspaceRoutesTests;

namespace Prism.Studio.Server.Tests;

/// <summary>T11.6: people's requests over the API: asked by an administrator, and listed for whoever may ask one, the newest first, a page at a
/// time, each with its kind, its subject, its state, who asked and when.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class PrivacyRoutesTests(PostgreSqlFixture postgres)
{
    private const string Requests = "/api/v1/workspaces/acme/privacy/requests";

    [Fact]
    public async Task The_requests_of_a_workspace_are_listed_newest_first_for_an_administrator_and_refused_to_others()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (admin, adminId) = await SignUpAsync(rig, "Ada");
        var (bea, beaId) = await SignUpAsync(rig, "Bea");
        await MemberAsync(rig, adminId, "admin");
        await MemberAsync(rig, beaId, "builder");

        (await admin.SendAsync(HttpMethod.Get, Requests)).Body.GetProperty("items").GetArrayLength().Should().Be(0);
        var ids = new List<string>();
        foreach (var (subject, kind) in new[] { ($"user:{beaId:D}", "export"), ("visitor-7", "delete"), ($"user:{beaId:D}", "delete") })
        {
            var (asked, request) = await admin.SendAsync(HttpMethod.Post, Requests, new { subject, kind });
            asked.StatusCode.Should().Be(HttpStatusCode.Accepted, request.ToString());
            request.GetProperty("requestedBy").GetString().Should().Be($"user:{adminId:D}");
            ids.Add(request.GetProperty("id").GetString()!);
        }

        var (listed, page) = await admin.SendAsync(HttpMethod.Get, $"{Requests}?limit=2");
        listed.StatusCode.Should().Be(HttpStatusCode.OK, page.ToString());
        page.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("id").GetString()).Should().Equal(ids[2], ids[1]);
        var first = page.GetProperty("items")[0];
        (first.GetProperty("kind").GetString(), first.GetProperty("subject").GetString(), first.GetProperty("state").GetString(), first.GetProperty("requestedBy").GetString())
            .Should().Be(("delete", $"user:{beaId:D}", "queued", $"user:{adminId:D}"));
        first.TryGetProperty("createdAt", out _).Should().BeTrue();
        var (_, next) = await admin.SendAsync(HttpMethod.Get, $"{Requests}?limit=2&cursor={page.GetProperty("nextCursor").GetString()}");
        next.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("id").GetString()).Should().Equal(ids[0]);
        next.TryGetProperty("nextCursor", out _).Should().BeFalse();
        (await admin.SendAsync(HttpMethod.Get, $"{Requests}?subject=visitor-7")).Body.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("id").GetString()).Should().Equal(ids[1]);

        (await admin.SendAsync(HttpMethod.Get, $"{Requests}?cursor=nonsense")).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await bea.SendAsync(HttpMethod.Get, Requests)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "only who may ask a request reads them");
    }
}
