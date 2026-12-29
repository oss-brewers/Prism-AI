using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Messaging;
using PrismRag.Access.Application;
using PrismRag.Access.Contracts;
using PrismRag.Access.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

namespace PrismRag.Access.Tests;

/// <summary>
/// API keys of the form <c>prk_&lt;prefix&gt;_&lt;secret&gt;</c> and their cache (L09, section 2; C6.2): the form; the hash
/// of the whole value; a key of the older form is still read; a revoked key is refused on a second host within the cache's
/// lifetime, because the revocation reaches every host's cache.
/// </summary>
[Trait("Category", "Unit")]
public sealed class KeyTests
{
    [Fact]
    public void A_key__has_the_form_prk_prefix_secret__and_its_whole_value_is_hashed()
    {
        var secret = ApiKeySecret.New();

        secret.Value.Should().MatchRegex("^prk_[A-Za-z0-9]{12}_[A-Za-z0-9_-]{43}$");
        secret.Prefix.Should().HaveLength(12);
        secret.Hash.Should().Be(ApiKeySecret.HashOf(secret.Value));
        ApiKeySecret.Parse(secret.Value).Should().Be(secret);
        ApiKeySecret.LooksLikeKey(secret.Value).Should().BeTrue();
    }

    [Fact]
    public void A_key_of_the_older_form__is_still_read__with_the_hash_of_its_secret()
    {
        const string Older = "prismrag_ABCDEFGH_0123456789012345678901234567890123456789012";

        var read = ApiKeySecret.Parse(Older);

        read.Should().NotBeNull();
        read!.Older.Should().BeTrue();
        read.Value.Should().Be(Older);
        read.Hash.Should().Be(ApiKeySecret.HashOf("0123456789012345678901234567890123456789012"), "keys made before C6.2 kept the hash of the secret alone");
    }

    [Theory]
    [InlineData("prk_short_secret")]
    [InlineData("prk_ABCDEFGHIJK_0123456789012345678901234567890123456789012")]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.e30.sig")]
    public void Text_that_is_no_key__is_not_one(string text) => ApiKeySecret.Parse(text).Should().BeNull();

    [Fact]
    public void A_key_made_with_permissions__has_the_scopes_that_reach_them__within_its_role()
    {
        var scopes = Scopes.For(new HashSet<string>([RagPermissions.KnowledgeRead], StringComparer.Ordinal));
        var admin = Scopes.For(new HashSet<string>(RagPermissions.All, StringComparer.Ordinal));

        scopes.Should().Equal(Scopes.DatasetsRead);
        Scopes.PermissionsOf(scopes, WorkspaceRole.Owner).Should().BeEquivalentTo([RagPermissions.KnowledgeRead]);
        Scopes.PermissionsOf(admin, WorkspaceRole.Owner).Should().BeEquivalentTo(RagPermissions.All);
        Scopes.PermissionsOf(admin, WorkspaceRole.Viewer).Should().BeEquivalentTo([RagPermissions.KnowledgeRead], "a key never reaches beyond the role it acts with");
    }

    [Fact]
    public async Task A_revoked_key__is_refused_on_a_second_instance__within_the_caches_lifetime()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        var bus = new InMemoryEventBus();
        var (first, firstRelay) = await InstanceAsync(bus, clock);
        var (second, secondRelay) = await InstanceAsync(bus, clock);
        var secret = ApiKeySecret.New();
        var hash = ApiKeySecret.HashOf(secret.Value);
        var key = new ValidatedKey(IdFactory.System.NewGuid(), secret.Prefix, new TenantId("acme"), "dana", WorkspaceRole.Editor, [Scopes.DatasetsRead], null, null);
        first.Remember(hash, key);
        second.Remember(hash, key);
        clock.Advance(TimeSpan.FromSeconds(10));

        await first.InvalidateAsync(secret.Prefix, TestContext.Current.CancellationToken);

        first.Find(hash).Should().BeNull();
        second.Find(hash).Should().BeNull("the revocation reached the second instance's cache, well within its 60 seconds");
        bus.Published.Should().ContainSingle().Which.Type.Should().Be(ApiKeyRevoked.EventType);
        await firstRelay.StopAsync(TestContext.Current.CancellationToken);
        await secondRelay.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void A_cached_key__ends_with_the_caches_lifetime()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        var cache = new ApiKeyPrincipalCache(new AccessOptions(), clock, new ServiceCollection().BuildServiceProvider());
        var key = new ValidatedKey(IdFactory.System.NewGuid(), "ABCDEFGHIJKL", new TenantId("acme"), "dana", WorkspaceRole.Editor, [Scopes.DatasetsRead], null, null);
        cache.Remember("hash", key);

        clock.Advance(TimeSpan.FromSeconds(59));
        var held = cache.Find("hash");
        clock.Advance(TimeSpan.FromSeconds(2));

