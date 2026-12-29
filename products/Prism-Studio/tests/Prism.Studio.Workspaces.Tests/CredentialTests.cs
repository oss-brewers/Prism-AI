using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Stores.PostgreSql.Security;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces.Credentials;

namespace Prism.Studio.Workspaces.Tests;

/// <summary>T4.7: the forms of the credentials (L08, section 1.2).</summary>
public sealed class CredentialFormatTests
{
    [Theory]
    [InlineData(CredentialFormat.ApiKey)]
    [InlineData(CredentialFormat.EmbedToken)]
    public void A_credential_has_its_kind_a_prefix_of_12_and_a_secret_of_43_and_is_stored_as_a_hash(string kind)
    {
        var (value, prefix, hash) = CredentialFormat.New(kind);

        value.Should().MatchRegex("^(psk|pet)_[a-z0-9]{12}_[A-Za-z0-9_-]{43}$").And.StartWith(kind);
        System.Text.RegularExpressions.Regex.IsMatch(value, CredentialFormat.ScannerPattern).Should().BeTrue("the published scanner pattern finds it");
        CredentialFormat.Parse(value).Should().Be((kind, prefix));
        hash.Should().Equal(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        CredentialFormat.Matches(value, hash).Should().BeTrue();
        CredentialFormat.Matches(value[..^1] + (value[^1] == 'A' ? 'B' : 'A'), hash).Should().BeFalse();
        CredentialFormat.New(kind).Value.Should().NotBe(value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("dev-builder-0123456789abcdef")]
    [InlineData("psk_short_x")]
    [InlineData("xyz_abcdefghijkl_0123456789012345678901234567890123456789012")]
    public void Anything_else_is_not_a_credential(string? value) => CredentialFormat.Parse(value).Should().BeNull();
}

/// <summary>T4.7: API keys and embed tokens: shown once; hashed; scope; expiry; revoked; found only in their workspace.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ApiKeyTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(SagaRig Rig, CredentialStore Store)> RigAsync(PostgreSqlFixture postgres)
    {
        var rig = await SagaRig.CreateAsync(postgres);
        await rig.CreateAsync(SagaRig.Acme);
        await rig.CreateAsync(SagaRig.Globex);
        return (rig, new CredentialStore(rig.Source, rig.Time));
    }

    [Fact]
    public async Task A_key_is_shown_once_stored_as_a_hash_and_names_its_caller()
    {
        var (rig, store) = await RigAsync(postgres);
        await using var _ = rig;
        var app = Guid.CreateVersion7();

        var made = await store.CreateKeyAsync(SagaRig.Acme, "ci", ["UseApps"], [app], null, "user:ada", Ct);

        made.Value.Should().StartWith("psk_" + made.Credential.Prefix + "_");
        (await rig.ScalarAsync<byte[]>("SELECT hash FROM prism_studio.api_keys")).Should().Equal(CredentialFormat.Hash(made.Value));
        (await rig.ScalarAsync<long>($"SELECT count(*) FROM prism_studio.api_keys WHERE hash::text LIKE '%{made.Value[17..27]}%'")).Should().Be(0);
        var listed = await store.ListKeysAsync(SagaRig.Acme, Ct);
        JsonSerializer.Serialize(listed).Should().NotContain(made.Value[17..], "a key's value is never shown again");
        listed.Single().Should().Match<ApiKeyView>(k => k.Prefix == made.Credential.Prefix && k.Permissions.Single() == "UseApps" && k.Apps.Single() == app);

        var caller = await store.ResolveAsync(SagaRig.Acme, made.Value, origin: null, Ct);
        caller.Value.Principal.Should().Be(new Principal(SagaRig.Acme, "key:" + made.Credential.Prefix, PrincipalKind.Service));
        caller.Value.Apps.Should().Equal(app);
    }

    [Fact]
    public async Task A_wrong_expired_revoked_or_foreign_key_is_refused_alike()
    {
        var (rig, store) = await RigAsync(postgres);
        await using var _ = rig;
        var good = await store.CreateKeyAsync(SagaRig.Acme, "good", [], [], null, "user:ada", Ct);
        var expiring = await store.CreateKeyAsync(SagaRig.Acme, "expiring", [], [], rig.Time.GetUtcNow().AddMinutes(5), "user:ada", Ct);
        var revoked = await store.CreateKeyAsync(SagaRig.Acme, "revoked", [], [], null, "user:ada", Ct);
        await store.RevokeAsync(SagaRig.Acme, revoked.Credential.Id, embed: false, Ct);
        rig.Time.Advance(TimeSpan.FromMinutes(6));

        var forged = good.Value[..^4] + "AAAA";
        foreach (var (presented, workspace) in new[] { (forged, SagaRig.Acme), (expiring.Value, SagaRig.Acme), (revoked.Value, SagaRig.Acme), (good.Value, SagaRig.Globex) })
        {
            (await store.ResolveAsync(workspace, presented, null, Ct)).Error!.Code.Should().Be(StudioErrors.AuthRequired);
        }

        (await store.ResolveAsync(SagaRig.Acme, good.Value, null, Ct)).IsSuccess.Should().BeTrue();
        (await store.RevokeAsync(SagaRig.Globex, good.Credential.Id, embed: false, Ct)).Should().BeNull("another workspace cannot revoke it");
    }

    [Fact]
    public async Task Last_use_is_written_at_most_once_a_minute_and_a_key_unused_for_90_days_is_flagged()
    {
        var (rig, store) = await RigAsync(postgres);
        await using var _ = rig;
        var made = await store.CreateKeyAsync(SagaRig.Acme, "ci", [], [], null, "user:ada", Ct);

        await store.ResolveAsync(SagaRig.Acme, made.Value, null, Ct);
        var first = (await store.ListKeysAsync(SagaRig.Acme, Ct)).Single().LastUsedAt;
        rig.Time.Advance(TimeSpan.FromSeconds(30));
        await store.ResolveAsync(SagaRig.Acme, made.Value, null, Ct);
        (await store.ListKeysAsync(SagaRig.Acme, Ct)).Single().LastUsedAt.Should().Be(first);

        rig.Time.Advance(TimeSpan.FromDays(91));
        (await store.ListKeysAsync(SagaRig.Acme, Ct)).Single().Stale.Should().BeTrue();
    }

    [Fact]
    public async Task An_embed_token_opens_one_app_and_only_from_its_origins()
    {
        var (rig, store) = await RigAsync(postgres);
        await using var _ = rig;
        var app = Guid.CreateVersion7();
        await rig.ExecuteAsync($"""
            INSERT INTO prism_studio.apps (id, workspace_id, solution_id, design_id, slug, name, kind, owner_user_id, created_at, updated_at)
            VALUES ('{app}', 'acme', gen_random_uuid(), gen_random_uuid(), 'support', 'Support', 'chat', gen_random_uuid(), now(), now())
            """);

        var made = (await store.CreateEmbedTokenAsync(SagaRig.Acme, app, "shop", ["https://shop.example"], null, "user:ana", Ct))!;

        made.Value.Should().StartWith("pet_");
        var caller = await store.ResolveAsync(SagaRig.Acme, made.Value, "https://shop.example", Ct);
        caller.Value.Apps.Should().Equal(app);
        caller.Value.Principal.Subject.Should().Be("embed:" + made.Credential.Prefix);
        (await store.ResolveAsync(SagaRig.Acme, made.Value, "https://evil.example", Ct)).IsFailure.Should().BeTrue();
        (await store.ResolveAsync(SagaRig.Acme, made.Value, null, Ct)).IsFailure.Should().BeTrue();
        (await store.CreateEmbedTokenAsync(SagaRig.Globex, app, "x", ["https://shop.example"], null, "user:ana", Ct)).Should().BeNull("the app is another workspace's");
    }
}

/// <summary>T4.7: service tokens (L06, section 2.2): the claims, the audience, the lifetime, verification against the published keys, and a
/// rotated key accepted for one day.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ServiceTokenTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Principal Ana = new Principal(new WorkspaceId("acme"), "user:ana", PrincipalKind.User) { Groups = ["finance"] }
        .WithPermissions(PermissionMap.For(Kernel.WorkspaceRole.Builder));

