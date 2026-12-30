using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Credentials;

namespace Prism.Studio.Server.Tests;

/// <summary>L08, sections 1.2, 2 and 3: an API key reaches the routes open to keys, within the permissions of its scope and what the member who
/// made it still holds, and nothing else of a workspace; and a workspace that is not active serves no key and no embed token, on any route.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Security")]
public sealed class KeyScopeTests(PostgreSqlFixture postgres)
{
    private static readonly object Start = new { input = new { text = "x" }, wait = "PT5S" };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> KeyAsync(ServerRig rig, params string[] permissions)
    {
        var (made, body) = await rig.SendAsync(HttpMethod.Post, "keys", ServerRig.Admin, new { name = "ci", permissions });
        made.StatusCode.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("value").GetString()!;
    }

    private static async Task<HttpStatusCode> StatusAsync(ServerRig rig, HttpMethod method, string path, string key, object? body = null) =>
        (await rig.SendAsync(method, path, key, body)).Response.StatusCode;

    private static void Forbidden((HttpResponseMessage Response, JsonElement Body) answer, string because)
    {
        answer.Response.StatusCode.Should().Be(HttpStatusCode.Forbidden, because);
        answer.Body.GetProperty("code").GetString().Should().Be(StudioErrors.AuthForbidden);
    }

    [Fact]
    public async Task A_key_made_without_permissions_uses_its_apps_and_reads_their_runs_and_reaches_nothing_else()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var key = await KeyAsync(rig);

        var (started, run) = await rig.SendAsync(HttpMethod.Post, "apps/keyed/runs", key, Start);
        started.StatusCode.Should().Be(HttpStatusCode.OK, run.ToString());
        var id = run.GetProperty("run").GetProperty("id").GetString();
        (await StatusAsync(rig, HttpMethod.Get, $"runs/{id}", key)).Should().Be(HttpStatusCode.OK);
        (await StatusAsync(rig, HttpMethod.Get, "runs", key)).Should().Be(HttpStatusCode.OK);
        (await rig.SendAsync(HttpMethod.Get, "apps", key)).Body.GetProperty("items").EnumerateArray().Select(a => a.GetProperty("slug").GetString())
            .Should().Equal(["keyed"], "a key lists the apps it may run");