        held.Should().Be(key);
        cache.Find("hash").Should().BeNull("an entry lives for 60 seconds, after which the key's row is read again");
    }

    private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private static async Task<(ApiKeyPrincipalCache Cache, ApiKeyRevocationRelay Relay)> InstanceAsync(IEventBus bus, TimeProvider clock)
    {
        var services = new ServiceCollection().AddSingleton(bus).BuildServiceProvider();
        var cache = new ApiKeyPrincipalCache(new AccessOptions(), clock, services);
        var relay = new ApiKeyRevocationRelay(services, cache, NullLogger<ApiKeyRevocationRelay>.Instance);
        await relay.StartAsync(TestContext.Current.CancellationToken);
        return (cache, relay);
    }
}

/// <summary>The API host of the caller tests (C6.2), with an owner registered with its own tenant.</summary>
public abstract class CallerApiTest(PostgresFixture server) : IAsyncLifetime
{
    protected ApiTestHost Host { get; private set; } = null!;

    protected TestUser Owner { get; private set; } = null!;

    protected static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Settings = new Dictionary<string, string?> { ["Prism:Rag:Plugins:Load:Enabled:1"] = "analysis.standard" },
            Plugins = [typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly],
        }, Cancellation);
        Owner = Host.Identities.Register("owner@example.com");
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    protected string Token(TestUser user, string? tenant = null) => Host.Identities.Token(user, tenant);

    protected async Task<string> DatasetAsync(string name, string sharing)
    {
        using var response = await SendAsync(HttpMethod.Post, "api/v1/datasets", Token(Owner), new { name, sharingScope = sharing });
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        response.IsSuccessStatusCode.Should().BeTrue(text);
        return JsonElement.Parse(text).GetProperty("id").GetString()!;
    }

    protected Task<HttpResponseMessage> RetrieveAsync(string credential, string dataset) =>
        SendAsync(HttpMethod.Post, "api/v1/retrieval", credential, new { question = "notice period", datasets = new[] { dataset }, settings = new { similarityThreshold = 0.0 } });

    protected async Task<WhoAmIResponse> WhoAmIAsync(string credential)
    {
        using var response = await SendAsync(HttpMethod.Get, "api/v1/whoami", credential);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        return JsonSerializer.Deserialize<WhoAmIResponse>(text, JsonSerializerOptions.Web)!;
    }

    protected async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? credential, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (credential is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        }

        using var client = Host.App.GetTestClient();
        client.BaseAddress = Host.Address;
        return await client.SendAsync(request, Cancellation);
    }
}

/// <summary>API keys through the API host (C6.2): a key made with permissions is shown once and acts as a key; the first key, made by <c>prism-rag admin bootstrap</c>, administers its tenant and is made once.</summary>
[Trait("Category", "Component")]
[Collection(AccessDatabaseCollection.Name)]
public sealed class KeyApiTests(PostgresFixture server) : CallerApiTest(server)
{
    [Fact]
    public async Task a_key_made_with_permissions__is_shown_once__and_acts_as_a_key()
    {
        using var created = await SendAsync(HttpMethod.Post, "api/v1/api-keys", Token(Owner), new { name = "agent", permissions = new[] { "knowledge.read_all" } });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Cancellation));
        var body = JsonElement.Parse(await created.Content.ReadAsStringAsync(Cancellation));
        var value = body.GetProperty("value").GetString()!;
        value.Should().StartWith("prk_");
        body.GetProperty("key").GetProperty("permissions").EnumerateArray().Select(item => item.GetString()).Should().Equal(RagPermissions.KnowledgeRead);

        using var listed = await SendAsync(HttpMethod.Get, "api/v1/api-keys", Token(Owner));
        (await listed.Content.ReadAsStringAsync(Cancellation)).Should().NotContain(value, "the value is shown once");

        var whoami = await WhoAmIAsync(value);
        whoami.Kind.Should().Be("key");
        whoami.Subject.Should().Be(Owner.Subject, "a key acts with the subject that made it");
        whoami.Permissions.Should().Equal(RagPermissions.KnowledgeRead);
    }

    [Fact]
    public async Task the_bootstrapped_key__administers_its_tenant__and_is_made_once()
    {
        var tenant = new TenantId("bootstrap-" + IdFactory.System.NewGuid().ToString("N")[..8]);

        var first = await AccessModule.CreateFirstKeyAsync(Host.Database, tenant, "first", TimeProvider.System, Cancellation);
        var again = await AccessModule.CreateFirstKeyAsync(Host.Database, tenant, "again", TimeProvider.System, Cancellation);

        first.IsSuccess.Should().BeTrue();
        again.IsFailure.Should().BeTrue("a tenant with a usable key is bootstrapped already");
        var whoami = await WhoAmIAsync(first.Value.Value);
        (whoami.Tenant, whoami.Kind, whoami.Subject).Should().Be((tenant.Value, "key", AccessModule.BootstrapSubject));
        whoami.Permissions.Should().Contain([RagPermissions.AdminManage, RagPermissions.KnowledgeCreate, RagPermissions.KnowledgeWrite], "the first key works in its tenant as well as administering it");
        using var made = await SendAsync(HttpMethod.Post, "api/v1/api-keys", first.Value.Value, new { name = "next", permissions = new[] { "rag.knowledge.write" } });
        made.StatusCode.Should().Be(HttpStatusCode.Created, "a key that administers its tenant manages keys");
    }
}

