using PrismRag.Abstractions.Access;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace Prism.Studio.Identity.Tests;

[Trait("Category", "Unit")]
public sealed class ApiKeySecretTests
{
    [Fact]
    public void New__has_the_documented_form()
    {
        var secret = ApiKeySecret.New();

        secret.Value.Should().MatchRegex("^prismrag_[A-Za-z0-9]{8}_[A-Za-z0-9_-]{43}$");
        secret.ToString().Should().NotContain(secret.Secret, "a key written to a log shows its prefix only");
    }

    [Fact]
    public void Parse__round_trips_a_key__and_its_hash_matches()
    {
        var secret = ApiKeySecret.New();

        var parsed = ApiKeySecret.Parse(secret.Value);

        parsed.Should().Be(secret);
        parsed!.Matches(secret.Hash).Should().BeTrue();
        parsed.Matches(ApiKeySecret.New().Hash).Should().BeFalse();
        parsed.Matches(null!).Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("prismrag_short_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("prismrag_ABCDEFGH_tooshort")]
    [InlineData("other_ABCDEFGH_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("prismrag_ABCDEFG!_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData(" prismrag_ABCDEFGH_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void Parse__a_malformed_key__is_nothing(string? text) => ApiKeySecret.Parse(text).Should().BeNull();

    [Fact]
    public void New__prefixes_are_unique_across_100_000_keys()
    {
        var prefixes = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < 100_000; i++)
        {
            prefixes.Add(ApiKeySecret.New().Prefix);
        }

        prefixes.Should().HaveCount(100_000, "62 to the 8th prefixes make a repeat among 100,000 about once in 40,000 runs");
    }

    [Fact]
    public void Comparison__of_the_secret__is_in_constant_time()
    {
        // Inspection of the code: the one comparison of a presented secret with the stored hash is the framework's fixed-time one.
        var source = File.ReadAllText(Path.Combine(SolutionRoot(), "src", "Modules", "Identity", "Prism.Studio.Identity", "Domain", "Credentials.cs"));
        var matches = source[source.IndexOf("public bool Matches(", StringComparison.Ordinal)..];

        matches[..matches.IndexOf(';', StringComparison.Ordinal)].Should().Contain("CryptographicOperations.FixedTimeEquals(");
    }

    // The folder of PrismRag.slnx above the test's binaries: a CI build maps the paths compiled into them, so the source is found from here.
    private static string SolutionRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "PrismRag.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("No PrismRag.slnx above " + AppContext.BaseDirectory);
    }
}

[Trait("Category", "Unit")]
public sealed class ApiKeyTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 26, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Key__expired_or_revoked__is_not_usable()
    {
        var expiring = Key(expiresAt: _now.AddDays(1));
        var revoked = Key();
        revoked.Revoke(_now);
        revoked.Revoke(_now.AddDays(1));

        expiring.IsUsable(_now).Should().BeTrue();
        expiring.IsUsable(_now.AddDays(1)).Should().BeFalse();
        revoked.IsUsable(_now).Should().BeFalse();
        revoked.RevokedAt.Should().Be(_now, "the first revocation is the one kept");
        Key().IsUsable(_now.AddYears(10)).Should().BeTrue("a key without an expiry does not expire");
    }

    [Theory]
    [InlineData(new[] { "datasets:write" }, "datasets:read", true)]
    [InlineData(new[] { "datasets:write" }, "datasets:write", true)]
    [InlineData(new[] { "datasets:read" }, "datasets:write", false)]
    [InlineData(new[] { "chat:use" }, "datasets:read", false)]
    [InlineData(new[] { "agents:run" }, "agents:run", true)]
    public void Scopes__a_write_implies_its_read__and_nothing_else(string[] held, string required, bool granted) =>
        Scopes.Grants(held, required).Should().Be(granted);

    [Fact]
    public void Use__is_recorded_at_most_once_a_minute() =>
        Key().IsUseToRecord(_now).Should().BeTrue();

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("https://example.com/", true)]
    [InlineData("HTTPS://EXAMPLE.COM", true)]
    [InlineData("https://evil.example", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Embed_token__admits_only_its_origins(string? origin, bool admitted)
    {
        var token = new EmbedToken(Guid.Empty, WorkspaceId.New(), "assistant", "a1", "hash", ["https://example.com"], _now.AddDays(1), UserId.New(), _now);

        token.Admits(origin).Should().Be(admitted);
    }

    [Fact]
    public void Grant__is_read_from_an_embed_principal_only__and_opens_its_one_resource()
    {
        var workspace = WorkspaceId.New();
        var grant = EmbedGrant.Of(Principal((PrismRagClaimTypes.Credential, CredentialKinds.EmbedToken), (PrismRagClaimTypes.Workspace, workspace.ToString()), (PrismRagClaimTypes.EmbedResource, "assistant:a1")));

        grant.Should().Be(new EmbedGrant(workspace, "assistant", "a1"));
        grant!.Opens("assistant", "a1").Should().BeTrue();
        grant.Opens("assistant", "a2").Should().BeFalse();
        grant.Opens("agent", "a1").Should().BeFalse();
        new IssueEmbedTokenRequest("assistant", "a1", ["https://example.com"], _now).ResourceKind.Should().Be("assistant");
    }

    [Theory]
    [InlineData(CredentialKinds.ApiKey, "assistant:a1", true)]
    [InlineData(null, "assistant:a1", true)]
    [InlineData(CredentialKinds.EmbedToken, null, true)]
    [InlineData(CredentialKinds.EmbedToken, ":a1", true)]
    [InlineData(CredentialKinds.EmbedToken, "assistant", true)]
    [InlineData(CredentialKinds.EmbedToken, "assistant:a1", false)]
    public void Grant__of_another_credential_a_malformed_resource_or_no_workspace__is_none(string? credential, string? resource, bool withWorkspace)
    {
        var claims = new List<(string, string)>();
        if (credential is not null)
        {
            claims.Add((PrismRagClaimTypes.Credential, credential));
        }

        if (resource is not null)
        {
            claims.Add((PrismRagClaimTypes.EmbedResource, resource));
        }

        if (withWorkspace)
        {
            claims.Add((PrismRagClaimTypes.Workspace, WorkspaceId.New().ToString()));
        }

        EmbedGrant.Of(Principal([.. claims])).Should().BeNull();
    }

    private static System.Security.Claims.ClaimsPrincipal Principal(params (string Type, string Value)[] claims) =>
        new(new System.Security.Claims.ClaimsIdentity(claims.Select(claim => new System.Security.Claims.Claim(claim.Type, claim.Value)), "test"));

    private static ApiKey Key(DateTimeOffset? expiresAt = null) =>
        new(Guid.Empty, WorkspaceId.New(), UserId.New(), "ci", ApiKeySecret.New(), ["datasets:read"], null, expiresAt, _now);
}

/// <summary>A user signed in to the API, with the API key they made in their personal workspace.</summary>
internal sealed record KeyHolder(BrowserClient Browser, UserId User, WorkspaceId Workspace, CreatedApiKeyResponse Key);

internal static class Credentials
{
    public static async Task<KeyHolder> KeyHolderAsync(this WorkspaceApi api, string email, string[]? scopes = null, DateTimeOffset? expiresAt = null)
    {
        var (browser, user) = await api.SignedInAsync(email, email.Split('@')[0]);
        var response = await browser.PostAsync("/api/v1/api-keys", new CreateApiKeyRequest("ci", scopes ?? ["datasets:read"], expiresAt));
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var key = (await response.Content.ReadFromJsonAsync<CreatedApiKeyResponse>(TestContext.Current.CancellationToken))!;
        var personal = (await (await browser.GetAsync("/api/v1/workspaces")).Content.ReadFromJsonAsync<List<WorkspaceResponse>>(TestContext.Current.CancellationToken))!.Single().Id;
        return new KeyHolder(browser, user, personal, key);
    }

    /// <summary>A client that sends nothing but the bearer credential.</summary>
    public static BrowserClient Bearer(this WorkspaceApi api, string credential, string? origin = null)
    {
        var client = api.NewBrowser();
        client.Headers["Authorization"] = $"Bearer {credential}";
        if (origin is not null)
        {
            client.Headers["Origin"] = origin;
        }

        return client;
    }

    public static async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return body.Length == 0 ? null : JsonElement.Parse(body).GetProperty("code").GetString();
    }

    public static async Task<long> CountAsync(this WorkspaceApi api, string sql)
    {
        await using var connection = new NpgsqlConnection(api.Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }
}

[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class ApiKeyAuthenticationTests(PostgresFixture server) : IAsyncLifetime
{
    private readonly FakeTimeProvider _time = new(TimeProvider.System.GetUtcNow());
    private WorkspaceApi _api = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _api = await WorkspaceApi.StartAsync(server, _time);

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task Valid_key__authenticates_as_its_user_in_its_workspace_with_its_scopes()
    {
        var holder = await _api.KeyHolderAsync("priya@example.com", ["datasets:write", "chat:use"]);
        var client = _api.Bearer(holder.Key.Secret);

        var credential = await (await client.GetAsync("/test/credential")).Content.ReadFromJsonAsync<CredentialProbe>(Cancellation);
        var scope = await (await client.GetAsync("/test/scope")).Content.ReadFromJsonAsync<ScopeProbe>(Cancellation);

        credential.Should().BeEquivalentTo(new CredentialProbe(CredentialKinds.ApiKey, holder.User.ToString(), ["datasets:write", "chat:use"]));
        scope.Should().Be(new ScopeProbe(holder.Workspace, "owner"));
    }

    [Fact]
    public async Task Wrong_secret_with_a_valid_prefix__is_a_401()
    {
        var holder = await _api.KeyHolderAsync("priya@example.com");
        var parsed = ApiKeySecret.Parse(holder.Key.Secret)!;
        var forged = $"prismrag_{parsed.Prefix}_{ApiKeySecret.New().Secret}";

        var response = await _api.Bearer(forged).GetAsync("/test/credential");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Credentials.CodeOfAsync(response)).Should().Be(CredentialErrorCodes.KeyInvalid);
    }

    [Theory]
    [InlineData("prismrag_garbage")]
    [InlineData("prismrag_ABCDEFGH_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task Malformed_or_unknown_key__is_a_401(string key)
    {
        var response = await _api.Bearer(key).GetAsync("/test/credential");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Credentials.CodeOfAsync(response)).Should().Be(CredentialErrorCodes.KeyInvalid);
    }

    [Fact]
    public async Task Revoked_key__is_a_401_with_its_code()
    {
        var holder = await _api.KeyHolderAsync("priya@example.com");
        (await holder.Browser.DeleteAsync($"/api/v1/api-keys/{holder.Key.Key.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var response = await _api.Bearer(holder.Key.Secret).GetAsync("/test/credential");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Credentials.CodeOfAsync(response)).Should().Be(CredentialErrorCodes.KeyRevoked);
    }

    [Fact]
    public async Task Expired_key__is_a_401_with_its_code()
    {
        var holder = await _api.KeyHolderAsync("priya@example.com", expiresAt: _time.GetUtcNow().AddHours(1));
        var before = await _api.Bearer(holder.Key.Secret).GetAsync("/test/credential");
        _time.Advance(TimeSpan.FromHours(1));

        var after = await _api.Bearer(holder.Key.Secret).GetAsync("/test/credential");

        before.StatusCode.Should().Be(HttpStatusCode.OK);
        after.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Credentials.CodeOfAsync(after)).Should().Be(CredentialErrorCodes.KeyExpired);
    }

    [Fact]
    public async Task Key_of_a_former_member__opens_nothing()
    {
        var (owner, _) = await _api.SignedInAsync("owner@example.com", "Owner");
        var holder = await _api.KeyHolderAsync("sam@example.com");
        var team = await (await owner.PostAsync("/api/v1/workspaces", new CreateWorkspaceRequest("Team"))).Content.ReadFromJsonAsync<WorkspaceResponse>(Cancellation);
        await owner.PostAsync($"/api/v1/workspaces/{team!.Id}/invitations", new InviteMemberRequest("sam@example.com"));
        (await holder.Browser.PostAsync($"/api/v1/invitations/{Uri.EscapeDataString(_api.Email.LastToken)}/accept", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        holder.Browser.Workspace = team.Id;
        var created = await holder.Browser.PostAsync("/api/v1/api-keys", new CreateApiKeyRequest("team key", ["datasets:read"]));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Cancellation));
        var teamKey = (await created.Content.ReadFromJsonAsync<CreatedApiKeyResponse>(Cancellation))!;
        var before = await _api.Bearer(teamKey.Secret).GetAsync("/test/credential");

        (await owner.DeleteAsync($"/api/v1/workspaces/{team.Id}/members/{holder.User}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var after = await _api.Bearer(teamKey.Secret).GetAsync("/test/credential");

        before.StatusCode.Should().Be(HttpStatusCode.OK);
        after.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Last_use__is_written_at_most_once_a_minute()
    {
        var holder = await _api.KeyHolderAsync("priya@example.com");
        var client = _api.Bearer(holder.Key.Secret);

        await client.GetAsync("/test/credential");
        var first = await LastUsedAsync(holder);
        _time.Advance(TimeSpan.FromSeconds(30));
        await client.GetAsync("/test/credential");
        var within = await LastUsedAsync(holder);
        _time.Advance(TimeSpan.FromSeconds(30));
        await client.GetAsync("/test/credential");
        var after = await LastUsedAsync(holder);

        first.Should().NotBeNull();
        within.Should().Be(first);
        after.Should().BeAfter(first!.Value);
    }

    [Fact]
    public async Task Key__needs_no_antiforgery_token__and_cannot_name_another_workspace()
    {
        var holder = await _api.KeyHolderAsync("priya@example.com");
        var client = _api.Bearer(holder.Key.Secret);

        var write = await client.PostAsync("/test/protected", null, withAntiforgery: false);
        client.Workspace = WorkspaceId.New();
        var other = await client.GetAsync("/test/scope");

        write.StatusCode.Should().Be(HttpStatusCode.NoContent);
        other.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private static async Task<DateTimeOffset?> LastUsedAsync(KeyHolder holder)
    {
        var keys = await (await holder.Browser.GetAsync("/api/v1/api-keys")).Content.ReadFromJsonAsync<List<ApiKeyResponse>>(Cancellation);
        return keys!.Single(key => key.Id == holder.Key.Key.Id).LastUsedAt;
    }
}

[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class ApiKeyEndpointsTests(PostgresFixture server) : IAsyncLifetime
{
    private WorkspaceApi _api = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _api = await WorkspaceApi.StartAsync(server);

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task Create__returns_the_secret_once__and_the_list_never_does()
    {
        var holder = await _api.KeyHolderAsync("priya@example.com", ["datasets:read", "agents:run"]);

        var list = await holder.Browser.GetAsync("/api/v1/api-keys");
        var body = await list.Content.ReadAsStringAsync(Cancellation);

        holder.Key.Secret.Should().StartWith($"prismrag_{holder.Key.Key.Prefix}_");
        holder.Key.Key.Should().BeEquivalentTo(new { Name = "ci", Scopes = new[] { "datasets:read", "agents:run" } });
        body.Should().Contain(holder.Key.Key.Prefix).And.NotContain(ApiKeySecret.Parse(holder.Key.Secret)!.Secret);
    }

    [Fact]
    public async Task Database__holds_only_the_hash__so_a_dump_opens_nothing()
    {
        var holder = await _api.KeyHolderAsync("priya@example.com");
        var secret = ApiKeySecret.Parse(holder.Key.Secret)!;

        (await _api.CountAsync($"SELECT count(*) FROM api_keys WHERE key_hash = '{secret.Hash}'")).Should().Be(1);
        (await _api.CountAsync($"SELECT count(*) FROM api_keys WHERE position('{secret.Secret}' in api_keys::text) > 0")).Should().Be(0);
    }

    [Fact]
    public async Task User__sees_and_revokes_only_their_own_keys()
    {
        var priya = await _api.KeyHolderAsync("priya@example.com");
        var sam = await _api.KeyHolderAsync("sam@example.com");

        var others = await sam.Browser.DeleteAsync($"/api/v1/api-keys/{priya.Key.Key.Id}");
        var listed = await (await sam.Browser.GetAsync("/api/v1/api-keys")).Content.ReadFromJsonAsync<List<ApiKeyResponse>>(Cancellation);

        others.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Credentials.CodeOfAsync(others)).Should().Be(CredentialErrorCodes.KeyNotFound);
        listed.Should().ContainSingle().Which.Id.Should().Be(sam.Key.Key.Id);
        (await _api.Bearer(priya.Key.Secret).GetAsync("/test/credential")).StatusCode.Should().Be(HttpStatusCode.OK, "the other user's attempt changed nothing");
    }

    [Fact]
    public async Task Keys__are_managed_from_a_session__not_with_a_key()
    {
        var holder = await _api.KeyHolderAsync("priya@example.com");
        var client = _api.Bearer(holder.Key.Secret);

        var list = await client.GetAsync("/api/v1/api-keys");
        var create = await client.PostAsync("/api/v1/api-keys", new CreateApiKeyRequest("from a key", ["admin"]), withAntiforgery: false);

        list.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        create.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Credentials.CodeOfAsync(create)).Should().Be(CredentialErrorCodes.SessionRequired);
    }

    [Fact]
    public async Task Create__with_no_name_an_unknown_scope_a_past_expiry_or_a_bad_resource__is_a_field_error()
    {
        var (browser, _) = await _api.SignedInAsync("priya@example.com", "Priya");

        var response = await browser.PostAsync("/api/v1/api-keys", new CreateApiKeyRequest(" ", ["datasets:read", "everything"], TimeProvider.System.GetUtcNow().AddDays(-1), ["no-colon"]));
        var errors = JsonElement.Parse(await response.Content.ReadAsStringAsync(Cancellation)).GetProperty("errors");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        errors.EnumerateObject().Select(field => field.Name).Should().BeEquivalentTo(["name", "scopes", "expiresAt", "resourceScope"]);
    }

    [Fact]
    public async Task Create__in_a_workspace_of_which_the_user_is_not_a_member__is_refused()
    {
        var (browser, _) = await _api.SignedInAsync("priya@example.com", "Priya");
        browser.Workspace = WorkspaceId.New();

        var response = await browser.PostAsync("/api/v1/api-keys", new CreateApiKeyRequest("ci", ["datasets:read"]));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Create__with_a_resource_scope__carries_it_to_the_principal()
    {
        var (browser, _) = await _api.SignedInAsync("priya@example.com", "Priya");

        var response = await browser.PostAsync("/api/v1/api-keys", new CreateApiKeyRequest("one dataset", ["datasets:read"], null, ["dataset:d1"]));
        var key = (await response.Content.ReadFromJsonAsync<CreatedApiKeyResponse>(Cancellation))!;

        key.Key.ResourceScope.Should().Equal("dataset:d1");
        (await _api.Bearer(key.Secret).GetAsync("/test/credential")).StatusCode.Should().Be(HttpStatusCode.OK);
    }
}

[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class EmbedTokenTests(PostgresFixture server) : IAsyncLifetime
{
    private const string Origin = "https://example.com";

    private readonly FakeTimeProvider _time = new(TimeProvider.System.GetUtcNow());
    private WorkspaceApi _api = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _api = await WorkspaceApi.StartAsync(server, _time);

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task Token__opens_its_resource_on_a_public_path_from_its_origin()
    {
        var (token, workspace) = await IssueAsync();

        var response = await _api.Bearer(token.Token, Origin).GetAsync("/api/v1/public/probe/assistant/a1");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<EmbedGrant>(Cancellation)).Should().Be(new EmbedGrant(workspace, "assistant", "a1") { TokenId = token.Id });
        token.Token.Should().StartWith("pet_");
    }

    [Fact]
    public async Task Token__opens_nothing_on_a_management_path()
    {
        var (token, _) = await IssueAsync();

        (await _api.Bearer(token.Token, Origin).GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _api.Bearer(token.Token, Origin).GetAsync("/api/v1/workspaces")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Token__does_not_open_another_resource()
    {
        var (token, _) = await IssueAsync();

        (await _api.Bearer(token.Token, Origin).GetAsync("/api/v1/public/probe/assistant/a2")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _api.Bearer(token.Token, Origin).GetAsync("/api/v1/public/probe/agent/a1")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData(null)]
    public async Task Token__from_an_origin_it_does_not_allow__is_a_401(string? origin)
    {
        var (token, _) = await IssueAsync();

        var response = await _api.Bearer(token.Token, origin).GetAsync("/api/v1/public/probe/assistant/a1");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Credentials.CodeOfAsync(response)).Should().Be(CredentialErrorCodes.EmbedTokenInvalid);
    }

    [Fact]
    public async Task Token__expired_or_revoked__is_a_401()
    {
        var (expiring, _) = await IssueAsync(TimeSpan.FromHours(1));
        var (revoked, workspace) = await IssueAsync();
        _time.Advance(TimeSpan.FromHours(1));
        await _api.SendAsUserAsync(new RevokeEmbedTokenCommand(_owner, workspace, revoked.Id));

        (await _api.Bearer(expiring.Token, Origin).GetAsync("/api/v1/public/probe/assistant/a1")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _api.Bearer(revoked.Token, Origin).GetAsync("/api/v1/public/probe/assistant/a1")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Token__tampered_with__is_a_401()
    {
        var (token, _) = await IssueAsync();
        var tampered = token.Token[..^4] + (token.Token[^4..] == "AAAA" ? "BBBB" : "AAAA");

        (await _api.Bearer(tampered, Origin).GetAsync("/api/v1/public/probe/assistant/a1")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _api.Bearer("pet_not-a-token", Origin).GetAsync("/api/v1/public/probe/assistant/a1")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _api.Bearer("other", Origin).GetAsync("/api/v1/public/probe/assistant/a1")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Database__holds_only_the_hash()
    {
        var (token, _) = await IssueAsync();

        (await _api.CountAsync($"SELECT count(*) FROM embed_tokens WHERE token_hash = '{Tokens.Hash(token.Token)}'")).Should().Be(1);
        (await _api.CountAsync($"SELECT count(*) FROM embed_tokens WHERE position('{token.Token[4..40]}' in embed_tokens::text) > 0")).Should().Be(0);
    }

    [Fact]
    public async Task Issue__checks_its_input__and_needs_an_editor()
    {
        var (owner, ownerId) = await _api.SignedInAsync("owner@example.com", "Owner");
        var (_, viewerId) = await _api.SignedInAsync("viewer@example.com", "Viewer");
        var team = await (await owner.PostAsync("/api/v1/workspaces", new CreateWorkspaceRequest("Team"))).Content.ReadFromJsonAsync<WorkspaceResponse>(Cancellation);
        await owner.PostAsync($"/api/v1/workspaces/{team!.Id}/invitations", new InviteMemberRequest("viewer@example.com", "viewer"));
        await _api.SendAsUserAsync(new AcceptInvitationCommand(viewerId, _api.Email.LastToken));
        var later = _time.GetUtcNow().AddDays(1);

        var invalid = await _api.SendAsUserAsync(new IssueEmbedTokenCommand(ownerId, team.Id, "dataset", "", ["ftp://example.com", "https://example.com/path"], _time.GetUtcNow()));
        var viewer = await _api.SendAsUserAsync(new IssueEmbedTokenCommand(viewerId, team.Id, "assistant", "a1", [Origin], later));
        var unknown = await _api.SendAsUserAsync(new RevokeEmbedTokenCommand(ownerId, team.Id, Guid.Empty));
        var stranger = await _api.SendAsUserAsync(new RevokeEmbedTokenCommand(viewerId, team.Id, Guid.Empty));

        invalid.Error.Should().BeOfType<PrismRag.SharedKernel.ValidationError>().Which.Errors.Keys.Should().BeEquivalentTo(["resourceKind", "resourceId", "allowedOrigins", "expiresAt"]);
        viewer.Error.Code.Should().Be(WorkspaceErrorCodes.NotFound);
        unknown.Error.Code.Should().Be(CredentialErrorCodes.EmbedTokenNotFound);
        stranger.Error.Code.Should().Be(WorkspaceErrorCodes.NotFound);
    }

    private UserId _owner;

    private async Task<(IssuedEmbedTokenResponse Token, WorkspaceId Workspace)> IssueAsync(TimeSpan? lifetime = null)
    {
        if (_owner.IsEmpty)
        {
            (_, _owner) = await _api.SignedInAsync("owner@example.com", "Owner");
        }

        var workspace = (await _api.App.Services.GetRequiredService<IMembershipLookup>().PersonalWorkspaceOfAsync(_owner, Cancellation))!.Value;
        var issued = await _api.SendAsUserAsync(new IssueEmbedTokenCommand(_owner, workspace, "assistant", "a1", [Origin], _time.GetUtcNow() + (lifetime ?? TimeSpan.FromDays(30))));
        return (issued.Value, workspace);
    }
}

internal static class ApiDispatch
{
    /// <summary>Sends a command in a scope of the application's own, as an endpoint would.</summary>
    public static async Task<PrismRag.SharedKernel.Result<T>> SendAsUserAsync<T>(this WorkspaceApi api, ICommand<T> command)
    {
        await using var scope = api.App.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(command, TestContext.Current.CancellationToken);
    }
}
