using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Agents.Application;
using PrismRag.Agents.Contracts;
using PrismRag.Client;
using PrismRag.Infrastructure.Api;
using PrismRag.Platform.Contracts;

namespace PrismRag.Agents.Tests;

/// <summary>The checks of each webhook security scheme (FR-AGT-051, T12).</summary>
[Trait("Category", "Unit")]
public sealed class WebhookSecurityValidatorTests
{
    private static readonly Guid _webhook = Guid.CreateVersion7();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    private WebhookSecurityValidator Validator(params string[] proxies)
    {
        var options = new WebhookOptions();
        foreach (var proxy in proxies)
        {
            options.TrustedProxies.Add(proxy);
        }

        return new WebhookSecurityValidator(_clock, Options.Create(options));
    }

    private static WebhookSecurity Security(string scheme, string? header = null, string? username = null, string? issuer = null, string? audience = null) =>
        new(_webhook, scheme, header, username, 300, issuer, audience);

    [Fact]
    public void None__passes_anything__a_token_passes_only_its_value__and_basic_only_its_user_and_secret()
    {
        var validator = Validator();
        var body = "{}"u8.ToArray();

        validator.Check(Security(WebhookSecuritySchemes.None), null, new HeaderDictionary(), body).Should().BeNull();
        validator.Check(Security(WebhookSecuritySchemes.Token), "s3cret", Headers(("X-Webhook-Token", "s3cret")), body).Should().BeNull();
        validator.Check(Security(WebhookSecuritySchemes.Token, header: "X-Key"), "s3cret", Headers(("X-Key", "s3cret")), body).Should().BeNull();
        validator.Check(Security(WebhookSecuritySchemes.Token), "s3cret", Headers(("X-Webhook-Token", "wrong")), body).Should().NotBeNull();
        validator.Check(Security(WebhookSecuritySchemes.Token), "s3cret", new HeaderDictionary(), body).Should().NotBeNull();
        validator.Check(Security(WebhookSecuritySchemes.Basic, username: "hook"), "pw", Headers(("Authorization", Basic("hook:pw"))), body).Should().BeNull();
        validator.Check(Security(WebhookSecuritySchemes.Basic, username: "hook"), "pw", Headers(("Authorization", Basic("other:pw"))), body).Should().NotBeNull();
        validator.Check(Security(WebhookSecuritySchemes.Basic, username: "hook"), "pw", Headers(("Authorization", Basic("hook:no"))), body).Should().NotBeNull();
        validator.Check(Security(WebhookSecuritySchemes.Basic, username: "hook"), "pw", Headers(("Authorization", "Basic !!!")), body).Should().NotBeNull();
        validator.Check(Security(WebhookSecuritySchemes.Basic, username: "hook"), "pw", Headers(("Authorization", "Bearer x")), body).Should().NotBeNull();
        validator.Check(Security(WebhookSecuritySchemes.Basic, username: "hook"), "pw", Headers(("Authorization", Basic("nocolon"))), body).Should().NotBeNull();
        validator.Check(Security("unknown"), "pw", new HeaderDictionary(), body).Should().Be("scheme");
    }

    [Fact]
    public void Hmac__passes_a_fresh_signature_once__and_refuses_a_stale_timestamp__a_wrong_signature_and_a_replay()
    {
        var validator = Validator();
        var body = """{"order":7}"""u8.ToArray();
        var now = _clock.GetUtcNow().ToUnixTimeSeconds();
        var signature = WebhookSecurityValidator.Sign("key", now, body);

        validator.Check(Security(WebhookSecuritySchemes.Hmac), "key", Headers(("X-Timestamp", $"{now}"), ("X-Signature", "sha256=" + signature)), body).Should().BeNull();
        validator.Check(Security(WebhookSecuritySchemes.Hmac), "key", Headers(("X-Timestamp", $"{now}"), ("X-Signature", signature)), body).Should().Be("hmac replay", "the same signature inside the window is a replay");
        var stale = now - 301;
        validator.Check(Security(WebhookSecuritySchemes.Hmac), "key", Headers(("X-Timestamp", $"{stale}"), ("X-Signature", WebhookSecurityValidator.Sign("key", stale, body))), body).Should().Be("hmac stale");
        validator.Check(Security(WebhookSecuritySchemes.Hmac), "key", Headers(("X-Timestamp", $"{now}"), ("X-Signature", WebhookSecurityValidator.Sign("other", now, body))), body).Should().Be("hmac signature");
        validator.Check(Security(WebhookSecuritySchemes.Hmac), "key", Headers(("X-Signature", signature)), body).Should().Be("hmac timestamp");
        validator.Check(Security(WebhookSecuritySchemes.Hmac, header: "X-Hub"), "key", Headers(("X-Timestamp", $"{now - 1}"), ("X-Hub", WebhookSecurityValidator.Sign("key", now - 1, body).ToUpperInvariant())), body).Should().BeNull();
    }