    private static async Task<(NpgsqlDataSource Data, SigningKeyRing Ring, ServiceTokenSource Source, FakeTimeProvider Time)> RigAsync(PostgreSqlFixture postgres)
    {
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        var data = NpgsqlDataSource.Create(app);
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var ring = new SigningKeyRing(new StudioDataSource(data), new EphemeralDataProtectionProvider(), time);
        return (data, ring, new ServiceTokenSource(ring, new ServiceTokenOptions { Issuer = "https://studio.example" }, time), time);
    }

    [Fact]
    public async Task A_token_carries_the_claims_of_its_audience_and_lives_five_minutes()
    {
        var (data, ring, source, time) = await RigAsync(postgres);
        await using var _ = data;

        var token = await source.MintAsync(Ana, PermissionMap.Agents, Ct);
        var (header, payload) = Decode(token);

        header.GetProperty("alg").GetString().Should().Be("ES256");
        payload.GetProperty("iss").GetString().Should().Be("https://studio.example");
        payload.GetProperty("aud").GetString().Should().Be("prism-agents");
        payload.GetProperty("sub").GetString().Should().Be("user:ana");
        payload.GetProperty("tenant_id").GetString().Should().Be("acme");
        payload.GetProperty("groups").EnumerateArray().Select(g => g.GetString()).Should().Equal("finance");
        payload.GetProperty("prism_principal_kind").GetString().Should().Be("user");
        payload.GetProperty("prism_permission").EnumerateArray().Select(p => p.GetString()).Should().BeEquivalentTo(PermissionMap.For(Kernel.WorkspaceRole.Builder, PermissionMap.Agents),
            "only the permissions of the audience");
        (payload.GetProperty("exp").GetInt64() - payload.GetProperty("iat").GetInt64()).Should().BeLessThanOrEqualTo(300);
        payload.GetProperty("jti").GetString().Should().NotBeNullOrEmpty();
        Verify(token, await ring.PublishedAsync(Ct)).Should().BeTrue();
        await FluentActions.Awaiting(async () => await source.MintAsync(Ana, "elsewhere", Ct)).Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task A_token_is_kept_for_half_its_life()
    {
        var (data, _, source, time) = await RigAsync(postgres);
        await using var _d = data;

        var first = await source.MintAsync(Ana, PermissionMap.Rag, Ct);
        time.Advance(TimeSpan.FromMinutes(2));
        (await source.MintAsync(Ana, PermissionMap.Rag, Ct)).Should().Be(first);
        time.Advance(TimeSpan.FromMinutes(1));
        (await source.MintAsync(Ana, PermissionMap.Rag, Ct)).Should().NotBe(first);
        (await source.MintAsync(Ana, PermissionMap.Gateway, Ct)).Should().NotBe(first, "each audience has its own");
    }

    [Fact]
    public async Task A_key_is_rotated_every_30_days_and_its_predecessor_verifies_for_one_more_day()
    {
        var (data, ring, source, time) = await RigAsync(postgres);
        await using var _ = data;
        var before = await source.MintAsync(Ana, PermissionMap.Workflow, Ct);
        var firstKid = Decode(before).Header.GetProperty("kid").GetString();

        time.Advance(TimeSpan.FromDays(30));
        var after = await source.MintAsync(Ana, PermissionMap.Workflow, Ct);
        var published = await ring.PublishedAsync(Ct);

        Decode(after).Header.GetProperty("kid").GetString().Should().NotBe(firstKid);
        published.Select(k => k.Kid).Should().HaveCount(2).And.Contain(firstKid!);
        Verify(before, published).Should().BeTrue("the predecessor verifies for a day");

        time.Advance(TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1));
        var later = await ring.PublishedAsync(Ct);
        later.Select(k => k.Kid).Should().NotContain(firstKid!);
        Verify(before, later).Should().BeFalse();
        Verify(after, later).Should().BeTrue();
        System.Text.Json.Nodes.JsonNode.Parse(Jwks.Document(later).ToJsonString())!["keys"]!.AsArray().Should().ContainSingle();
    }

