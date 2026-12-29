using System.Net;
using System.Net.Http.Headers;
using Prism.Studio.Apps;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T9.2: what an embed token opens (L07, section 8; L08, sections 1.2 and 2; design 07: "a stolen embed token opens one app, from listed
/// origins, at a rate limit, as a visitor"). A token opens its one app and no other, no session of another visitor and no route of the workspace;
/// a request from an origin not on the token's list is refused, and answered as an unknown, revoked or malformed token is.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Security")]
public sealed class EmbedIsolationTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_token_opens_its_one_app_and_no_other()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var shop = await PublicRig.ChatAppAsync(rig, "shop-chat", "support--plain");
        var members = await PublicRig.ChatAppAsync(rig, "staff-chat", "support--plain", AppAccess.Members);
        var visitor = new Visitor(rig, await PublicRig.TokenAsync(rig, shop.Id));

        (await visitor.SendAsync(HttpMethod.Get, string.Empty)).Body.GetProperty("name").GetString().Should().Be("shop-chat");
        var memberTurn = rig.Request(HttpMethod.Post, "apps/staff-chat/sessions/new/messages", body: new { text = "Hi" });
        memberTurn.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var staffSession = System.Text.Json.JsonElement.Parse(await (await rig.Client.SendAsync(memberTurn, Ct)).Content.ReadAsStringAsync(Ct)).GetProperty("sessionId").GetGuid();
        (await visitor.SendAsync(HttpMethod.Get, $"/sessions/{staffSession}/messages")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, "a member's session of another app");
        (await visitor.SendAsync(HttpMethod.Post, "/messages", new { text = "Hi", session = staffSession })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var closed = new Visitor(rig, await PublicRig.TokenAsync(rig, members.Id));
        var (refused, problem) = await closed.SendAsync(HttpMethod.Get, string.Empty);
        (refused.StatusCode, problem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.Forbidden, "studio.auth.forbidden"), "an app open to members is not open by link");
        (await closed.SendAsync(HttpMethod.Post, "/messages", new { text = "Hi" })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var api = await rig.AppIdAsync("plain");
        var notChat = new Visitor(rig, await PublicRig.TokenAsync(rig, api));
        (await notChat.SendAsync(HttpMethod.Get, string.Empty)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, "the public routes serve a chat app");
    }

    [Fact]
    public async Task A_token_opens_no_route_of_the_workspace()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var shop = await PublicRig.ChatAppAsync(rig, "shop-chat", "support--plain");
        var token = await PublicRig.TokenAsync(rig, shop.Id);
        var run = await rig.LinkedRunAsync();

        foreach (var (method, path) in new[]
        {
            (HttpMethod.Post, "apps/shop-chat/runs"), (HttpMethod.Post, "apps/shop-chat/sessions/new/messages"), (HttpMethod.Get, "apps/shop-chat/sessions"),
            (HttpMethod.Get, "apps"), (HttpMethod.Get, $"runs/{run}"), (HttpMethod.Get, $"runs/{run}/events"), (HttpMethod.Put, "policy"), (HttpMethod.Get, "inbox"),
        })
        {
            var request = rig.Request(method, path, token, method == HttpMethod.Get ? null : new { input = new { text = "x" }, text = "x" });
            request.Headers.Add("Origin", PublicRig.Shop);
            var response = await rig.Client.SendAsync(request, Ct);
            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, $"{method} {path} is a route of the workspace");
        }
    }

    [Fact]
    public async Task A_request_from_an_origin_not_on_the_list_is_refused_as_an_invalid_token_is()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var shop = await PublicRig.ChatAppAsync(rig, "shop-chat", "support--plain");
        var token = await PublicRig.TokenAsync(rig, shop.Id, PublicRig.Shop, "https://www.shop.example:8443");

        var (evil, evilBody) = await new Visitor(rig, token, "https://evil.example").SendAsync(HttpMethod.Get, string.Empty);
        var (unknown, unknownBody) = await new Visitor(rig, "pet_" + new string('a', 12) + "_" + new string('b', 43)).SendAsync(HttpMethod.Get, string.Empty);
        var (malformed, _) = await new Visitor(rig, "not-a-token").SendAsync(HttpMethod.Get, string.Empty);
        var (bare, _) = await new Visitor(rig, token, origin: null).SendAsync(HttpMethod.Get, string.Empty);
        var (evilTurn, _) = await new Visitor(rig, token, "https://evil.example").SendAsync(HttpMethod.Post, "/messages", new { text = "Hi" });

        evil.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        evil.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
        evilTurn.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (unknown.StatusCode, malformed.StatusCode).Should().Be((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized));
        evilBody.GetProperty("code").GetString().Should().Be(unknownBody.GetProperty("code").GetString(), "a wrong origin and an unknown token are answered alike");
        evilBody.GetProperty("detail").GetString().Should().Be(unknownBody.GetProperty("detail").GetString());
        bare.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a request that says nowhere where it comes from is refused");

        (await new Visitor(rig, token, "https://WWW.shop.example:8443").SendAsync(HttpMethod.Get, string.Empty)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await new Visitor(rig, token, "http://localhost").SendAsync(HttpMethod.Get, string.Empty)).Response.StatusCode.Should().Be(HttpStatusCode.OK,
            "Studio's own embedded page, which only the listed origins may frame");
        var own = new Visitor(rig, token, origin: null).Request(HttpMethod.Get, string.Empty);
        own.Headers.Add("Sec-Fetch-Site", "same-origin");
        (await rig.Client.SendAsync(own, Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "a browser sends no Origin with a GET of the page's own origin");

        var preflight = new Visitor(rig, token).Request(HttpMethod.Options, "/messages");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        var allowed = await rig.Client.SendAsync(preflight, Ct);
        allowed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        allowed.Headers.GetValues("Access-Control-Allow-Origin").Single().Should().Be(PublicRig.Shop);
        var evilPreflight = new Visitor(rig, token, "https://evil.example").Request(HttpMethod.Options, "/messages");
        evilPreflight.Headers.Add("Access-Control-Request-Method", "POST");
        (await rig.Client.SendAsync(evilPreflight, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var (_, listed) = await rig.SendAsync(HttpMethod.Get, "embed-tokens", ServerRig.Builder);
        var id = listed.EnumerateArray().Single().GetProperty("id").GetString();
        (await rig.SendAsync(HttpMethod.Delete, $"embed-tokens/{id}", ServerRig.Builder)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await new Visitor(rig, token).SendAsync(HttpMethod.Get, string.Empty)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a revoked token opens nothing");
    }

    [Fact]
    public async Task A_cookie_of_another_token_or_a_forged_one_names_no_visitor()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var shop = await PublicRig.ChatAppAsync(rig, "shop-chat", "support--plain");
        var first = new Visitor(rig, await PublicRig.TokenAsync(rig, shop.Id));
        var started = await first.TurnAsync("Hello");
        var session = started[0].Data.GetProperty("sessionId").GetGuid();

        var other = new Visitor(rig, await PublicRig.TokenAsync(rig, shop.Id)) { Cookie = first.Cookie };
        (await other.SendAsync(HttpMethod.Get, "/sessions")).Body.GetProperty("items").GetArrayLength().Should().Be(0, "a visitor is a visitor of the token that made them");
        (await other.SendAsync(HttpMethod.Get, $"/sessions/{session}/messages")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var forged = new Visitor(rig, first.Token) { Cookie = first.Token[4..16] + ":AAAAAAAAAAAAAAAAAAAAAA" };
        (await forged.SendAsync(HttpMethod.Get, "/sessions")).Body.GetProperty("items").GetArrayLength().Should().Be(0, "only Studio makes a visitor's cookie");
        (await forged.SendAsync(HttpMethod.Get, $"/sessions/{session}/messages")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