    [Fact]
    public void Jwt__passes_a_signed_current_token_with_its_issuer_and_audience__and_refuses_the_rest()
    {
        var validator = Validator();
        var now = _clock.GetUtcNow().ToUnixTimeSeconds();
        var security = Security(WebhookSecuritySchemes.Jwt, issuer: "crm", audience: "prismrag");
        string Check(string token) => validator.Check(security, "jwt-key", Headers(("Authorization", "Bearer " + token)), [])!;

        Check(Jwt("jwt-key", new { exp = now + 60, iss = "crm", aud = "prismrag" })).Should().BeNull();
        Check(Jwt("jwt-key", new { exp = now + 60, iss = "crm", aud = new[] { "other", "prismrag" }, jti = "one" })).Should().BeNull();
        Check(Jwt("jwt-key", new { exp = now + 60, iss = "crm", aud = "prismrag", jti = "one" })).Should().Be("jwt replay");
        Check(Jwt("wrong-key", new { exp = now + 60, iss = "crm", aud = "prismrag" })).Should().Be("jwt signature");
        Check(Jwt("jwt-key", new { exp = now - 400, iss = "crm", aud = "prismrag" })).Should().Be("jwt time");
        Check(Jwt("jwt-key", new { exp = now + 60, nbf = now + 400, iss = "crm", aud = "prismrag" })).Should().Be("jwt time");
        Check(Jwt("jwt-key", new { iss = "crm", aud = "prismrag" })).Should().Be("jwt time");
        Check(Jwt("jwt-key", new { exp = now + 60, iss = "other", aud = "prismrag" })).Should().Be("jwt issuer");
        Check(Jwt("jwt-key", new { exp = now + 60, iss = "crm", aud = "else" })).Should().Be("jwt audience");
        Check(Jwt("jwt-key", new { exp = now + 60 }, algorithm: "none")).Should().Be("jwt algorithm");
        Check("not-a-jwt").Should().Be("jwt shape");
        Check("!!.@@.##").Should().Be("jwt encoding");
        validator.Check(security, "jwt-key", Headers(("Authorization", "Basic x")), []).Should().Be("jwt missing");
    }

    [Fact]
    public void The_client_address__comes_from_X_Forwarded_For_only_through_a_trusted_proxy__and_the_allow_list_takes_ranges()
    {
        var proxy = IPAddress.Parse("10.0.0.5");
        var trusting = Validator("10.0.0.0/24");
        var distrusting = Validator();

        trusting.ClientAddress(proxy, "198.51.100.7, 10.0.0.9").Should().Be(IPAddress.Parse("198.51.100.7"));
        trusting.ClientAddress(IPAddress.Parse("203.0.113.1"), "198.51.100.7").Should().Be(IPAddress.Parse("203.0.113.1"), "the forwarded address of an untrusted caller is ignored");
        trusting.ClientAddress(proxy, "garbage").Should().Be(proxy);
        trusting.ClientAddress(proxy, "10.0.0.7").Should().Be(proxy);
        trusting.ClientAddress(proxy, null).Should().Be(proxy);
        distrusting.ClientAddress(proxy, "198.51.100.7").Should().Be(proxy);
        WebhookSecurityValidator.Admits([], null).Should().BeTrue();
        WebhookSecurityValidator.Admits(["198.51.100.0/24"], IPAddress.Parse("198.51.100.7")).Should().BeTrue();
        WebhookSecurityValidator.Admits(["198.51.100.7"], IPAddress.Parse("::ffff:198.51.100.7")).Should().BeTrue();
        WebhookSecurityValidator.Admits(["2001:db8::1"], IPAddress.Parse("2001:db8::1")).Should().BeTrue();
        WebhookSecurityValidator.Admits(["198.51.100.0/24"], IPAddress.Parse("203.0.113.1")).Should().BeFalse();
        WebhookSecurityValidator.Admits(["198.51.100.0/24"], null).Should().BeFalse();
        WebhookSecurityValidator.TryRange(" ", out _).Should().BeFalse();
        WebhookSecurityValidator.TryRange("not an address", out _).Should().BeFalse();
        WebhookSecurityValidator.Admits(["not a range", "198.51.100.0/24"], IPAddress.Parse("198.51.100.7")).Should().BeTrue("an entry that is not a range is passed over");
    }

