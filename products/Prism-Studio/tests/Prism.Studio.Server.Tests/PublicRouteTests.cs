using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Apps;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Following;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.TestSupport;
using StudioApp = Prism.Studio.Apps.Domain.App;

namespace Prism.Studio.Server.Tests;

/// <summary>What the public routes' tests share: a chat app open by link, an embed token for it, and a visitor who keeps their cookie.</summary>
internal static class PublicRig
{
    public const string Shop = "https://shop.example";

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<StudioApp> ChatAppAsync(ServerRig rig, string slug, string agent, AppAccess access = AppAccess.Link, object? settings = null)
    {
        var app = StudioApp.Create(Guid.CreateVersion7(), ServerRig.Acme, Guid.CreateVersion7(), Guid.CreateVersion7(), DesignKind.Agent, slug, slug, AppKind.Chat,
            Guid.CreateVersion7(), DateTimeOffset.UtcNow).Value;
        app.SetAccess(access, DateTimeOffset.UtcNow);
        if (settings is not null)
        {
            app.Configure(JsonSerializer.SerializeToElement(settings), DateTimeOffset.UtcNow);
        }

        app.PublishEntry(new AppEntry(ArtefactKind.Agent, agent, "v1"), DateTimeOffset.UtcNow);
        await rig.App.Services.GetRequiredService<IAppStore>().AddAsync(app, Ct);
        return app;
    }

    public static async Task<string> TokenAsync(ServerRig rig, Guid app, params string[] origins)
    {
        var (made, body) = await rig.SendAsync(HttpMethod.Post, "embed-tokens", ServerRig.Builder, new { app, name = "shop", origins = origins.Length == 0 ? [Shop] : origins });
        made.StatusCode.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("value").GetString()!;
    }

    public static async Task FollowAsync(ServerRig rig, StudioApp app, string run, Guid session)
    {
        var services = rig.App.Services;
        var follower = new RunFollower(services.GetRequiredService<IAppStore>(), services.GetRequiredService<RunComponents>(), services.GetRequiredService<RunTurnWriter>());
        await follower.FollowAsync(new FollowedRun(ServerRig.Acme, new RunId(run), app.Id, session), Ct);
    }

    public static List<(string Type, JsonElement Data)> Events(string stream) =>
        [.. stream.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(frame => frame.Split('\n'))
            .Where(lines => lines.Any(l => l.StartsWith("event: ", StringComparison.Ordinal)))
            .Select(lines => (lines.First(l => l.StartsWith("event: ", StringComparison.Ordinal))[7..], JsonElement.Parse(lines.First(l => l.StartsWith("data: ", StringComparison.Ordinal))[6..])))];
}

/// <summary>A visitor of one embed token, from a page of one origin, keeping the cookie the public routes set.</summary>
internal sealed class Visitor(ServerRig rig, string token, string? origin = PublicRig.Shop)
{
    public string? Cookie { get; set; }

    public string Token { get; } = token;

    public HttpRequestMessage Request(HttpMethod method, string rest, object? body = null, string? accept = null)
    {
        var request = new HttpRequestMessage(method, $"/api/v1/public/apps/{Token}{rest}");
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        if (Cookie is not null)
        {
            request.Headers.Add("Cookie", $"prism-visitor={Cookie}");
        }

        if (accept is not null)
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }

    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
    {
        var response = await rig.Client.SendAsync(request, PublicRig.Ct);
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.FirstOrDefault(c => c.StartsWith("prism-visitor=", StringComparison.Ordinal)) is { } set)
        {
            Cookie = set["prism-visitor=".Length..].Split(';')[0];
        }

        return response;
    }

    public async Task<(HttpResponseMessage Response, JsonElement Body)> SendAsync(HttpMethod method, string rest, object? body = null)
    {
        var response = await SendAsync(Request(method, rest, body));
        var text = await response.Content.ReadAsStringAsync(PublicRig.Ct);
        return (response, text.Length > 0 && text[0] is '{' or '[' ? JsonElement.Parse(text) : default);
    }

    /// <summary>A turn, streamed: its events.</summary>
    public async Task<List<(string Type, JsonElement Data)>> TurnAsync(string text, Guid? session = null, object[]? attachments = null)
    {
        var response = await SendAsync(Request(HttpMethod.Post, "/messages", new { text, session, attachments }, "text/event-stream"));
        var stream = await response.Content.ReadAsStringAsync(PublicRig.Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, stream);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        return PublicRig.Events(stream);
    }
}

