using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql.Security;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T4.7: keys and embed tokens through the API: a key calls an app; a token is made for one app and its origins, and since T9.2 opens no
/// route of a workspace, only its app's public routes.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ApiKeyRoutesTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task An_administrator_makes_a_key_that_calls_an_app_and_revokes_it()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);

        var (made, body) = await rig.SendAsync(HttpMethod.Post, "keys", ServerRig.Admin, new { name = "ci" });

        made.StatusCode.Should().Be(HttpStatusCode.Created);
        var key = body.GetProperty("value").GetString()!;
        key.Should().StartWith("psk_");
        var (_, listed) = await rig.SendAsync(HttpMethod.Get, "keys", ServerRig.Admin);
        listed.GetRawText().Should().NotContain(key[17..], "a key's value is shown once");

        (await rig.SendAsync(HttpMethod.Post, "apps/keyed/runs", key, new { input = new { text = "x" }, wait = "PT5S" })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", key, new { input = new { text = "x" } })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            "the app is open to members, not to keys");
        (await rig.SendAsync(HttpMethod.Post, "/api/v1/workspaces/globex/apps/keyed/runs", key, new { input = new { text = "x" } })).Response.StatusCode
            .Should().Be(HttpStatusCode.Unauthorized, "the key is not valid in another workspace");

        var id = body.GetProperty("credential").GetProperty("id").GetString();
        (await rig.SendAsync(HttpMethod.Delete, $"keys/{id}", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await rig.SendAsync(HttpMethod.Post, "apps/keyed/runs", key, new { input = new { text = "x" } })).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(ServerRig.Builder)]
    [InlineData(ServerRig.Viewer)]
    [InlineData(ServerRig.Key)]
    public async Task Only_an_administrator_manages_keys(string caller)
    {
        await using var rig = await ServerRig.CreateAsync(postgres);

        (await rig.SendAsync(HttpMethod.Post, "keys", caller, new { name = "ci" })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await rig.SendAsync(HttpMethod.Get, "keys", caller)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task An_embed_token_is_made_for_one_app_with_its_origins_and_opens_no_route_of_a_workspace()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var plain = await rig.AppIdAsync("plain");

        var (made, body) = await rig.SendAsync(HttpMethod.Post, "embed-tokens", ServerRig.Builder, new { app = plain, name = "shop", origins = new[] { "https://shop.example" } });

        made.StatusCode.Should().Be(HttpStatusCode.Created);
        var token = body.GetProperty("value").GetString()!;
        token.Should().StartWith("pet_");
        body.GetProperty("credential").GetProperty("origins").EnumerateArray().Select(o => o.GetString()).Should().Equal("https://shop.example");

        // T9.2: a token opens its app's public routes (EmbedIsolationTests, PublicRouteTests) and is answered as any credential that is not valid on
        // a route of a workspace, from whatever origin.
        (await SendFromAsync(rig, "apps/plain/runs", token, "https://shop.example")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await SendFromAsync(rig, "apps/keyed/runs", token, "https://shop.example")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await SendFromAsync(rig, "apps/plain/runs", token, origin: null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await SendFromAsync(rig, "policy", token, "https://shop.example")).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "it reads nothing of the workspace");

        (await rig.SendAsync(HttpMethod.Post, "embed-tokens", ServerRig.Builder, new { app = plain, name = "x", origins = new[] { "shop.example/path" } })).Response.StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
    }

    private static async Task<HttpResponseMessage> SendFromAsync(ServerRig rig, string path, string token, string? origin)
    {
        var request = rig.Request(path == "policy" ? HttpMethod.Put : HttpMethod.Post, path, token, new { input = new { text = "x" }, wait = "PT5S" });
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        return await rig.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}

/// <summary>T4.7: <c>PUT /secrets/{name}</c> never echoes; no response, log line or audit record holds a value; and every route of the server, read
/// after a secret is written, answers without it.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Security")]
public sealed class SecretRouteTests(PostgreSqlFixture postgres)
{
    private const string Marker = "s3cr3t-marker-7f3a9c";

    [Fact]
    public async Task A_secret_is_written_once_and_never_read_back()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);

        var (put, body) = await rig.SendAsync(HttpMethod.Put, "secrets/orders-api", ServerRig.Admin, new { value = Marker, kind = "api-key", description = "The orders API" });
        var (rotated, again) = await rig.SendAsync(HttpMethod.Put, "secrets/orders-api", ServerRig.Admin, new { value = Marker + "-2" });

        put.StatusCode.Should().Be(HttpStatusCode.OK);
        body.GetRawText().Should().NotContain(Marker);
        body.GetProperty("kind").GetString().Should().Be("api-key");
        again.GetProperty("version").GetInt32().Should().Be(2);
        rotated.StatusCode.Should().Be(HttpStatusCode.OK);
        (await rig.SendAsync(HttpMethod.Get, "secrets", ServerRig.Builder)).Body.GetRawText().Should().Contain("orders-api").And.NotContain(Marker);

        (await rig.App.Services.GetRequiredService<ProtectedSecretStore>().ReadAsync(ServerRig.Acme, "orders-api", TestContext.Current.CancellationToken)).Should().Be(Marker + "-2");
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var stored = new NpgsqlCommand("SELECT protected FROM prism_studio.secret_values", connection);
        ((string)(await stored.ExecuteScalarAsync(TestContext.Current.CancellationToken))!).Should().NotContain(Marker);

        var audit = await rig.Agents.QueryAuditAsync(Auditor(), new AuditQuery(), TestContext.Current.CancellationToken);
        audit.Records.Select(r => r.Entry.Action).Should().Contain(["studio.secret.set", "studio.secret.rotated"]);
        JsonSerializer.Serialize(audit).Should().NotContain(Marker);
        rig.Logs.ToString().Should().NotContain(Marker);
    }

    [Fact]
    public async Task Only_an_administrator_writes_a_secret_and_its_name_is_checked()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);

        (await rig.SendAsync(HttpMethod.Put, "secrets/orders-api", ServerRig.Builder, new { value = Marker })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await rig.SendAsync(HttpMethod.Put, "secrets/Orders_API", ServerRig.Admin, new { value = Marker })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await rig.SendAsync(HttpMethod.Put, "secrets/orders-api", ServerRig.Admin, new { value = "" })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await rig.SendAsync(HttpMethod.Put, "secrets/orders-api", ServerRig.Admin, new { value = Marker })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await rig.SendAsync(HttpMethod.Delete, "secrets/orders-api", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await rig.SendAsync(HttpMethod.Delete, "secrets/orders-api", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task No_route_of_the_server_answers_with_a_secrets_value()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await rig.SendAsync(HttpMethod.Put, "secrets/orders-api", ServerRig.Admin, new { value = Marker });
        var routes = rig.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods.Contains("GET") == true)
            .Select(e => e.RoutePattern.RawText!)
            .Distinct()
            .ToList();
        routes.Should().Contain(r => r.Contains("secrets", StringComparison.Ordinal));

        foreach (var route in routes)
        {
            var path = System.Text.RegularExpressions.Regex.Replace(route.Replace("{workspace}", "acme", StringComparison.Ordinal), @"\{[^}]+\}", Guid.Empty.ToString());
            foreach (var key in new[] { ServerRig.Admin, ServerRig.OwnerKey, ServerRig.Builder })
            {
                using var response = await rig.Client.SendAsync(rig.Request(HttpMethod.Get, path, key), HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);

                // A stream of events (the inbox's) stays open and sends what happens from now on: nothing has happened, so it is left there.
                if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
                {
                    continue;
                }

                (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().NotContain(Marker, path);
            }
        }
    }

    [Fact]
    public async Task A_secret_that_a_webhook_an_outbound_webhook_or_a_channel_keeps_is_marked_and_is_its_owners_to_change()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var ct = TestContext.Current.CancellationToken;
        await rig.SendAsync(HttpMethod.Put, "secrets/orders-api", ServerRig.Admin, new { value = Marker });
        await Hooks.WebhookAsync(rig, "orders", new { security = "hmac" });
        var orders = await rig.AppIdAsync("orders");
        var (_, subscription) = await rig.SendAsync(HttpMethod.Post, "webhook-subscriptions", ServerRig.Admin,
            new { url = "https://hooks.example/studio", events = new[] { "studio.run.failed" }, description = "ERP" });
        var bot = (await Hooks.AppAsync(rig, "support-bot", Prism.Studio.Apps.AppKind.Channel)).Id;
        var (made, channel) = await rig.SendAsync(HttpMethod.Post, "channels", ServerRig.Admin,
            new { name = "Support on Telegram", platform = "telegram", app = bot, settings = new { botToken = "4242:" + "secret-token", apiBaseUrl = "https://telegram.example" } });
        made.StatusCode.Should().Be(HttpStatusCode.Created, channel.ToString());

        var (_, listed) = await rig.SendAsync(HttpMethod.Get, "secrets", ServerRig.Builder);
        var secrets = listed.EnumerateArray().ToDictionary(x => x.GetProperty("name").GetString()!);

        secrets.Should().HaveCount(4);
        secrets["orders-api"].TryGetProperty("managedBy", out _).Should().BeFalse("a person wrote it");
        var hook = secrets.Single(x => x.Key.StartsWith("webhook-", StringComparison.Ordinal));
        var managed = hook.Value.GetProperty("managedBy");
        (managed.GetProperty("kind").GetString(), managed.GetProperty("id").GetString(), managed.GetProperty("name").GetString(), managed.GetProperty("app").GetGuid())
            .Should().Be(("webhook", orders.ToString("D"), "orders", orders));
        var outbound = secrets.Single(x => x.Key.StartsWith("outbound-", StringComparison.Ordinal));
        managed = outbound.Value.GetProperty("managedBy");
        (managed.GetProperty("kind").GetString(), managed.GetProperty("id").GetString(), managed.GetProperty("name").GetString())
            .Should().Be(("webhook_subscription", subscription.GetProperty("id").GetString(), "ERP"));
        managed = secrets.Single(x => x.Key.StartsWith("channel-", StringComparison.Ordinal)).Value.GetProperty("managedBy");
        (managed.GetProperty("kind").GetString(), managed.GetProperty("id").GetString(), managed.GetProperty("name").GetString(), managed.GetProperty("app").GetGuid())
            .Should().Be(("channel", channel.GetProperty("id").GetString(), "Support on Telegram", bot));

        // Its owner changes it: the secrets' routes neither delete nor overwrite it while the owner exists.
        var (deleted, problem) = await rig.SendAsync(HttpMethod.Delete, $"secrets/{hook.Key}", ServerRig.Admin);
        deleted.StatusCode.Should().Be(HttpStatusCode.Conflict);
        problem.GetProperty("code").GetString().Should().Be(StudioErrors.CatalogueInUse);
        problem.GetProperty("detail").GetString().Should().Contain("the webhook of the app 'orders'");
        (await rig.SendAsync(HttpMethod.Put, $"secrets/{hook.Key}", ServerRig.Admin, new { value = Marker })).Response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await rig.SendAsync(HttpMethod.Delete, $"secrets/{outbound.Key}", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await rig.App.Services.GetRequiredService<ProtectedSecretStore>().ReadAsync(ServerRig.Acme, hook.Key, ct)).Should().NotBeNull().And.NotBe(Marker);

        // The owner deletes its secret with itself.
        (await rig.SendAsync(HttpMethod.Delete, "apps/orders/webhook", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await rig.SendAsync(HttpMethod.Get, "secrets", ServerRig.Builder)).Body.EnumerateArray().Select(x => x.GetProperty("name").GetString())
            .Should().NotContain(hook.Key);

        // A secret whose owner is gone without it is a person's to delete: it is no longer marked.
        await using (var connection = new NpgsqlConnection(rig.Owner))
        {
            await connection.OpenAsync(ct);
            await using var gone = new NpgsqlCommand("DELETE FROM prism_studio.webhook_subscriptions", connection);
            await gone.ExecuteNonQueryAsync(ct);
        }

        (await rig.SendAsync(HttpMethod.Get, "secrets", ServerRig.Builder)).Body.EnumerateArray().Single(x => x.GetProperty("name").GetString() == outbound.Key)
            .TryGetProperty("managedBy", out _).Should().BeFalse();
        (await rig.SendAsync(HttpMethod.Delete, $"secrets/{outbound.Key}", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private static Principal Auditor() => new Principal(ServerRig.Acme, "user:ada", PrincipalKind.User).WithPermissions(["audit.read"]);
}

/// <summary>T4.7: the public keys of service tokens are published to anyone.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class JwksRouteTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task The_keys_are_published_without_a_credential()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await rig.App.Services.GetRequiredService<Infrastructure.Security.IServiceTokenSource>().MintAsync(
            new Principal(ServerRig.Acme, "user:ana", PrincipalKind.User), "prism-rag", TestContext.Current.CancellationToken);

        var response = await rig.Client.GetAsync(new Uri("/.well-known/jwks.json", UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var keys = (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("keys");
        keys.EnumerateArray().Should().ContainSingle().Which.GetProperty("kty").GetString().Should().Be("EC");
        keys[0].TryGetProperty("d", out _).Should().BeFalse("the private part is never published");
    }
}
