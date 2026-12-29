using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Prism.Studio.Apps;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Following;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Apps.Triggers;
using Prism.Studio.Artefacts;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.TestSupport;
using StudioApp = Prism.Studio.Apps.Domain.App;

namespace Prism.Studio.Server.Tests;

/// <summary>What the trigger route tests share: an app of a kind, a webhook made through its route, and a call of it.</summary>
internal static class Hooks
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<StudioApp> AppAsync(ServerRig rig, string slug, AppKind kind, string agent = "support--plain", DesignKind design = DesignKind.Agent,
        ArtefactKind entry = ArtefactKind.Agent)
    {
        var app = StudioApp.Create(Guid.CreateVersion7(), ServerRig.Acme, Guid.CreateVersion7(), Guid.CreateVersion7(), design, slug, slug, kind, Guid.CreateVersion7(),
            DateTimeOffset.UtcNow).Value;
        app.PublishEntry(new AppEntry(entry, agent, "v1"), DateTimeOffset.UtcNow);
        await rig.App.Services.GetRequiredService<IAppStore>().AddAsync(app, Ct);
        return app;
    }

    /// <summary>Makes a webhook app and its webhook; its whole address and its secret.</summary>
    public static async Task<(string Url, string? Secret)> WebhookAsync(ServerRig rig, string slug, object settings, string agent = "support--plain")
    {
        await AppAsync(rig, slug, AppKind.Webhook, agent);
        var (response, body) = await rig.SendAsync(HttpMethod.Put, $"apps/{slug}/webhook", ServerRig.Admin, settings);
        response.StatusCode.Should().Be(HttpStatusCode.Created, body.ToString());
        return (body.GetProperty("url").GetString()!, body.TryGetProperty("secret", out var secret) ? secret.GetString() : null);
    }

    public static async Task<(HttpResponseMessage Response, JsonElement Body)> CallAsync(ServerRig rig, string url, string body = """{"order":"A-7"}""",
        Action<HttpRequestMessage>? prove = null, HttpMethod? method = null)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        prove?.Invoke(request);
        var response = await rig.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response, text.Length > 0 && text[0] == '{' ? JsonElement.Parse(text) : default);
    }

    public static string Hmac(string secret, long timestamp, string body) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp.ToString(CultureInfo.InvariantCulture)}.{body}")));

    public static Action<HttpRequestMessage> Signed(string secret, string body = """{"order":"A-7"}""", long? at = null) => request =>
    {
        var t = at ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        request.Headers.TryAddWithoutValidation("X-Prism-Signature", $"t={t},v1={Hmac(secret, t, body)}");
    };

    public static string Jwt(string secret, object claims)
    {
        static string Part(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var head = Part(JsonSerializer.SerializeToUtf8Bytes(new { alg = "HS256", typ = "JWT" }));
        var body = Part(JsonSerializer.SerializeToUtf8Bytes(claims));
        return $"{head}.{body}.{Part(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.ASCII.GetBytes(head + "." + body)))}";
    }

    public static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;
}