/// <summary>T9.2: the public routes of shared and embedded apps (design 08, section 2.4; L07, sections 2 and 8): a visitor opens the app an embed
/// token names, and a run is started, streamed and answered through the public routes; a turn accepted as JSON is followed through the public
/// route of its events, with an attachment; a visitor's sessions are theirs alone; the app's limits count each visitor apart; and the launcher
/// script is served with its integrity hash.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class PublicRouteTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_run_is_started_streamed_and_answered_through_the_public_routes()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var app = await PublicRig.ChatAppAsync(rig, "shop-chat", "support--triage",
            settings: new { greeting = "Hello from the shop.", suggestedPrompts = new[] { "Where is my order?" }, theme = new { brand = "#0f6cbd", page = "red;}" } });
        var visitor = new Visitor(rig, await PublicRig.TokenAsync(rig, app.Id));

        var (opened, described) = await visitor.SendAsync(HttpMethod.Get, string.Empty);

        opened.StatusCode.Should().Be(HttpStatusCode.OK, described.ToString());
        (described.GetProperty("name").GetString(), described.GetProperty("greeting").GetString()).Should().Be(("shop-chat", "Hello from the shop."));
        described.GetProperty("theme").EnumerateObject().Select(p => (p.Name, p.Value.GetString())).Should().Equal([("brand", "#0f6cbd")], "only a colour of a known slot reaches the page");
        described.GetRawText().Should().NotContain(ServerRig.Acme.Value).And.NotContain(app.Id.ToString(), "nothing of the workspace beyond the app");
        var cookie = opened.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("prism-visitor=", StringComparison.Ordinal)).ToLowerInvariant();
        cookie.Should().Contain("httponly").And.Contain("secure").And.Contain("samesite=none").And.Contain("partitioned")
            .And.Contain($"path=/api/v1/public/apps/{visitor.Token.ToLowerInvariant()}");
        opened.Headers.GetValues("Access-Control-Allow-Origin").Single().Should().Be(PublicRig.Shop);
        opened.Headers.GetValues("Access-Control-Allow-Credentials").Single().Should().Be("true");

        var asked = await visitor.TurnAsync("Where is my order?");
        asked[0].Type.Should().Be("run.started");
        var run = asked[0].Data.GetProperty("runId").GetString()!;
        var session = asked[0].Data.GetProperty("sessionId").GetGuid();
        asked.Select(e => e.Type).Should().Contain("input.requested");
        await PublicRig.FollowAsync(rig, app, run, session);

        var answered = await visitor.TurnAsync("A-1009", session);
        answered[0].Type.Should().Be("input.received");
        answered.Select(e => e.Type).Should().Contain("message.completed").And.EndWith("run.completed");
        await PublicRig.FollowAsync(rig, app, run, session);

        var (_, sessions) = await visitor.SendAsync(HttpMethod.Get, "/sessions");
        sessions.GetProperty("items").EnumerateArray().Select(s => s.GetProperty("id").GetGuid()).Should().Equal(session);
        var (_, transcript) = await visitor.SendAsync(HttpMethod.Get, $"/sessions/{session}/messages");
        var messages = transcript.GetProperty("items").EnumerateArray().ToList();
        messages.Select(m => m.GetProperty("role").GetString()).Should().Equal("user", "notice", "user", "assistant");
        messages[^1].GetProperty("text").GetString().Should().Be("Found it.");

        var (rated, rating) = await visitor.SendAsync(HttpMethod.Post, $"/sessions/{session}/feedback", new { messageId = messages[^1].GetProperty("id").GetGuid(), rating = "up" });
        rated.StatusCode.Should().Be(HttpStatusCode.Created, rating.ToString());
        (await visitor.SendAsync(HttpMethod.Post, $"/sessions/{session}:cancel")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var stored = await rig.App.Services.GetRequiredService<ISessionStore>().GetAsync(ServerRig.Acme, session, Ct);
        stored!.Party.Should().BeOfType<SessionParty.Visitor>().Which.Id.Should().StartWith("visitor:" + visitor.Token[4..16] + ":", "the visitor of this token");
    }

    [Fact]
    public async Task A_turn_accepted_as_json_is_followed_through_the_public_route_of_its_events_with_an_attachment()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var app = await PublicRig.ChatAppAsync(rig, "shop-chat", "support--plain");
        var visitor = new Visitor(rig, await PublicRig.TokenAsync(rig, app.Id));

        var upload = visitor.Request(HttpMethod.Post, "/attachments");
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes("Order A-7"));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(file, "file", "order.txt");
        upload.Content = form;
        var uploaded = await visitor.SendAsync(upload);
        var attachment = JsonElement.Parse(await uploaded.Content.ReadAsStringAsync(Ct));
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, attachment.ToString());
        visitor.Cookie.Should().NotBeNull("an upload makes the visitor whose turn it is for");

        var turn = await visitor.SendAsync(visitor.Request(HttpMethod.Post, "/messages",
            new { text = "Where is it?", attachments = new[] { new { blob = attachment.GetProperty("blob").GetString(), name = "order.txt" } } }, "application/json"));
        var accepted = JsonElement.Parse(await turn.Content.ReadAsStringAsync(Ct));
        turn.StatusCode.Should().Be(HttpStatusCode.Accepted, accepted.ToString());
        var run = accepted.GetProperty("runId").GetString()!;
        var events = accepted.GetProperty("events").GetString()!;
        events.Should().Be($"/api/v1/public/apps/{visitor.Token}/runs/{run}/events");

        var followed = await visitor.SendAsync(visitor.Request(HttpMethod.Get, events[$"/api/v1/public/apps/{visitor.Token}".Length..]));
        var stream = PublicRig.Events(await followed.Content.ReadAsStringAsync(Ct));
        followed.StatusCode.Should().Be(HttpStatusCode.OK);
        stream.Select(e => e.Type).Should().StartWith("run.started").And.Contain("message.completed").And.EndWith("run.completed");
        rig.Agents.StartOf(ServerRig.Acme, new RunId(run))!.Input.SelectMany(m => m.Contents).OfType<Microsoft.Extensions.AI.DataContent>()
            .Should().ContainSingle("the visitor's file reaches the run").Which.Name.Should().Be("order.txt");
    }

    [Fact]
    public async Task A_visitors_sessions_are_theirs_alone()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var app = await PublicRig.ChatAppAsync(rig, "shop-chat", "support--triage");
        var token = await PublicRig.TokenAsync(rig, app.Id);
        var first = new Visitor(rig, token);
        var second = new Visitor(rig, token);
        var started = await first.TurnAsync("Where is my order?");
        var run = started[0].Data.GetProperty("runId").GetString()!;
        var session = started[0].Data.GetProperty("sessionId").GetGuid();
        await PublicRig.FollowAsync(rig, app, run, session);

        await second.SendAsync(HttpMethod.Get, string.Empty);
        second.Cookie.Should().NotBe(first.Cookie);
        (await second.SendAsync(HttpMethod.Get, "/sessions")).Body.GetProperty("items").GetArrayLength().Should().Be(0);
        (await second.SendAsync(HttpMethod.Get, $"/sessions/{session}/messages")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await second.SendAsync(HttpMethod.Post, "/messages", new { text = "A-1009", session })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await second.SendAsync(HttpMethod.Post, $"/sessions/{session}:cancel")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await second.SendAsync(HttpMethod.Post, $"/sessions/{session}/feedback", new { messageId = Guid.NewGuid(), rating = "up" })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await second.SendAsync(HttpMethod.Get, $"/runs/{run}/events")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var anonymous = new Visitor(rig, token);
        (await anonymous.SendAsync(HttpMethod.Get, "/sessions")).Body.GetProperty("items").GetArrayLength().Should().Be(0, "without a cookie there is no visitor");
        anonymous.Cookie.Should().BeNull("reading makes no visitor");
        (await anonymous.SendAsync(HttpMethod.Get, $"/sessions/{session}/messages")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await first.SendAsync(HttpMethod.Get, "/sessions")).Body.GetProperty("items").EnumerateArray().Select(s => s.GetProperty("id").GetGuid()).Should().Equal(session);
        (await first.SendAsync(HttpMethod.Get, $"/sessions/{session}/messages")).Response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_apps_limits_count_each_visitor_apart()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var app = await PublicRig.ChatAppAsync(rig, "shop-chat", "support--plain");
        var token = await PublicRig.TokenAsync(rig, app.Id);
        var busy = new Visitor(rig, token);
        await busy.SendAsync(HttpMethod.Get, string.Empty);

        HttpResponseMessage last = null!;
        for (var i = 0; i < Infrastructure.Limits.RateLimit.AppCaller.Count; i++)
        {
            last = (await busy.SendAsync(HttpMethod.Get, "/sessions")).Response;
        }

        last.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        last.Headers.RetryAfter.Should().NotBeNull();
        (await new Visitor(rig, token).SendAsync(HttpMethod.Get, string.Empty)).Response.StatusCode.Should().Be(HttpStatusCode.OK, "another visitor of the same token has a limit of their own");
    }

    [Fact]
    public async Task The_launcher_is_served_with_its_integrity_hash()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);

        var script = await rig.Client.GetAsync(new Uri("/api/v1/public/launcher.js", UriKind.Relative), Ct);
        var bytes = await script.Content.ReadAsByteArrayAsync(Ct);
        var (described, launcher) = await rig.SendAsync(HttpMethod.Get, "/api/v1/public/launcher", key: null);

        script.StatusCode.Should().Be(HttpStatusCode.OK);
        script.Content.Headers.ContentType!.MediaType.Should().Be("text/javascript");
        var integrity = "sha384-" + Convert.ToBase64String(SHA384.HashData(bytes));
        script.Headers.GetValues("X-Integrity").Single().Should().Be(integrity);
        script.Headers.GetValues("Access-Control-Allow-Origin").Single().Should().Be("*", "a site loads it with crossorigin=anonymous for its integrity check");
        Encoding.UTF8.GetString(bytes).Should().Contain("/embed.html?token=").And.NotContain("innerHTML");
        described.StatusCode.Should().Be(HttpStatusCode.OK);
        (launcher.GetProperty("src").GetString(), launcher.GetProperty("integrity").GetString()).Should().Be(("/api/v1/public/launcher.js", integrity));
    }
}