    [Fact]
    public void The_schema_check__names_each_missing_or_mistyped_field()
    {
        var schema = JsonDocument.Parse("""{"type":"object","required":["name","count"],"properties":{"name":{"type":"string"},"count":{"type":"integer"},"tags":{"type":"array"},"on":{"type":"boolean"},"score":{"type":"number"},"none":{"type":"null"},"mode":{"enum":["a","b"]},"inner":{"type":"object","required":["id"]}}}""").RootElement;

        WebhookSchema.Check(schema, Json("""{"name":"x","count":2,"tags":[],"on":true,"score":1.5,"none":null,"mode":"a","inner":{"id":1}}""")).Should().BeEmpty();
        WebhookSchema.Check(schema, Json("""{"count":2.5,"tags":{},"on":1,"score":"x","none":1,"mode":"c","inner":{}}""")).Select(failure => failure.Key).Should()
            .BeEquivalentTo(["body.name", "body.count", "body.tags", "body.on", "body.score", "body.none", "body.mode", "body.inner.id"]);
        WebhookSchema.Check(schema, Json("[1]")).Should().ContainSingle(failure => failure.Key == "body");
        WebhookSchema.Check(Json("[]"), Json("{}")).Should().BeEmpty();
    }

    [Fact]
    public void The_schema_check__refuses_text_for_a_number_and_a_number_for_text__and_lets_a_type_it_does_not_know_through()
    {
        var schema = JsonDocument.Parse("""{"type":"object","required":"name","properties":{"name":{"type":"string"},"count":{"type":"integer"},"when":{"type":"date"},"flags":{"type":"array"},"ok":{"type":"boolean"},"meta":{"type":"object"}}}""").RootElement;

        WebhookSchema.Check(schema, Json("""{"name":5,"count":"2","when":"tomorrow","flags":"none","ok":false,"meta":5}""")).Select(failure => failure.Key).Should()
            .BeEquivalentTo(["body.name", "body.count", "body.flags", "body.meta"], "a required list that is not a list asks for nothing, and an unknown type takes any value");
        WebhookSchema.Check(schema, Json("""{"count":12345678901234,"when":3,"ok":true}""")).Should().BeEmpty();
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static HeaderDictionary Headers(params (string Name, string Value)[] headers)
    {
        var dictionary = new HeaderDictionary();
        foreach (var (name, value) in headers)
        {
            dictionary[name] = value;
        }

        return dictionary;
    }

    private static string Basic(string pair) => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(pair));

    internal static string Jwt(string key, object claims, string algorithm = "HS256")
    {
        static string Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var head = Url(JsonSerializer.SerializeToUtf8Bytes(new { alg = algorithm, typ = "JWT" }));
        var body = Url(JsonSerializer.SerializeToUtf8Bytes(claims));
        return $"{head}.{body}.{Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes(head + "." + body)))}";
    }
}

/// <summary>Helpers of the webhook tests: a published agent, its webhooks, and calls to them.</summary>
internal static class Hooks
{
    public static async Task<(string Agent, JsonElement Webhook, string? Secret)> MakeAsync(PrismRagClient owner, object settings, string? canvas = null, string sharing = "private")
    {
        var agent = await AgentsHost.PublishedAgentAsync(owner, canvas ?? RunCanvases.Saying("hooked"), sharing);
        var (status, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/webhooks", settings);
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return (agent, body.GetProperty("webhook").Clone(), body.GetProperty("secret").GetString());
    }

    public static async Task<(HttpStatusCode Status, string Body, IReadOnlyDictionary<string, string> Headers)> CallAsync(PrismRagClient anonymous, string path, HttpMethod? method = null, string? body = "{}", string mediaType = "application/json", params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, new Uri(path.TrimStart('/'), UriKind.Relative))
        {
            Content = body is null ? null : new StringContent(body, Encoding.UTF8, mediaType),
        };
        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        using var response = await anonymous.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var all = response.Headers.Concat(response.Content.Headers).ToDictionary(header => header.Key, header => string.Join(", ", header.Value), StringComparer.OrdinalIgnoreCase);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), all);
    }

    // A problem's body without its trace identifier, which differs from request to request.
    public static string Normalised(string body)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject();
        node.Remove("traceId");
        node.Remove("instance");
        return node.ToJsonString();
    }

    public static string Path(JsonElement webhook) => webhook.GetProperty("path").GetString()!;

    public static string Id(JsonElement webhook) => webhook.GetProperty("id").GetString()!;
}