/// <summary><c>GET /whoami</c> (L10, section 5; C6.2): what Prism-RAG knows of the caller.</summary>
[Trait("Category", "Component")]
[Collection(AccessDatabaseCollection.Name)]
public sealed class WhoamiTests(PostgresFixture server) : CallerApiTest(server)
{
    [Fact]
    public async Task a_token__is_answered_with_its_tenant_kind_subject_groups_and_permissions()
    {
        Owner.Groups.Add(IdFactory.System.NewGuid());

        var whoami = await WhoAmIAsync(Token(Owner));
        using var nobody = await SendAsync(HttpMethod.Get, "api/v1/whoami", credential: null);

        (whoami.Tenant, whoami.Kind, whoami.Subject).Should().Be((Owner.PersonalTenant, "user", Owner.Subject));
        whoami.Groups.Should().BeEquivalentTo(Owner.Groups.Select(group => group.ToString()));
        whoami.Permissions.Should().BeEquivalentTo(RagPermissions.All, "the owner role of the tests' issuer maps to every permission");
        whoami.DatasetScope.Should().BeNull();
        nobody.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}

/// <summary>The identity of a retrieval (L08, section 1; C6.2): a user sees what its grants allow, a key what its scope allows, and the response names which; <c>PUT</c> and <c>DELETE /grants</c> give and take the role.</summary>
[Trait("Category", "Component")]
[Collection(AccessDatabaseCollection.Name)]
public sealed class RetrievalIdentityTests(PostgresFixture server) : CallerApiTest(server)
{
    [Fact]
    public async Task a_user_sees_what_its_grants_allow__a_key_what_its_scope_allows__and_the_response_names_which()
    {
        var reader = Host.Identities.Register("reader@example.com");
        Host.Identities.Join(reader, Owner.PersonalTenant, "viewer");
        var restricted = await DatasetAsync("Restricted", "private");
        var other = await DatasetAsync("Other", "private");

        using var before = await RetrieveAsync(Token(reader, Owner.PersonalTenant), restricted);
        before.IsSuccessStatusCode.Should().BeFalse("a private dataset of another subject is not the reader's");

        using var granted = await SendAsync(HttpMethod.Put, "api/v1/grants", Token(Owner), new { resource = new { kind = "dataset", id = restricted }, principal = $"user:{reader.Subject}", role = "reader" });
        granted.StatusCode.Should().Be(HttpStatusCode.OK, await granted.Content.ReadAsStringAsync(Cancellation));

        using var asReader = await RetrieveAsync(Token(reader, Owner.PersonalTenant), restricted);
        asReader.StatusCode.Should().Be(HttpStatusCode.OK, await asReader.Content.ReadAsStringAsync(Cancellation));
        var readerIdentity = JsonElement.Parse(await asReader.Content.ReadAsStringAsync(Cancellation)).GetProperty("identity");
        (readerIdentity.GetProperty("kind").GetString(), readerIdentity.GetProperty("subject").GetString()).Should().Be(("user", reader.Subject));

        using var key = await SendAsync(HttpMethod.Post, "api/v1/api-keys", Token(Owner), new { name = "scoped", permissions = new[] { "rag.knowledge.read" }, datasetScope = new[] { other } });
        var value = JsonElement.Parse(await key.Content.ReadAsStringAsync(Cancellation)).GetProperty("value").GetString()!;
        using var inScope = await RetrieveAsync(value, other);
        using var outOfScope = await RetrieveAsync(value, restricted);
        inScope.StatusCode.Should().Be(HttpStatusCode.OK, await inScope.Content.ReadAsStringAsync(Cancellation));
        outOfScope.IsSuccessStatusCode.Should().BeFalse("the key is limited to the other dataset");
        var keyIdentity = JsonElement.Parse(await inScope.Content.ReadAsStringAsync(Cancellation)).GetProperty("identity");
        (keyIdentity.GetProperty("kind").GetString(), keyIdentity.GetProperty("subject").GetString()).Should().Be(("key", Owner.Subject));

        using var revoked = await SendAsync(HttpMethod.Delete, $"api/v1/grants?resourceKind=dataset&resourceId={restricted}&principal=user:{reader.Subject}", Token(Owner));
        revoked.StatusCode.Should().Be(HttpStatusCode.NoContent, await revoked.Content.ReadAsStringAsync(Cancellation));
        using var after = await RetrieveAsync(Token(reader, Owner.PersonalTenant), restricted);
        after.IsSuccessStatusCode.Should().BeFalse("the grant was taken away");
    }
}
