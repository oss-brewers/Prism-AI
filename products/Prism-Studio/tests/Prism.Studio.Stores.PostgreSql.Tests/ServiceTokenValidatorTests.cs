using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using Prism.Studio.Stores.PostgreSql.Security;

namespace Prism.Studio.Stores.PostgreSql.Tests;

/// <summary>T12.3, L06, section 2.2: Studio's service tokens are verified by the host's published keys: the signature, the issuer, the audience, the
/// lifetime, and the claims that make the principal.</summary>
public sealed class ServiceTokenValidatorTests : IDisposable
{
    private const string Issuer = "https://studio.example";
    private static readonly string[] Agents = ["prism-agents"];
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-28T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ServiceTokenValidator _validator;
    private int _reads;

    public ServiceTokenValidatorTests()
    {
        var q = _key.ExportParameters(false).Q;
        var jwk = new JsonObject { ["kty"] = "EC", ["crv"] = "P-256", ["x"] = SigningKeyRing.Base64Url(q.X), ["y"] = SigningKeyRing.Base64Url(q.Y), ["kid"] = "k1" };
        _validator = new ServiceTokenValidator(_ =>
        {
            _reads++;
            return ValueTask.FromResult<IReadOnlyList<SigningKeyView>>([new SigningKeyView("k1", jwk, _time.GetUtcNow(), _time.GetUtcNow().AddDays(31))]);
        }, Issuer, _time);
    }

    public void Dispose()
    {
        _key.Dispose();
        _validator.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Token(Action<JsonObject>? change = null, string kid = "k1", string alg = "ES256", ECDsa? signer = null)
    {
        var now = _time.GetUtcNow();
        var payload = new JsonObject
        {
            ["iss"] = Issuer,
            ["aud"] = "prism-agents",
            ["sub"] = "user:ana",
            ["tenant_id"] = "acme",
            ["groups"] = new JsonArray("approvers"),
            ["prism_permission"] = new JsonArray("runs.read", "runs.start"),
            ["prism_principal_kind"] = "user",
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddMinutes(5).ToUnixTimeSeconds(),
        };
        change?.Invoke(payload);
        var input = SigningKeyRing.Base64Url(Encoding.UTF8.GetBytes(new JsonObject { ["alg"] = alg, ["kid"] = kid }.ToJsonString())) + "."
                    + SigningKeyRing.Base64Url(Encoding.UTF8.GetBytes(payload.ToJsonString()));
        var signature = (signer ?? _key).SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return input + "." + SigningKeyRing.Base64Url(signature);
    }

    [Fact]
    public async Task A_token_of_the_ring_verifies_to_its_principal()
    {
        var verified = await _validator.ValidateAsync(Token(), Agents, Ct);
        verified!.Audience.Should().Be("prism-agents");
        verified.Principal.Workspace.Should().Be(new WorkspaceId("acme"));
        verified.Principal.Subject.Should().Be("user:ana");
        verified.Principal.Kind.Should().Be(PrincipalKind.User);
        verified.Principal.Groups.Should().Equal("approvers");
        verified.Principal.Permissions.Should().BeEquivalentTo(["runs.read", "runs.start"]);
        await _validator.ValidateAsync(Token(), Agents, Ct);
        _reads.Should().Be(1, "the keys are read again at most once a minute");
        _time.Advance(TimeSpan.FromMinutes(2));
        (await _validator.ValidateAsync(Token(), Agents, Ct)).Should().NotBeNull();
        _reads.Should().Be(2);
    }

    [Fact]
    public async Task A_token_that_is_not_Studios_or_not_for_the_caller_is_refused()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var refused = new[]
        {
            Token(signer: other),
            Token(kid: "unknown"),
            Token(alg: "HS256"),
            Token(p => p["iss"] = "https://elsewhere.example"),
            Token(p => p["aud"] = "prism-gateway"),
            Token(p => p["exp"] = _time.GetUtcNow().AddMinutes(-2).ToUnixTimeSeconds()),
            Token(p => p["iat"] = _time.GetUtcNow().AddMinutes(2).ToUnixTimeSeconds()),
            Token(p => p["exp"] = _time.GetUtcNow().AddMinutes(30).ToUnixTimeSeconds()),
            Token(p => p.Remove("tenant_id")),
            Token(p => p["tenant_id"] = "Not A Workspace"),
            Token(p => p["sub"] = ""),
            Token(p => p["prism_principal_kind"] = "robot"),
            Token(p => p.Remove("iat")),
            "a.b",
            "!!!.???.###",
        };
        foreach (var token in refused)
        {
            (await _validator.ValidateAsync(token, Agents, Ct)).Should().BeNull(token);
        }

        (await _validator.ValidateAsync(null, Agents, Ct)).Should().BeNull();
    }
}
