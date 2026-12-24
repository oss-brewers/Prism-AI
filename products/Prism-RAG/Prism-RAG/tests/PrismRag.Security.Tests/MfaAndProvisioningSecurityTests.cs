using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.TestHost;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Security.Tests;

/// <summary>
/// The authorization matrix and the isolation suite over the routes of WP-10.1, generated from the routes of the running
/// API host: every SCIM route admits a provisioning token and nothing else, and the token opens no other route; and in
/// a workspace that requires a second factor (FR-ID-005), a member without one reaches no route that declares a
/// permission, whatever the resource, while their own profile still answers.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed partial class MfaAndProvisioningSecurityTests(PostgresFixture server) : IAsyncLifetime
{
    private SecurityHost _host = null!;
    private Caller _administrator = null!;
    private Caller _owner = null!;
    private Caller _member = null!;
    private Caller _anonymous = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await SecurityHost.StartAsync(server);
        _administrator = await _host.AdministratorAsync();
        _owner = await _host.SignUpAsync("owner");
        _member = await _host.SignUpAsync("member");
        _anonymous = await _host.AnonymousAsync();
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Provisioning_routes__admit_a_provisioning_token__and_no_session_key_or_anonymous_caller()
    {
        var routes = _host.Routes.Where(route => route.Security is ProvisioningEndpoint).ToList();
        var token = await ScimTokenAsync();
        var team = await SecurityHost.TeamAsync(_owner, "Team");
        var key = await _host.KeyAsync(_owner, team, "admin");
        using var provider = _host.App.GetTestClient();
        provider.BaseAddress = new Uri("https://localhost");
        provider.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var failures = new List<string>();

        routes.Should().HaveCountGreaterThanOrEqualTo(15, "users, groups and the discovery resources");
        foreach (var route in routes)
        {
            foreach (var method in route.Methods)
            {
                var path = RouteValue().Replace(route.Pattern, _ => UserId.New().ToString());
                foreach (var (name, caller) in new[] { ("anonymous", _anonymous), ("a session", _owner), ("the administrator's session", _administrator), ("an API key", key) })
                {
                    using var refused = await caller.SendAsync(new HttpMethod(method), path);
                    if (refused.StatusCode != HttpStatusCode.Unauthorized)
                    {
                        failures.Add($"{method} {route.Pattern} as {name}: expected 401, got {(int)refused.StatusCode}");
                    }
                }

                using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = method is "GET" or "DELETE" ? null : new StringContent("{}", System.Text.Encoding.UTF8, "application/scim+json") };
                using var admitted = await provider.SendAsync(request, Cancellation);
                if (admitted.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    failures.Add($"{method} {route.Pattern} with the provisioning token: got {(int)admitted.StatusCode}");
                }
            }
        }

        failures.Should().BeEmpty();
    }

    [Fact]
    public async Task A_provisioning_token__opens_no_route_but_the_SCIM_ones()
    {
        var token = await ScimTokenAsync();
        using var provider = _host.App.GetTestClient();
        provider.BaseAddress = new Uri("https://localhost");
        provider.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var failures = new List<string>();

        foreach (var route in _host.Routes.Where(route => route.Security is SignedInEndpoint or PermissionEndpoint or PlatformAdminEndpoint))
        {
            foreach (var method in route.Methods)
            {
                var path = RouteValue().Replace(route.Pattern, match => match.Value.Contains(":int", StringComparison.Ordinal) ? "1" : Guid.Empty.ToString());
                using var request = new HttpRequestMessage(new HttpMethod(method), path);
                using var answer = await provider.SendAsync(request, Cancellation);

                // A route whose placeholders the filler cannot satisfy is not matched at all (404 without a code).
                var unmatched = answer.StatusCode == HttpStatusCode.NotFound && await SecurityHost.CodeOfAsync(answer) is null;
                if (answer.StatusCode != HttpStatusCode.Unauthorized && !unmatched)
                {
                    failures.Add($"{method} {route.Pattern}: expected 401, got {(int)answer.StatusCode}");
                }
            }
        }

        failures.Should().BeEmpty();
    }

    [Fact]
    public async Task In_a_workspace_that_requires_a_second_factor__a_member_without_one_reaches_no_permission_route()
    {
        await EnrolAsync(_owner);
        var team = await SecurityHost.TeamAsync(_owner, "Guarded", (_member, "admin"));
        var key = await _host.KeyAsync(_member, team, "admin", "datasets:write", "chat:use", "agents:run");
        (await _owner.SendAsync(HttpMethod.Put, $"/api/v1/workspaces/{team}/mfa-policy", new WorkspaceMfaPolicyRequest(true))).StatusCode.Should().Be(HttpStatusCode.OK);
        var failures = new List<string>();

        foreach (var route in _host.Routes.Where(route => route.Security is PermissionEndpoint))
        {
            foreach (var method in route.Methods)
            {
                var path = RouteValue().Replace(route.Pattern, match => match.Groups["name"].Value == "workspaceId" ? team.ToString() : match.Value.Contains(":int", StringComparison.Ordinal) ? "1" : Guid.Empty.ToString());
                foreach (var (name, caller) in new[] { ("the member", _member), ("the member's key", key) })
                {
                    using var answer = await caller.SendAsync(new HttpMethod(method), path, workspace: team);
                    var code = await SecurityHost.CodeOfAsync(answer);
                    if (answer.StatusCode != HttpStatusCode.Forbidden || code != WorkspaceErrorCodes.MfaRequired)
                    {
                        failures.Add($"{method} {route.Pattern} as {name}: expected 403 {WorkspaceErrorCodes.MfaRequired}, got {(int)answer.StatusCode} {code}");
                    }
                }
            }
        }

        // The member's own account still answers while the workspace is named, so that they can set a second factor up.
        using var profile = await _member.SendAsync(HttpMethod.Get, "/api/v1/me/mfa", workspace: team);
        using var listed = await _member.SendAsync(HttpMethod.Get, "/api/v1/workspaces", workspace: team);

        failures.Should().BeEmpty();
        profile.StatusCode.Should().Be(HttpStatusCode.OK);
        listed.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Setting_up_a_second_factor__lets_the_member_in_again_on_the_same_session()
    {
        await EnrolAsync(_owner);
        var team = await SecurityHost.TeamAsync(_owner, "Guarded", (_member, "viewer"));
        (await _owner.SendAsync(HttpMethod.Put, $"/api/v1/workspaces/{team}/mfa-policy", new WorkspaceMfaPolicyRequest(true))).StatusCode.Should().Be(HttpStatusCode.OK);

        using var blocked = await _member.SendAsync(HttpMethod.Get, $"/api/v1/workspaces/{team}/members", workspace: team);
        await EnrolAsync(_member);
        using var admitted = await _member.SendAsync(HttpMethod.Get, $"/api/v1/workspaces/{team}/members", workspace: team);

        blocked.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        admitted.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task<string> ScimTokenAsync()
    {
        using var created = await _administrator.SendAsync(HttpMethod.Post, "/api/v1/admin/scim/tokens", new { name = "matrix" });
        using var document = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Cancellation));
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        return document.RootElement.GetProperty("secret").GetString()!;
    }

    // Sets up an authenticator app through the routes, with the code of the secret it answers.
    private static async Task EnrolAsync(Caller caller)
    {
        using var begun = await caller.SendAsync(HttpMethod.Post, "/api/v1/me/mfa/totp");
        using var document = JsonDocument.Parse(await begun.Content.ReadAsStringAsync(Cancellation));
        begun.StatusCode.Should().Be(HttpStatusCode.OK);
        var secret = Base32(document.RootElement.GetProperty("secret").GetString()!);
        using var confirmed = await caller.SendAsync(HttpMethod.Post, "/api/v1/me/mfa/totp/confirm", new { code = Code(secret, TimeProvider.System.GetUtcNow().ToUnixTimeSeconds() / 30) });
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync(Cancellation));
        await caller.RefreshAntiforgeryAsync();
    }

    // RFC 6238 over RFC 4226, as an authenticator app computes it.
    private static string Code(byte[] secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = HMACSHA1.HashData(secret, counter);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    private static byte[] Base32(string text)
    {
        const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var character in text)
        {
            buffer = (buffer << 5) | Alphabet.IndexOf(character, StringComparison.Ordinal);
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }

        return [.. bytes];
    }

    [GeneratedRegex(@"\{\*{0,2}(?<name>\w+)(:[^}]*)?\}")]
    private static partial Regex RouteValue();
}