/// <summary>The calls of a webhook (FR-AGT-051): its checks, its modes and its log.</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class WebhookEndpointTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task The_accepted_mode__answers_202_with_the_run__which_goes_on_alone__and_the_call_is_logged()
    {
        using var owner = await fixture.OwnerAsync();
        using var anonymous = fixture.Connect();
        var (agent, webhook, secret) = await Hooks.MakeAsync(owner, new { security = "none" });

        var (status, body, headers) = await Hooks.CallAsync(anonymous, Hooks.Path(webhook), body: """{"order":7}""");
        var run = JsonDocument.Parse(body).RootElement.GetProperty("runId").GetString()!;
        var finished = await AgentsHost.UntilStatusAsync(owner, agent, run, "succeeded", "failed");
        var (_, calls, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/webhooks/{Hooks.Id(webhook)}/calls");
        var (_, sessions, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/sessions");

        secret.Should().BeNull("the scheme none has no secret");
        status.Should().Be(HttpStatusCode.Accepted, body);
        headers["X-Run-Id"].Should().Be(run);
        finished.GetProperty("status").GetString().Should().Be("succeeded");
        finished.GetProperty("content").GetString().Should().Be("hooked");
        var call = calls.EnumerateArray().Single();
        (call.GetProperty("status").GetInt32(), call.GetProperty("outcome").GetString(), call.GetProperty("method").GetString(), call.GetProperty("runId").GetString()).Should().Be((202, "accepted", "POST", run));
        sessions.EnumerateArray().Should().BeEmpty("a webhook's session is not the owner's own");
    }

    [Fact]
    public async Task The_final_mode__answers_the_outputs__or_202_when_the_run_takes_longer_than_its_limit()
    {
        using var owner = await fixture.OwnerAsync();
        using var anonymous = fixture.Connect();
        var (_, quick, _) = await Hooks.MakeAsync(owner, new { security = "none", responseMode = "final" });
        var slowCanvas = RunCanvases.Of([RunCanvases.Begin(), RunCanvases.Node("wait", "test.wait", new { seconds = 4 })], [RunCanvases.Edge("begin", "wait")]);
        var (_, slow, _) = await Hooks.MakeAsync(owner, new { security = "none", responseMode = "final", finalTimeoutSeconds = 1 }, slowCanvas);

        var (done, answer, _) = await Hooks.CallAsync(anonymous, Hooks.Path(quick));
        var (late, lateBody, _) = await Hooks.CallAsync(anonymous, Hooks.Path(slow));

        done.Should().Be(HttpStatusCode.OK, answer);
        var result = JsonDocument.Parse(answer).RootElement;
        (result.GetProperty("status").GetString(), result.GetProperty("content").GetString()).Should().Be(("succeeded", "hooked"));
        late.Should().Be(HttpStatusCode.Accepted, lateBody);
    }

    [Fact]
    public async Task A_method_not_allowed__a_schema_violation__multipart__a_body_over_the_limit__and_a_body_not_JSON__are_refused_and_logged()
    {
        using var owner = await fixture.OwnerAsync();
        using var anonymous = fixture.Connect();
        var schema = new { type = "object", required = new[] { "name" }, properties = new { name = new { type = "string" } } };
        var (agent, webhook, _) = await Hooks.MakeAsync(owner, new { security = "none", methods = new[] { "POST", "PUT" }, schema, bodyLimitBytes = 64 });
        var path = Hooks.Path(webhook);

        var (method, _, methodHeaders) = await Hooks.CallAsync(anonymous, path, HttpMethod.Get, body: null);
        var (invalid, invalidBody, _) = await Hooks.CallAsync(anonymous, path, body: """{"name":7}""");
        var (multipart, multipartBody, _) = await Hooks.CallAsync(anonymous, path, body: "--x--", mediaType: "multipart/form-data");
        var (large, largeBody, _) = await Hooks.CallAsync(anonymous, path, body: JsonSerializer.Serialize(new { name = new string('x', 100) }));
        var (notJson, notJsonBody, _) = await Hooks.CallAsync(anonymous, path, body: "not json", mediaType: "text/plain");
        var (put, _, _) = await Hooks.CallAsync(anonymous, path, HttpMethod.Put, body: """{"name":"ok"}""");
        var (_, calls, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/webhooks/{Hooks.Id(webhook)}/calls?limit=10");

        (method, methodHeaders.GetValueOrDefault("Allow")).Should().Be((HttpStatusCode.MethodNotAllowed, "POST, PUT"));
        invalid.Should().Be(HttpStatusCode.BadRequest);
        invalidBody.Should().Contain("body.name").And.Contain(AgentsErrors.WebhookBodyInvalid);
        (multipart, multipartBody.Contains(AgentsErrors.WebhookMultipartUnsupported, StringComparison.Ordinal)).Should().Be((HttpStatusCode.NotImplemented, true));
        (large, largeBody.Contains(AgentsErrors.WebhookPayloadTooLarge, StringComparison.Ordinal)).Should().Be((HttpStatusCode.RequestEntityTooLarge, true));
        notJson.Should().Be(HttpStatusCode.BadRequest, notJsonBody);
        put.Should().Be(HttpStatusCode.Accepted);
        calls.EnumerateArray().Select(call => call.GetProperty("status").GetInt32()).Should().BeEquivalentTo([405, 400, 501, 413, 400, 202]);
    }

    [Fact]
    public async Task Signed_calls__pass_with_their_signature__and_fail_with_401_and_a_log_entry_without_it()
    {
        using var owner = await fixture.OwnerAsync();
        using var anonymous = fixture.Connect();
        var (agent, hmac, key) = await Hooks.MakeAsync(owner, new { });
        var (_, basic, password) = await Hooks.MakeAsync(owner, new { security = "basic", username = "crm" });
        var (_, jwt, jwtKey) = await Hooks.MakeAsync(owner, new { security = "jwt", issuer = "crm" });
        var (_, fenced, _) = await Hooks.MakeAsync(owner, new { security = "none", ipAllowList = new[] { "203.0.113.0/24" } });
        const string body = """{"order":8}""";
        var now = fixture.Host.App.Services.GetRequiredService<TimeProvider>().GetUtcNow().ToUnixTimeSeconds();

        var (signed, _, _) = await Hooks.CallAsync(anonymous, Hooks.Path(hmac), body: body, headers: [("X-Timestamp", $"{now}"), ("X-Signature", "sha256=" + WebhookSecurityValidator.Sign(key!, now, Encoding.UTF8.GetBytes(body)))]);
        var (unsigned, unsignedBody, _) = await Hooks.CallAsync(anonymous, Hooks.Path(hmac), body: body);
        var (basicOk, _, _) = await Hooks.CallAsync(anonymous, Hooks.Path(basic), headers: [("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"crm:{password}")))]);
        var (jwtOk, _, _) = await Hooks.CallAsync(anonymous, Hooks.Path(jwt), headers: [("Authorization", "Bearer " + WebhookSecurityValidatorTests.Jwt(jwtKey!, new { exp = now + 60, iss = "crm" }))]);
        var (outside, outsideBody, _) = await Hooks.CallAsync(anonymous, Hooks.Path(fenced));
        var (_, calls, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/webhooks/{Hooks.Id(hmac)}/calls");

        (signed, unsigned, basicOk, jwtOk, outside).Should().Be((HttpStatusCode.Accepted, HttpStatusCode.Unauthorized, HttpStatusCode.Accepted, HttpStatusCode.Accepted, HttpStatusCode.Unauthorized));
        hmac.GetProperty("security").GetString().Should().Be("hmac", "HMAC is the default scheme");
        unsignedBody.Should().Contain(AgentsErrors.WebhookUnauthorized);
        Hooks.Normalised(outsideBody).Should().Be(Hooks.Normalised(unsignedBody), "a refusal says nothing of which check failed");
        calls.EnumerateArray().Select(call => call.GetProperty("outcome").GetString()).Should().BeEquivalentTo(["accepted", "unauthorized"]);
    }

    [Fact]
    public async Task Settings_are_checked__changed__listed__and_only_an_editor_manages_webhooks()
    {
        using var owner = await fixture.OwnerAsync();
        using var viewer = await fixture.MemberAsync("viewer");
        var (agent, webhook, _) = await Hooks.MakeAsync(owner, new { security = "token", header = "X-Key" }, sharing: "workspace");

        var (invalid, invalidBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/webhooks", new
        {
            security = "magic",
            methods = new[] { "TRACE" },
            header = "bad header",
            toleranceSeconds = 0,
            ipAllowList = new[] { "nowhere" },
            schema = new[] { 1 },
            responseMode = "later",
            bodyLimitBytes = 0,
            finalTimeoutSeconds = 0,
        });
        var (noUser, noUserBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/webhooks", new { security = "basic" });
        var (updated, updatedBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/agents/{agent}/webhooks/{Hooks.Id(webhook)}", new
        {
            methods = new[] { "post", "put" },
            ipAllowList = new[] { "10.0.0.0/8" },
            schema = new { type = "object" },
            responseMode = "final",
            bodyLimitBytes = 2048,
            finalTimeoutSeconds = 5,
            toleranceSeconds = 60,
            issuer = "i",
            audience = "a",
            username = "u",
        });
        var (badUpdate, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/agents/{agent}/webhooks/{Hooks.Id(webhook)}", new { methods = Array.Empty<string>() });
        var (got, gotBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/webhooks/{Hooks.Id(webhook)}");
        var (_, listed, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/webhooks");
        var (viewed, _, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Get, $"api/v1/agents/{agent}/webhooks");
        var (missing, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/webhooks/{Guid.CreateVersion7()}");
        var (missingCalls, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/webhooks/{Guid.CreateVersion7()}/calls");
        var (missingUpdate, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/agents/{agent}/webhooks/{Guid.CreateVersion7()}", new { });

        invalid.Should().Be(HttpStatusCode.BadRequest);
        invalidBody.GetProperty("errors").EnumerateObject().Select(field => field.Name).Should()
            .BeEquivalentTo(["security", "methods", "header", "toleranceSeconds", "ipAllowList", "schema", "responseMode", "bodyLimitBytes", "finalTimeoutSeconds"]);
        (noUser, noUserBody.GetProperty("errors").EnumerateObject().Single().Name).Should().Be((HttpStatusCode.BadRequest, "username"));
        updated.Should().Be(HttpStatusCode.OK);
        updatedBody.GetProperty("methods").EnumerateArray().Select(method => method.GetString()).Should().Equal("POST", "PUT");
        (updatedBody.GetProperty("responseMode").GetString(), updatedBody.GetProperty("bodyLimitBytes").GetInt32(), updatedBody.GetProperty("header").GetString()).Should().Be(("final", 2048, "X-Key"));
        badUpdate.Should().Be(HttpStatusCode.BadRequest);
        (got, gotBody.GetProperty("ipAllowList")[0].GetString()).Should().Be((HttpStatusCode.OK, "10.0.0.0/8"));
        listed.EnumerateArray().Should().ContainSingle();
        (viewed, missing, missingCalls, missingUpdate).Should().Be((HttpStatusCode.Forbidden, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound));
    }
}

/// <summary>Rotation and revocation of a webhook's credential (FR-AGT-051).</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class WebhookRotationTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task A_rotated_secret_takes_effect_and_the_old_is_refused__and_a_revoked_webhook_answers_404()
    {
        using var owner = await fixture.OwnerAsync();
        using var anonymous = fixture.Connect();
        var (agent, webhook, first) = await Hooks.MakeAsync(owner, new { security = "token" });
        var path = Hooks.Path(webhook);

        var (before, _, _) = await Hooks.CallAsync(anonymous, path, headers: [("X-Webhook-Token", first!)]);
        var (rotated, rotation, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/webhooks/{Hooks.Id(webhook)}:rotate");
        var second = rotation.GetProperty("secret").GetString()!;
        var (old, _, _) = await Hooks.CallAsync(anonymous, path, headers: [("X-Webhook-Token", first!)]);
        var (fresh, _, _) = await Hooks.CallAsync(anonymous, path, headers: [("X-Webhook-Token", second)]);
        var (revoked, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/agents/{agent}/webhooks/{Hooks.Id(webhook)}");
        var (after, afterBody, _) = await Hooks.CallAsync(anonymous, path, headers: [("X-Webhook-Token", second)]);
        var (again, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/agents/{agent}/webhooks/{Hooks.Id(webhook)}");
        var (rotateGone, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/webhooks/{Hooks.Id(webhook)}:rotate");
        var (unknown, _, _) = await Hooks.CallAsync(anonymous, $"/api/v1/hooks/agents/{agent}/no-such-token");
        var (malformed, _, _) = await Hooks.CallAsync(anonymous, "/api/v1/hooks/agents/not-an-agent/x");

        (before, rotated, old, fresh).Should().Be((HttpStatusCode.Accepted, HttpStatusCode.OK, HttpStatusCode.Unauthorized, HttpStatusCode.Accepted));
        second.Should().NotBe(first);
        (revoked, after, again, rotateGone, unknown, malformed).Should().Be((HttpStatusCode.NoContent, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound));
        afterBody.Should().Contain(AgentsErrors.WebhookNotFound);
    }

    [Fact]
    public async Task A_webhook_of_the_scheme_none__rotates_to_no_secret()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, webhook, _) = await Hooks.MakeAsync(owner, new { security = "none" });

        var (rotated, rotation, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/webhooks/{Hooks.Id(webhook)}:rotate");

        (rotated, rotation.GetProperty("secret").ValueKind).Should().Be((HttpStatusCode.OK, JsonValueKind.Null));
    }
}

/// <summary>Abuse of the webhooks (T12): guessing is rate-limited, and a refusal never says which check failed.</summary>
[Trait("Category", "Security")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class WebhookAbuseTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task Signature_guessing__is_rate_limited_per_webhook_and_address()
    {
        using var owner = await fixture.OwnerAsync();
        using var anonymous = fixture.Connect();
        var (_, webhook, _) = await Hooks.MakeAsync(owner, new { security = "token" });
        var settings = fixture.Host.App.Services.GetRequiredService<ISettings>();
        await settings.SetAsync(ApiSettings.WebhookPerMinute, 5, null, TestContext.Current.CancellationToken);
        try
        {
            var statuses = new List<HttpStatusCode>();
            for (var i = 0; i < 7; i++)
            {
                statuses.Add((await Hooks.CallAsync(anonymous, Hooks.Path(webhook), headers: [("X-Webhook-Token", $"guess-{i}")])).Status);
            }

            statuses.Take(5).Should().AllSatisfy(status => status.Should().Be(HttpStatusCode.Unauthorized));
            statuses.Skip(5).Should().AllSatisfy(status => status.Should().Be(HttpStatusCode.TooManyRequests));
        }
        finally
        {
            await settings.SetAsync(ApiSettings.WebhookPerMinute, ApiSettings.WebhookPerMinute.Default, null, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task A_refusal__is_the_same_whichever_check_failed()
    {
        using var owner = await fixture.OwnerAsync();
        using var anonymous = fixture.Connect();
        var (_, token, _) = await Hooks.MakeAsync(owner, new { security = "token" });
        var (_, hmac, key) = await Hooks.MakeAsync(owner, new { });
        var (_, fenced, _) = await Hooks.MakeAsync(owner, new { security = "none", ipAllowList = new[] { "203.0.113.0/24" } });
        var stale = fixture.Host.App.Services.GetRequiredService<TimeProvider>().GetUtcNow().AddHours(-1).ToUnixTimeSeconds();

        var answers = new[]
        {
            await Hooks.CallAsync(anonymous, Hooks.Path(token), headers: [("X-Webhook-Token", "wrong")]),
            await Hooks.CallAsync(anonymous, Hooks.Path(token)),
            await Hooks.CallAsync(anonymous, Hooks.Path(hmac), headers: [("X-Timestamp", $"{stale}"), ("X-Signature", WebhookSecurityValidator.Sign(key!, stale, "{}"u8))]),
            await Hooks.CallAsync(anonymous, Hooks.Path(hmac), headers: [("X-Timestamp", "soon"), ("X-Signature", "00")]),
            await Hooks.CallAsync(anonymous, Hooks.Path(fenced)),
        };

        answers.Select(answer => answer.Status).Should().AllSatisfy(status => status.Should().Be(HttpStatusCode.Unauthorized));
        answers.Select(answer => Hooks.Normalised(answer.Body)).Distinct().Should().ContainSingle("the body of each refusal is the same");
    }
}