    internal static (JsonElement Header, JsonElement Payload) Decode(string token)
    {
        var parts = token.Split('.');
        return (JsonElement.Parse(Base64Url(parts[0])), JsonElement.Parse(Base64Url(parts[1])));
    }

    internal static bool Verify(string token, IReadOnlyList<SigningKeyView> keys)
    {
        var parts = token.Split('.');
        var kid = Decode(token).Header.GetProperty("kid").GetString();
        if (keys.FirstOrDefault(k => k.Kid == kid) is not { } key)
        {
            return false;
        }

        using var ecdsa = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = Base64Url(key.PublicJwk["x"]!.GetValue<string>()), Y = Base64Url(key.PublicJwk["y"]!.GetValue<string>()) },
        });
        return ecdsa.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Base64Url(parts[2]), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    private static byte[] Base64Url(string text)
    {
        var padded = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded + new string('=', (4 - (padded.Length % 4)) % 4));
    }
}

/// <summary>T4.7: the values the Data Protection provider writes are protected for their workspace and read back only by the runtime's reader.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Security")]
public sealed class ProtectedSecretTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_value_is_stored_protected_and_read_only_in_its_workspace()
    {
        await using var rig = await SagaRig.CreateAsync(postgres);
        await rig.CreateAsync(SagaRig.Acme);
        await rig.CreateAsync(SagaRig.Globex);
        var protection = new EphemeralDataProtectionProvider();
        var store = new ProtectedSecretStore(rig.Source, protection, rig.Time);
        await rig.ExecuteAsync("INSERT INTO prism_studio.secrets (workspace_id, name, created_by, created_at) VALUES ('acme', 'api-token', 'x', now()), ('globex', 'api-token', 'x', now())");

        (await store.WriteAsync(SagaRig.Acme, "api-token", "s3cr3t-value-acme", Ct)).Should().Be(1);
        (await store.WriteAsync(SagaRig.Acme, "api-token", "s3cr3t-value-acme-2", Ct)).Should().Be(2);

        (await rig.ScalarAsync<string>("SELECT protected FROM prism_studio.secret_values WHERE workspace_id = 'acme'")).Should().NotContain("s3cr3t");
        (await store.ReadAsync(SagaRig.Acme, "api-token", Ct)).Should().Be("s3cr3t-value-acme-2");
        (await store.ReadAsync(SagaRig.Globex, "api-token", Ct)).Should().BeNull();

        // A value copied into another workspace's row does not unprotect there: the purpose names the workspace.
        await rig.ExecuteAsync("INSERT INTO prism_studio.secret_values (workspace_id, name, protected, version, updated_at) SELECT 'globex', name, protected, 1, now() FROM prism_studio.secret_values WHERE workspace_id = 'acme'");
        await FluentActions.Awaiting(async () => await store.ReadAsync(SagaRig.Globex, "api-token", Ct)).Should().ThrowAsync<CryptographicException>();

        (await store.EraseAsync(SagaRig.Acme, Ct)).Should().Be(1);
        (await store.ReadAsync(SagaRig.Acme, "api-token", Ct)).Should().BeNull();
    }

    [Fact]
    public async Task A_content_key_is_made_once_for_a_workspace_and_purpose_and_found_by_its_id()
    {
        await using var rig = await SagaRig.CreateAsync(postgres);
        var keys = new ContentKeyStore(rig.Source, new EphemeralDataProtectionProvider(), rig.Time);

        var (Id, Material) = await keys.CurrentAsync(SagaRig.Acme, "content", Ct);
        var again = await keys.CurrentAsync(SagaRig.Acme, "content", Ct);
        var other = await keys.CurrentAsync(SagaRig.Globex, "content", Ct);

        again.Id.Should().Be(Id);
        again.Material.Should().Equal(Material);
        Material.Should().HaveCount(32);
        other.Id.Should().NotBe(Id);
        (await keys.FindAsync(SagaRig.Acme, "content", Id, Ct))!.Value.Material.Should().Equal(Material);
        (await keys.FindAsync(SagaRig.Globex, "content", Id, Ct)).Should().BeNull();
        (await rig.ScalarAsync<string>("SELECT protected_key FROM prism_studio.content_keys WHERE workspace_id = 'acme'")).Should().NotBe(Convert.ToBase64String(Material));
    }
}
