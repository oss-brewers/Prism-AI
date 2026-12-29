using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Npgsql;
using PrismRag.Access.Contracts;
using PrismRag.Access.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Access.Tests;

/// <summary>An API key's secret, scopes and state (L09, section 2).</summary>
[Trait("Category", "Unit")]
public sealed class ApiKeySecretTests
{
    [Fact]
    public void A_new_secret__reads_back__and_only_its_hash_is_kept()
    {
        var secret = ApiKeySecret.New();

        var read = ApiKeySecret.Parse(secret.Value);

        read.Should().Be(secret);
        secret.Value.Should().MatchRegex("^prk_[A-Za-z0-9]{12}_[A-Za-z0-9_-]{43}$");
        secret.Hash.Should().HaveLength(64).And.NotContain(secret.Secret);
        secret.Matches(secret.Hash).Should().BeTrue();
        ApiKeySecret.New().Matches(secret.Hash).Should().BeFalse();
        secret.ToString().Should().NotContain(secret.Secret, "a key in a log shows its prefix only");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("prismrag_short_secret")]
    [InlineData("Bearer prismrag_ABCDEFGH_0123456789012345678901234567890123456789012")]
    public void Text_that_is_no_key__is_not_one(string? text) => ApiKeySecret.Parse(text).Should().BeNull();

    [Theory]
    [InlineData(new[] { "datasets:read" }, "datasets:read", true)]
    [InlineData(new[] { "datasets:write" }, "datasets:read", true)]
    [InlineData(new[] { "datasets:read" }, "datasets:write", false)]
    [InlineData(new[] { "agents:run" }, "datasets:read", false)]
    [InlineData(new[] { "datasets:write" }, "admin", false)]
    public void A_scope__is_granted_by_itself_or_by_the_write_of_its_area(string[] held, string required, bool granted) =>
        Scopes.Grants(held, required).Should().Be(granted);

    [Fact]
    public void A_key__is_usable_until_revoked_or_expired__and_its_use_is_written_once_a_minute()
    {
        var now = TimeProvider.System.GetUtcNow();
        var key = new ApiKey(IdFactory.System.NewGuid(), TenantId.New(), TestSubjects.New(), "ci", ApiKeySecret.New(), ["datasets:read"], null, WorkspaceRole.Editor, now.AddDays(1), now);

        key.IsUsable(now).Should().BeTrue();
        key.IsUsable(now.AddDays(2)).Should().BeFalse("it has expired");
        key.IsUseToRecord(now).Should().BeTrue();
        key.Revoke(now);
        key.IsUsable(now).Should().BeFalse("it was revoked");
        key.Role.Should().Be(WorkspaceRole.Editor);
    }
}

[CollectionDefinition(Name)]
public sealed class AccessDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Access database";
}

/// <summary>
/// Keys and tokens through the API host (C3.4): a key is shown once and kept as a hash, acts with the scopes and role it was
/// made with, and is refused once revoked; keys are managed with a token only; a token of an unknown issuer, an expired one
/// and one without a tenant are refused; a header never sets the tenant.
/// </summary>
[Trait("Category", "Component")]
[Collection(AccessDatabaseCollection.Name)]
public sealed class ApiKeyTests(PostgresFixture server) : IAsyncLifetime
{
    private ApiTestHost _host = null!;
    private TestUser _owner = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(server, cancellationToken: Cancellation);
        _owner = _host.Identities.Register("owner@example.com");
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_key__is_shown_once__kept_as_a_hash__scoped__and_refused_once_revoked()
    {
        using var created = await SendAsync(HttpMethod.Post, "api/v1/api-keys", Token(), new CreateApiKeyRequest("ci", ["datasets:read"]));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Cancellation));
        var body = await created.Content.ReadFromJsonAsync<CreatedApiKeyResponse>(Cancellation);
        var secret = body!.Secret;

        using var listed = await SendAsync(HttpMethod.Get, "api/v1/api-keys", Token());
        var text = await listed.Content.ReadAsStringAsync(Cancellation);
        text.Should().Contain(body.Key.Prefix).And.NotContain(secret, "the secret is shown once only");
        body.Key.Role.Should().Be("owner", "a key acts with its creator's role");
        (await StoredAsync($"SELECT key_hash FROM api_keys WHERE id = '{body.Key.Id}'")).Should().Be(ApiKeySecret.HashOf(secret), "the hash is of the whole value");

        using var read = await SendAsync(HttpMethod.Get, "api/v1/datasets", secret);
        using var write = await SendAsync(HttpMethod.Post, "api/v1/datasets", secret, new { name = "Not with this key" });
        using var manage = await SendAsync(HttpMethod.Get, "api/v1/api-keys", secret);
        read.StatusCode.Should().Be(HttpStatusCode.OK);
        write.StatusCode.Should().Be(HttpStatusCode.Forbidden, "the key holds datasets:read only");
        (await CodeAsync(manage)).Should().Be(AccessErrorCodes.TokenRequired);

        (await SendAsync(HttpMethod.Delete, $"api/v1/api-keys/{body.Key.Id}", Token())).StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var revoked = await SendAsync(HttpMethod.Get, "api/v1/datasets", secret);
        revoked.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await CodeAsync(revoked)).Should().Be(AccessErrorCodes.KeyRevoked);
    }

    [Fact]
    public async Task A_token__of_an_unknown_issuer__expired__or_without_a_tenant__is_refused()
    {
        using var unknown = await SendAsync(HttpMethod.Get, "api/v1/datasets", _host.Identities.Token(_owner, issuer: "https://elsewhere.example.com"));
        using var expired = await SendAsync(HttpMethod.Get, "api/v1/datasets", _host.Identities.Token(_owner, lifetime: TimeSpan.FromMinutes(-10)));
        using var tenantless = await SendAsync(HttpMethod.Get, "api/v1/datasets", _host.Identities.Token(_owner, withTenant: false));
        using var nothing = await SendAsync(HttpMethod.Get, "api/v1/datasets", credential: null);

        (unknown.StatusCode, await CodeAsync(unknown)).Should().Be((HttpStatusCode.Unauthorized, AccessErrorCodes.TokenInvalid));
        (expired.StatusCode, await CodeAsync(expired)).Should().Be((HttpStatusCode.Unauthorized, AccessErrorCodes.TokenInvalid));
        (tenantless.StatusCode, await CodeAsync(tenantless)).Should().Be((HttpStatusCode.Unauthorized, AccessErrorCodes.TenantMissing));
        (nothing.StatusCode, await CodeAsync(nothing)).Should().Be((HttpStatusCode.Unauthorized, AccessErrorCodes.CredentialRequired));
    }

    [Fact]
    public async Task A_header__never_sets_the_tenant()
    {
        var other = _host.Identities.CreateTenant(_host.Identities.Register("other@example.com"));
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/datasets");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token());
        request.Headers.Add("X-Workspace-Id", other);

        using var client = Client();
        using var response = await client.SendAsync(request, Cancellation);

        response.IsSuccessStatusCode.Should().BeFalse("the token names its tenant, and a header naming another is refused");
    }

    private string Token() => _host.Identities.Token(_owner);

    private HttpClient Client()
    {
        var client = _host.App.GetTestClient();
        client.BaseAddress = _host.Address;
        return client;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? credential, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (credential is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        }

        using var client = Client();
        return await client.SendAsync(request, Cancellation);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        return text.Length == 0 ? null : JsonElement.Parse(text).TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private async Task<string?> StoredAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_host.Database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(sql, connection);
        return (string?)await command.ExecuteScalarAsync(Cancellation);
    }
}