        foreach (var (method, path) in new[]
                 {
                     (HttpMethod.Get, "policy"), (HttpMethod.Get, "solutions"), (HttpMethod.Get, "secrets"), (HttpMethod.Get, "members"), (HttpMethod.Get, "gallery"),
                     (HttpMethod.Get, "audit"), (HttpMethod.Get, "search?q=keyed"), (HttpMethod.Post, "package:export"), (HttpMethod.Get, ""),
                 })
        {
            Forbidden(await rig.SendAsync(method, path, key), $"{method} {path} is not open to keys");
        }
    }

    [Fact]
    public async Task A_key_does_only_what_the_permissions_of_its_scope_open()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var reader = await KeyAsync(rig, "readRuns");
        var user = await KeyAsync(rig, "UseApps");
        var id = (await rig.SendAsync(HttpMethod.Post, "apps/keyed/runs", user, Start)).Body.GetProperty("run").GetProperty("id").GetString();

        var refused = await rig.SendAsync(HttpMethod.Post, "apps/keyed/runs", reader, Start);
        Forbidden(refused, "its scope reads runs and does not use apps");
        refused.Body.GetProperty("detail").GetString().Should().Contain("useApps");
        (await StatusAsync(rig, HttpMethod.Get, "runs", reader)).Should().Be(HttpStatusCode.OK);
        (await StatusAsync(rig, HttpMethod.Get, $"runs/{id}", reader)).Should().Be(HttpStatusCode.OK);
        (await StatusAsync(rig, HttpMethod.Get, $"runs/{id}/trace", reader)).Should().Be(HttpStatusCode.OK);

        (await StatusAsync(rig, HttpMethod.Get, $"runs/{id}", user)).Should().Be(HttpStatusCode.OK, "a key that uses an app follows the run it started");
        Forbidden(await rig.SendAsync(HttpMethod.Get, "runs", user), "its scope does not read the runs of its apps");
        Forbidden(await rig.SendAsync(HttpMethod.Get, $"runs/{id}/trace", user), "its scope does not read the runs of its apps");

        var (_, listed) = await rig.SendAsync(HttpMethod.Get, "keys", ServerRig.Admin);
        listed.EnumerateArray().Select(k => string.Join(',', k.GetProperty("permissions").EnumerateArray().Select(p => p.GetString())))
            .Should().BeEquivalentTo(["readRuns", "useApps"], "a scope is kept by the names of its permissions");
    }

    [Fact]
    public async Task The_open_ai_form_needs_a_scope_that_uses_apps()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await OpenAiRig.AppAsync(rig, "helper", new FakeAgent("support--helper", "v1") { Output = "It shipped." });
        var reader = await KeyAsync(rig, "readRuns");
        var body = new { model = "app/helper", messages = new[] { new { role = "user", content = "x" } } };

        var (refused, text) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", body, reader);
        var (answered, _) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", body, await KeyAsync(rig));

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        JsonElement.Parse(text).GetProperty("error").GetProperty("code").GetString().Should().Be(StudioErrors.AuthForbidden);
        answered.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_scope_names_permissions_and_no_more_than_its_maker_holds()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);

        var (unknown, problem) = await rig.SendAsync(HttpMethod.Post, "keys", ServerRig.Admin, new { name = "ci", permissions = new[] { "useApps", "flyToTheMoon" } });
        var (beyond, _) = await rig.SendAsync(HttpMethod.Post, "keys", ServerRig.Admin, new { name = "ci", permissions = new[] { "deleteWorkspace" } });
        var (owners, _) = await rig.SendAsync(HttpMethod.Post, "keys", ServerRig.OwnerKey, new { name = "ci", permissions = new[] { "deleteWorkspace" } });
        var (number, _) = await rig.SendAsync(HttpMethod.Post, "keys", ServerRig.Admin, new { name = "ci", permissions = new[] { "1" } });

        unknown.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        problem.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("permissions");
        beyond.StatusCode.Should().Be(HttpStatusCode.Forbidden, "an administrator does not delete the workspace, so no key of theirs is scoped to");
        owners.StatusCode.Should().Be(HttpStatusCode.Created, "the owner holds it; no route opens it to a key all the same");
        number.StatusCode.Should().Be(HttpStatusCode.BadRequest, "a permission is named, never numbered");
    }

    [Fact]
    public async Task A_key_holds_no_more_than_the_member_who_made_it_still_does()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var maker = Guid.CreateVersion7();
        await MemberAsync(rig, maker, "admin");
        var store = rig.App.Services.GetRequiredService<CredentialStore>();
        var key = (await store.CreateKeyAsync(ServerRig.Acme, "ci", [], [], null, $"user:{maker:D}", Ct)).Value;

        (await StatusAsync(rig, HttpMethod.Post, "apps/keyed/runs", key, Start)).Should().Be(HttpStatusCode.OK);
        (await StatusAsync(rig, HttpMethod.Get, "runs", key)).Should().Be(HttpStatusCode.OK);

        await MemberAsync(rig, maker, "viewer");
        (await StatusAsync(rig, HttpMethod.Post, "apps/keyed/runs", key, Start)).Should().Be(HttpStatusCode.OK, "a viewer uses apps");
        Forbidden(await rig.SendAsync(HttpMethod.Get, "runs", key), "a viewer does not read the runs of apps, so the key they made no longer does");

        await MemberAsync(rig, maker, role: null);
        Forbidden(await rig.SendAsync(HttpMethod.Post, "apps/keyed/runs", key, Start), "its maker is no longer a member");

        var resolved = await store.ResolveAsync(ServerRig.Acme, key, null, Ct);
        resolved.Value!.CappedBy.Should().Be(maker);
        resolved.Value.EffectivePermissions.Should().BeEmpty();
    }

    [Fact]
    public void Every_route_named_open_to_keys_is_a_route_of_a_workspace()
    {
        using var app = ServerRig.Build("Host=localhost;Database=none", ephemeralKeys: true);
        var named = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/v1/workspaces/{workspace}", StringComparison.Ordinal))
            .Select(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName).OfType<string>().ToHashSet(StringComparer.Ordinal);

        KeyRoutes.Names.Should().BeSubsetOf(named, "a name that matches no route opens nothing, and hides a route that was renamed");
        KeyRoutes.Of("PutSecret").Should().BeNull();
        KeyRoutes.Of("StartRun").Should().Equal(Permission.UseApps);
    }

    [Theory]
    [InlineData("suspended")]
    [InlineData("deleting")]
    [InlineData("provisioning")]
    public async Task A_workspace_that_is_not_active_serves_no_key_and_no_embed_token(string state)
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var key = await KeyAsync(rig);
        var chat = await PublicRig.ChatAppAsync(rig, "help", "support--plain");
        var visitor = new Visitor(rig, await PublicRig.TokenAsync(rig, chat.Id));
        (await StatusAsync(rig, HttpMethod.Get, "runs", key)).Should().Be(HttpStatusCode.OK);
        (await visitor.SendAsync(HttpMethod.Get, string.Empty)).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        await rig.WorkspaceAsync(state);

        foreach (var (method, path) in new[] { (HttpMethod.Get, "runs"), (HttpMethod.Get, "apps"), (HttpMethod.Post, "apps/keyed/runs"), (HttpMethod.Get, "policy") })
        {
            var (response, problem) = await rig.SendAsync(method, path, key, method == HttpMethod.Post ? Start : null);
            response.StatusCode.Should().Be(HttpStatusCode.Conflict, $"{method} {path}");
            problem.GetProperty("code").GetString().Should().Be(StudioErrors.WorkspaceNotActive);
            problem.GetProperty("detail").GetString().Should().Be($"The workspace is {state}.", "the answer a member's session gets");
        }

        var (form, text) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", new { model = "app/keyed", messages = new[] { new { role = "user", content = "x" } } }, key);
        form.StatusCode.Should().Be(HttpStatusCode.Conflict);
        JsonElement.Parse(text).GetProperty("error").GetProperty("code").GetString().Should().Be(StudioErrors.WorkspaceNotActive);

        // An embed token of a workspace that is not active is no token at all, on every public route: a visitor learns nothing of the workspace.
        foreach (var rest in new[] { string.Empty, "/sessions", "/search?q=x" })
        {
            var (response, problem) = await visitor.SendAsync(HttpMethod.Get, rest);
            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, $"GET public{rest}");
            problem.GetProperty("code").GetString().Should().Be(StudioErrors.AuthRequired);
        }

        var (turn, refusal) = await visitor.SendAsync(HttpMethod.Post, "/messages", new { text = "Hello" });
        turn.StatusCode.Should().Be(HttpStatusCode.Unauthorized, refusal.ToString());

        (await StatusAsync(rig, HttpMethod.Get, "runs", "psk_000000000000_" + new string('a', 43))).Should().Be(HttpStatusCode.Unauthorized,
            "a credential that is not valid learns nothing of the workspace's state");

        await rig.WorkspaceAsync("active");
        (await StatusAsync(rig, HttpMethod.Get, "runs", key)).Should().Be(HttpStatusCode.OK);
        (await visitor.SendAsync(HttpMethod.Get, string.Empty)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // A member of acme in a role, or no member at all.
    private static async Task MemberAsync(ServerRig rig, Guid user, string? role)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(role is null
            ? "DELETE FROM prism_studio.workspace_members WHERE workspace_id = 'acme' AND user_id = @u"
            : """
              INSERT INTO prism_studio.workspace_members (workspace_id, user_id, role, joined_at) VALUES ('acme', @u, @r, now())
              ON CONFLICT (workspace_id, user_id) DO UPDATE SET role = EXCLUDED.role
              """, connection);
        command.Parameters.AddWithValue("u", user);
        if (role is not null)
        {
            command.Parameters.AddWithValue("r", role);
        }

        await command.ExecuteNonQueryAsync(Ct);
    }
}