/// <summary>T9.4, security: a webhook's call (L07, section 7.2). Each kind of security passes its own proof and refuses another with 401; a replayed
/// signature is 409, and so is a stale one; an unknown token and a wrong token answer alike; a rotated secret is accepted during its overlap and not
/// after; the method, the source address and the body's size are checked; every call is in the log. Adapted from the moved webhook tests.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Security")]
public sealed class WebhookSecurityTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task Each_kind_passes_its_own_proof_and_refuses_another()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);

        var (tokenUrl, token) = await Hooks.WebhookAsync(rig, "by-token", new { security = "token" });
        (await Hooks.CallAsync(rig, tokenUrl, prove: r => r.Headers.Add("X-Prism-Token", token))).Response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var (Response, Body) = await Hooks.CallAsync(rig, tokenUrl, prove: r => r.Headers.Add("X-Prism-Token", "not-it"));
        (Response.StatusCode, Hooks.Code(Body)).Should().Be((HttpStatusCode.Unauthorized, "studio.webhook.signature"));

        var (basicUrl, password) = await Hooks.WebhookAsync(rig, "by-basic", new { security = "basic", username = "erp" });
        AuthenticationHeaderValue Basic(string user, string pass) => new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{pass}")));
        (await Hooks.CallAsync(rig, basicUrl, prove: r => r.Headers.Authorization = Basic("erp", password!))).Response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await Hooks.CallAsync(rig, basicUrl, prove: r => r.Headers.Authorization = Basic("other", password!))).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var (hmacUrl, key) = await Hooks.WebhookAsync(rig, "by-hmac", new { security = "hmac", replayWindowSeconds = 300 });
        var at = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signed = await Hooks.CallAsync(rig, hmacUrl, prove: Hooks.Signed(key!, at: at));
        signed.Response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        signed.Body.GetProperty("run").GetString().Should().StartWith("run_");
        var wrongSignature = await Hooks.CallAsync(rig, hmacUrl, prove: Hooks.Signed("another-key", at: at));
        (wrongSignature.Response.StatusCode, Hooks.Code(wrongSignature.Body)).Should().Be((HttpStatusCode.Unauthorized, "studio.webhook.signature"));
        var tampered = await Hooks.CallAsync(rig, hmacUrl, body: """{"order":"B-9"}""", prove: Hooks.Signed(key!, at: at));
        tampered.Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the signature is over the body");
        var replayed = await Hooks.CallAsync(rig, hmacUrl, prove: Hooks.Signed(key!, at: at));
        (replayed.Response.StatusCode, Hooks.Code(replayed.Body)).Should().Be((HttpStatusCode.Conflict, "studio.webhook.replay"));
        var stale = await Hooks.CallAsync(rig, hmacUrl, prove: Hooks.Signed(key!, at: at - 600));
        (stale.Response.StatusCode, Hooks.Code(stale.Body)).Should().Be((HttpStatusCode.Conflict, "studio.webhook.replay"), "a signed time outside the window is refused");

        var (jwtUrl, jwtKey) = await Hooks.WebhookAsync(rig, "by-jwt", new { security = "jwt", issuer = "erp.example", audience = "prism-studio" });
        var exp = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();
        var good = Hooks.Jwt(jwtKey!, new { iss = "erp.example", aud = "prism-studio", exp });
        (await Hooks.CallAsync(rig, jwtUrl, prove: r => r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", good))).Response.StatusCode
            .Should().Be(HttpStatusCode.Accepted);
        (await Hooks.CallAsync(rig, jwtUrl, prove: r => r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", good))).Response.StatusCode
            .Should().Be(HttpStatusCode.Conflict, "a token is taken once");
        var otherAudience = Hooks.Jwt(jwtKey!, new { iss = "erp.example", aud = "elsewhere", exp });
        (await Hooks.CallAsync(rig, jwtUrl, prove: r => r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", otherAudience))).Response.StatusCode
            .Should().Be(HttpStatusCode.Unauthorized);
        var expired = Hooks.Jwt(jwtKey!, new { iss = "erp.example", aud = "prism-studio", exp = DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds() });
        (await Hooks.CallAsync(rig, jwtUrl, prove: r => r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", expired))).Response.StatusCode
            .Should().Be(HttpStatusCode.Unauthorized);

        // The kind none takes calls only from the addresses it names; the test server's calls come from 203.0.113.10.
        (await rig.SendAsync(HttpMethod.Put, "apps/by-token/webhook", ServerRig.Admin, new { security = "none" })).Response.StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "the kind is fixed when the webhook is made");
        await Hooks.AppAsync(rig, "open-none", AppKind.Webhook);
        (await rig.SendAsync(HttpMethod.Put, "apps/open-none/webhook", ServerRig.Admin, new { security = "none" })).Response.StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "a webhook without proof must name its addresses");
        var (noneUrl, noSecret) = await Hooks.WebhookAsync(rig, "by-address", new { security = "none", allowedAddresses = new[] { "203.0.113.0/24" } });
        noSecret.Should().BeNull();
        (await Hooks.CallAsync(rig, noneUrl)).Response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await rig.SendAsync(HttpMethod.Put, "apps/by-address/webhook", ServerRig.Admin, new { allowedAddresses = new[] { "198.51.100.0/24" } })).Response.StatusCode
            .Should().Be(HttpStatusCode.OK);
        (await Hooks.CallAsync(rig, noneUrl)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Each signed call that started a run did so as the app, with the trigger webhook.
        var run = signed.Body.GetProperty("run").GetString()!;
        var link = (await rig.App.Services.GetRequiredService<IRunLinkStore>().GetAsync(ServerRig.Acme, new RunId(run), Hooks.Ct))!;
        (link.Trigger, link.StartedByKind).Should().Be((RunTrigger.Webhook, "app"));
        rig.Agents.StartOf(ServerRig.Acme, link.Run)!.Detached.Should().BeTrue("a webhook that does not wait starts a detached run");
    }

    [Fact]
    public async Task An_unknown_token_and_a_wrong_token_answer_alike()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (url, key) = await Hooks.WebhookAsync(rig, "orders", new { security = "hmac" });
        var token = url[WebhookService.HookPath.Length..];

        var unknown = await Hooks.CallAsync(rig, WebhookService.HookPath + "zzzzzzzzzzzz" + token[12..], prove: Hooks.Signed(key!));
        var wrong = await Hooks.CallAsync(rig, WebhookService.HookPath + token[..12] + new string('x', token.Length - 12), prove: Hooks.Signed(key!));
        var tooShort = await Hooks.CallAsync(rig, WebhookService.HookPath + "abc", prove: Hooks.Signed(key!));

        foreach (var (response, body) in new[] { unknown, wrong, tooShort })
        {
            (response.StatusCode, Hooks.Code(body), body.GetProperty("detail").GetString()).Should().Be((HttpStatusCode.NotFound, "studio.not_found", "There is no such webhook."));
        }

        (await rig.SendAsync(HttpMethod.Get, "apps/orders/webhook/calls", ServerRig.Admin)).Body.GetProperty("items").GetArrayLength()
            .Should().Be(0, "a call that found no webhook is not this webhook's");

        (await rig.SendAsync(HttpMethod.Put, "apps/orders/webhook", ServerRig.Admin, new { enabled = false })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var (Response, Body) = await Hooks.CallAsync(rig, url, prove: Hooks.Signed(key!));
        (Response.StatusCode, Hooks.Code(Body)).Should().Be((HttpStatusCode.NotFound, "studio.not_found"), "a disabled webhook answers as an unknown one");
    }

    [Fact]
    public async Task A_rotated_secret_is_accepted_during_its_overlap_and_not_after()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (url, first) = await Hooks.WebhookAsync(rig, "orders", new { security = "hmac" });

        var (rotated, body) = await rig.SendAsync(HttpMethod.Post, "apps/orders/webhook:rotate", ServerRig.Admin, new { overlapSeconds = 3600 });
        rotated.StatusCode.Should().Be(HttpStatusCode.OK);
        var second = body.GetProperty("secret").GetString()!;
        second.Should().NotBe(first);
        body.GetProperty("webhook").GetProperty("previousSecretExpiresAt").GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow.AddHours(1), TimeSpan.FromMinutes(1));

        (await Hooks.CallAsync(rig, url, body: """{"n":1}""", prove: Hooks.Signed(first!, """{"n":1}"""))).Response.StatusCode
            .Should().Be(HttpStatusCode.Accepted, "the secret before the rotation is accepted during the overlap");
        (await Hooks.CallAsync(rig, url, body: """{"n":2}""", prove: Hooks.Signed(second, """{"n":2}"""))).Response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await Hooks.CallAsync(rig, url, body: """{"n":3}""", prove: r =>
        {
            var t = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            r.Headers.TryAddWithoutValidation("X-Prism-Signature", $"t={t},v1={Hooks.Hmac("stale-key", t, """{"n":3}""")},v1={Hooks.Hmac(second, t, """{"n":3}""")}");
        })).Response.StatusCode.Should().Be(HttpStatusCode.Accepted, "several v1 values are taken, for a sender that signs with both secrets");

        var third = (await rig.SendAsync(HttpMethod.Post, "apps/orders/webhook:rotate", ServerRig.Admin, new { overlapSeconds = 0 })).Body.GetProperty("secret").GetString()!;
        (await Hooks.CallAsync(rig, url, body: """{"n":4}""", prove: Hooks.Signed(second, """{"n":4}"""))).Response.StatusCode
            .Should().Be(HttpStatusCode.Unauthorized, "without an overlap the secret before is refused at once");
        (await Hooks.CallAsync(rig, url, body: """{"n":5}""", prove: Hooks.Signed(first!, """{"n":5}"""))).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Hooks.CallAsync(rig, url, body: """{"n":6}""", prove: Hooks.Signed(third, """{"n":6}"""))).Response.StatusCode.Should().Be(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task The_method_the_body_s_size_and_the_log()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (url, key) = await Hooks.WebhookAsync(rig, "orders", new { security = "hmac" });

        var (Response, Body) = await Hooks.CallAsync(rig, url, method: HttpMethod.Get, prove: Hooks.Signed(key!));
        ((int)Response.StatusCode, Hooks.Code(Body)).Should().Be((405, "studio.webhook.method"));
        var large = new string('a', WebhookCalls.MaxBody + 10);
        ((int)(await Hooks.CallAsync(rig, url, body: large, prove: Hooks.Signed(key!, large))).Response.StatusCode).Should().Be(413);
        var text = await Hooks.CallAsync(rig, url, body: "Order A-7 has shipped.", prove: Hooks.Signed(key!, "Order A-7 has shipped."));
        text.Response.StatusCode.Should().Be(HttpStatusCode.Accepted, "a body that is not a JSON object is the run's message");
        (await Hooks.CallAsync(rig, url, prove: Hooks.Signed("wrong"))).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var calls = (await rig.SendAsync(HttpMethod.Get, "apps/orders/webhook/calls", ServerRig.Admin)).Body.GetProperty("items").EnumerateArray()
            .Select(c => (c.GetProperty("status").GetInt32(), c.GetProperty("outcome").GetString())).ToList();
        calls.Should().BeEquivalentTo([(401, "unauthorised"), (202, "accepted"), (413, "too_large"), (405, "refused")]);
        (await rig.SendAsync(HttpMethod.Get, "apps/orders/webhook/calls", ServerRig.Viewer)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            "the log is for whoever may edit the app");
        var view = (await rig.SendAsync(HttpMethod.Get, "apps/orders/webhook", ServerRig.Viewer)).Body;
        view.GetProperty("url").GetString().Should().EndWith("…").And.NotContain(url[(WebhookService.HookPath.Length + 12)..], "the token is shown once");
        rig.Logs.Should().NotContain(key!);
    }
}

/// <summary>T9.4: a webhook that answers with the run's result waits for it and answers 200, or 202 with the run when it takes longer than its
/// timeout.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class WebhookResultTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task Result_waits_and_answers_or_answers_202_after_the_timeout()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (url, key) = await Hooks.WebhookAsync(rig, "quick", new { security = "hmac", respond = "result" });

        var (Response, Body) = await Hooks.CallAsync(rig, url, prove: Hooks.Signed(key!));

        Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (Body.GetProperty("status").GetString(), Body.GetProperty("output").GetString()).Should().Be(("completed", "It shipped."));
        var run = new RunId(Body.GetProperty("run").GetString()!);
        rig.Agents.StartOf(ServerRig.Acme, run)!.Detached.Should().BeFalse("the webhook holds the run's stream while it waits");

        var (slowUrl, slowKey) = await Hooks.WebhookAsync(rig, "slow", new { security = "hmac", respond = "result", resultTimeoutSeconds = 1 }, agent: "support--triage");
        var waited = await Hooks.CallAsync(rig, slowUrl, prove: Hooks.Signed(slowKey!));
        waited.Response.StatusCode.Should().Be(HttpStatusCode.Accepted, "a run that asks a question does not end within the timeout");
        (waited.Body.GetProperty("status").GetString(), waited.Body.GetProperty("run").GetString()).Should().Match<(string?, string?)>(w => w.Item1 == "running" && w.Item2!.StartsWith("run_"));
    }
}

/// <summary>T9.4: the routes of schedules and an app's event: an expression, a zone and a policy checked with their fields; a schedule only for an app of
/// kind schedule; changes for whoever may edit the app; a topic only for an app of a flow; each change audited.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class TriggerRouteTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task Schedules_are_checked_made_changed_listed_and_deleted()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await Hooks.AppAsync(rig, "nightly", AppKind.Schedule);

        var (Response, Body) = await rig.SendAsync(HttpMethod.Post, "apps/nightly/schedules", ServerRig.Admin, new { cron = "every night", timeZone = "Nowhere/City", onMissed = "later" });
        Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        Body.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("field").GetString()).Should().BeEquivalentTo(["cron", "timeZone", "onMissed"]);
        (await rig.SendAsync(HttpMethod.Post, "apps/plain/schedules", ServerRig.Admin, new { cron = "0 9 * * *" })).Response.StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "only an app of kind schedule has schedules");
        (await rig.SendAsync(HttpMethod.Post, "apps/nightly/schedules", ServerRig.Viewer, new { cron = "0 9 * * *" })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (made, schedule) = await rig.SendAsync(HttpMethod.Post, "apps/nightly/schedules", ServerRig.Admin,
            new { cron = "0 9 * * 1-5", timeZone = "UTC", input = new { text = "The night's report.", fields = new { region = "eu" } } });
        made.StatusCode.Should().Be(HttpStatusCode.Created);
        schedule.GetProperty("nextDueAt").GetDateTimeOffset().Should().BeAfter(DateTimeOffset.UtcNow);
        (schedule.GetProperty("onMissed").GetString(), schedule.GetProperty("input").GetProperty("fields").GetProperty("region").GetString()).Should().Be(("run_once", "eu"));
        var id = schedule.GetProperty("id").GetString();

        var (changed, off) = await rig.SendAsync(HttpMethod.Patch, $"apps/nightly/schedules/{id}", ServerRig.Admin, new { enabled = false, onMissed = "skip" });
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        (off.GetProperty("enabled").GetBoolean(), off.TryGetProperty("nextDueAt", out _), off.GetProperty("cron").GetString()).Should().Be((false, false, "0 9 * * 1-5"));
        (await rig.SendAsync(HttpMethod.Get, "apps/nightly/schedules", ServerRig.Viewer)).Body.GetProperty("items").GetArrayLength().Should().Be(1);
        (await rig.SendAsync(HttpMethod.Delete, $"apps/nightly/schedules/{id}", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await rig.SendAsync(HttpMethod.Delete, $"apps/nightly/schedules/{id}", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var actions = await AuditActionsAsync(rig);
        actions.Should().Contain(["studio.schedule.created", "studio.schedule.changed", "studio.schedule.deleted"]);
    }

    [Fact]
    public async Task An_app_of_a_flow_names_a_topic_and_another_app_cannot()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await Hooks.AppAsync(rig, "on-order", AppKind.Api, "support--flow", DesignKind.Flow, ArtefactKind.Workflow);

        (await rig.SendAsync(HttpMethod.Put, "apps/plain/event", ServerRig.Admin, new { topic = "orders.placed" })).Response.StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "only an app of a flow starts on an event");
        (await rig.SendAsync(HttpMethod.Put, "apps/on-order/event", ServerRig.Admin, new { topic = "orders..placed" })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var (set, view) = await rig.SendAsync(HttpMethod.Put, "apps/on-order/event", ServerRig.Admin, new { topic = "orders.placed" });
        (set.StatusCode, view.GetProperty("topic").GetString()).Should().Be((HttpStatusCode.OK, "orders.placed"));
        (await rig.SendAsync(HttpMethod.Get, "apps/on-order/event", ServerRig.Viewer)).Body.GetProperty("topic").GetString().Should().Be("orders.placed");
        (await rig.SendAsync(HttpMethod.Put, "apps/on-order/event", ServerRig.Admin, new { topic = (string?)null })).Body.TryGetProperty("topic", out _).Should().BeFalse();
        (await AuditActionsAsync(rig)).Should().Contain("studio.app.event_changed");
    }

    [Fact]
    public async Task A_webhook_is_managed_by_whoever_may_edit_its_app_and_deleted_with_its_secrets()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await Hooks.AppAsync(rig, "orders", AppKind.Webhook);
        (await rig.SendAsync(HttpMethod.Put, "apps/orders/webhook", ServerRig.Viewer, new { security = "hmac" })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await rig.SendAsync(HttpMethod.Put, "apps/plain/webhook", ServerRig.Admin, new { security = "hmac" })).Response.StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "only an app of kind webhook has a webhook");
        var (made, body) = await rig.SendAsync(HttpMethod.Put, "apps/orders/webhook", ServerRig.Admin, new { security = "hmac", methods = new[] { "post", "put" } });
        made.StatusCode.Should().Be(HttpStatusCode.Created);
        body.GetProperty("webhook").GetProperty("methods").EnumerateArray().Select(m => m.GetString()).Should().Equal("POST", "PUT");
        var url = body.GetProperty("url").GetString()!;
        var key = body.GetProperty("secret").GetString()!;

        (await rig.SendAsync(HttpMethod.Put, "apps/orders/webhook", ServerRig.Admin, new { respond = "result", resultTimeoutSeconds = 0 })).Response.StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
        (await rig.SendAsync(HttpMethod.Delete, "apps/orders/webhook", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Hooks.CallAsync(rig, url, prove: Hooks.Signed(key))).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, "a deleted webhook's address answers as an unknown one");
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Hooks.Ct);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM prism_studio.secrets WHERE name LIKE 'webhook-%'", connection);
        ((long)(await count.ExecuteScalarAsync(Hooks.Ct))!).Should().Be(0, "its secrets went with it");
        (await AuditActionsAsync(rig)).Should().Contain(["studio.webhook.created", "studio.webhook.deleted"]);
    }

    public static async Task<List<string>> AuditActionsAsync(ServerRig rig)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Hooks.Ct);
        await using var read = new NpgsqlCommand("SELECT entry->>'action' FROM prism_studio.audit_outbox", connection);
        var actions = new List<string>();
        await using var reader = await read.ExecuteReaderAsync(Hooks.Ct);
        while (await reader.ReadAsync(Hooks.Ct))
        {
            actions.Add(reader.GetString(0));
        }

        return actions;
    }
}

/// <summary>A transport that answers each delivery with the next status of a script and keeps what it was sent.</summary>
public sealed class ScriptedTransport : IWebhookTransport
{
    private readonly Queue<int> _statuses = new();

    public List<(HttpRequestMessage Request, string Body)> Sent { get; } = [];

    public ScriptedTransport Answer(params int[] statuses)
    {
        foreach (var status in statuses)
        {
            _statuses.Enqueue(status);
        }

        return this;
    }

    public async Task<int> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Sent.Add((request, await request.Content!.ReadAsStringAsync(ct)));
        return _statuses.Count > 0 ? _statuses.Dequeue() : 200;
    }
}

/// <summary>T9.4: outbound webhooks of a workspace. An event a subscription takes is delivered signed with <c>X-Prism-Signature</c>, retried when the
/// answer is not 2xx, and every attempt is in the delivery log; a redelivered event is one delivery; during a rotation both secrets sign; a failed run
/// becomes <c>studio.run.failed</c>; only administrators manage them.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class OutboundWebhookTests(PostgreSqlFixture postgres)
{
    private static async Task WriteEventAsync(ServerRig rig, string type, object payload)
    {
        var source = rig.App.Services.GetRequiredService<StudioDataSource>();
        await using var tx = await source.BeginForAsync(ServerRig.Acme, Hooks.Ct);
        await rig.App.Services.GetRequiredService<OutboxWriter>().WriteAsync(tx, type, JsonSerializer.SerializeToElement(payload), null, Hooks.Ct);
        await tx.CommitAsync(Hooks.Ct);
    }

    private static Task<int> DispatchAsync(ServerRig rig) =>
        ActivatorUtilities.CreateInstance<OutboxDispatcher>(rig.App.Services).DispatchOnceAsync(Hooks.Ct);

    private static async Task DueNowAsync(ServerRig rig)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Hooks.Ct);
        await using var due = new NpgsqlCommand("UPDATE prism_studio.webhook_deliveries SET next_attempt_at = now() - interval '1 second' WHERE state = 'pending'", connection);
        await due.ExecuteNonQueryAsync(Hooks.Ct);
    }

    [Fact]
    public async Task An_event_is_delivered_signed_retried_and_logged_attempt_by_attempt()
    {
        var transport = new ScriptedTransport().Answer(500, 200);
        await using var rig = await ServerRig.CreateAsync(postgres, configure: s => s.Replace(ServiceDescriptor.Singleton<IWebhookTransport>(transport)));
        (await rig.SendAsync(HttpMethod.Get, "webhook-subscriptions", ServerRig.Builder)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "administrators manage them");
        (await rig.SendAsync(HttpMethod.Post, "webhook-subscriptions", ServerRig.Admin, new { url = "ftp://hooks.example/", events = new[] { "studio.app.live_changed" } }))
            .Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await rig.SendAsync(HttpMethod.Post, "webhook-subscriptions", ServerRig.Admin, new { url = "https://hooks.example/", events = new[] { "studio.secret.set" } }))
            .Response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "only the four events are carried");
        (await rig.SendAsync(HttpMethod.Post, "webhook-subscriptions", ServerRig.Admin, new { url = "http://127.0.0.1:8080/", events = new[] { "studio.run.failed" } }))
            .Body.GetProperty("errors")[0].GetProperty("code").GetString().Should().Be("blocked", "the outbound guard refuses a private address");

        var (made, subscription) = await rig.SendAsync(HttpMethod.Post, "webhook-subscriptions", ServerRig.Admin,
            new { url = "https://hooks.example/studio", events = new[] { "studio.app.live_changed", "studio.run.failed" }, description = "ERP" });
        made.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = subscription.GetProperty("id").GetString();
        var secret = subscription.GetProperty("secret").GetString()!;
        (await rig.SendAsync(HttpMethod.Get, $"webhook-subscriptions/{id}", ServerRig.Admin)).Body.TryGetProperty("secret", out _).Should().BeFalse("the secret is shown once");

        await WriteEventAsync(rig, "studio.app.live_changed", new { app = Guid.NewGuid(), slug = "help", from = 1, to = 2 });
        await WriteEventAsync(rig, "studio.design.published", new { slug = "agent" });
        (await DispatchAsync(rig)).Should().BeGreaterThanOrEqualTo(2);
        var delivery = rig.App.Services.GetRequiredService<OutboundWebhookDelivery>();

        (await delivery.RunOnceAsync(Hooks.Ct)).Should().Be(1, "the subscription takes only the event it named");
        var (request, body) = transport.Sent.Single();
        request.RequestUri.Should().Be(new Uri("https://hooks.example/studio"));
        request.Headers.GetValues("X-Prism-Event").Single().Should().Be("studio.app.live_changed");
        var (Timestamp, Signatures) = WebhookSecurity.ParseSignature(request.Headers.GetValues("X-Prism-Signature").Single())!.Value;
        Signatures.Should().Equal(Hooks.Hmac(secret, Timestamp, body));
        Math.Abs(Timestamp - DateTimeOffset.UtcNow.ToUnixTimeSeconds()).Should().BeLessThan(60);
        var sent = JsonElement.Parse(body);
        (sent.GetProperty("type").GetString(), sent.GetProperty("workspace").GetString(), sent.GetProperty("data").GetProperty("slug").GetString())
            .Should().Be(("studio.app.live_changed", "acme", "help"));

        (await delivery.RunOnceAsync(Hooks.Ct)).Should().Be(0, "the next attempt waits for its time");
        await DueNowAsync(rig);
        (await delivery.RunOnceAsync(Hooks.Ct)).Should().Be(1);
        transport.Sent.Should().HaveCount(2);
        transport.Sent[1].Request.Headers.GetValues("X-Prism-Delivery").Single().Should().Be(request.Headers.GetValues("X-Prism-Delivery").Single(), "a retry is the same delivery");

        var log = (await rig.SendAsync(HttpMethod.Get, $"webhook-subscriptions/{id}/deliveries", ServerRig.Admin)).Body.GetProperty("items").EnumerateArray().Single();
        (log.GetProperty("state").GetString(), log.GetProperty("attempts").GetInt32()).Should().Be(("delivered", 2));
        log.GetProperty("log").EnumerateArray().Select(a => (a.GetProperty("attempt").GetInt32(), a.GetProperty("status").GetInt32())).Should().Equal((1, 500), (2, 200));

        // The same event handled twice, as by an outbox that delivered it again, is one delivery.
        var message = new Infrastructure.Messaging.OutboxMessage(Guid.NewGuid(), "studio.run.failed", JsonSerializer.SerializeToElement(new { run = "run_x" }), "acme", DateTimeOffset.UtcNow);
        var handler = rig.App.Services.GetServices<Infrastructure.Messaging.IIntegrationEventHandler>().OfType<OutboundWebhookHandler>().Single();
        await handler.HandleAsync(message, Hooks.Ct);
        await handler.HandleAsync(message, Hooks.Ct);
        (await rig.SendAsync(HttpMethod.Get, $"webhook-subscriptions/{id}/deliveries", ServerRig.Admin)).Body.GetProperty("items").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task During_a_rotation_both_secrets_sign_and_a_failed_run_is_told()
    {
        var transport = new ScriptedTransport();
        await using var rig = await ServerRig.CreateAsync(postgres, configure: s => s.Replace(ServiceDescriptor.Singleton<IWebhookTransport>(transport)));
        var subscription = (await rig.SendAsync(HttpMethod.Post, "webhook-subscriptions", ServerRig.Admin,
            new { url = "https://hooks.example/studio", events = new[] { "studio.run.failed", "studio.approval.waiting" } })).Body;
        var first = subscription.GetProperty("secret").GetString()!;
        var id = subscription.GetProperty("id").GetString();
        var second = (await rig.SendAsync(HttpMethod.Post, $"webhook-subscriptions/{id}:rotate", ServerRig.Admin, new { overlapSeconds = 600 })).Body.GetProperty("secret").GetString()!;

        // A run's failure and an approval it waits for, as a follower hears them.
        var signals = rig.App.Services.GetServices<IRunSignals>().ToList();
        signals.Should().ContainSingle(s => s is TriggerOutcomes);
        var followed = new FollowedRun(ServerRig.Acme, new RunId("run_told1"), await rig.AppIdAsync("plain"), null);
        await signals[0].ApprovalWaitingAsync(followed, new StudioEvent("3.0", "approval.requested", JsonSerializer.SerializeToElement(new { requestId = "r1", tool = "refund" })), Hooks.Ct);
        await signals[0].RunEndedAsync(followed, "failed", new StudioEvent("4.0", "run.failed", JsonSerializer.SerializeToElement(new { code = "model.unavailable" })), Hooks.Ct);
        await DispatchAsync(rig);
        await rig.App.Services.GetRequiredService<OutboundWebhookDelivery>().RunOnceAsync(Hooks.Ct);

        transport.Sent.Select(s => s.Request.Headers.GetValues("X-Prism-Event").Single()).Should().BeEquivalentTo(["studio.approval.waiting", "studio.run.failed"]);
        foreach (var (request, body) in transport.Sent)
        {
            var (Timestamp, Signatures) = WebhookSecurity.ParseSignature(request.Headers.GetValues("X-Prism-Signature").Single())!.Value;
            Signatures.Should().BeEquivalentTo([Hooks.Hmac(second, Timestamp, body), Hooks.Hmac(first, Timestamp, body)],
                "a receiver that holds either secret accepts it");
        }

        var failed = JsonElement.Parse(transport.Sent.Single(s => s.Request.Headers.GetValues("X-Prism-Event").Single() == "studio.run.failed").Body);
        (failed.GetProperty("data").GetProperty("run").GetString(), failed.GetProperty("data").GetProperty("code").GetString()).Should().Be(("run_told1", "model.unavailable"));
        (await rig.SendAsync(HttpMethod.Delete, $"webhook-subscriptions/{id}", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await TriggerRouteTests.AuditActionsAsync(rig)).Should().Contain(["studio.webhook_subscription.created", "studio.webhook_subscription.rotated",
            "studio.webhook_subscription.deleted"]);
    }
}
