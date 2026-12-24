using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Agents.Application;
using PrismRag.Agents.Contracts;

namespace PrismRag.Agents.Tests;

/// <summary>
/// The edges of the webhook security schemes (FR-AGT-051, T12): a webhook without a secret, a JWT whose parts are not
/// what they should be or that lacks a claim the webhook asks for, a token presented again after it expired, and a
/// replay cache that forgets what expired as it grows.
/// </summary>
[Trait("Category", "Unit")]
public sealed class WebhookSecurityEdgeTests
{
    private static readonly Guid _webhook = Guid.CreateVersion7();

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    private WebhookSecurityValidator Validator() => new(_clock, Options.Create(new WebhookOptions()));

    private static WebhookSecurity Security(string scheme, string? issuer = null, string? audience = null) => new(_webhook, scheme, null, null, 300, issuer, audience);

    private static HeaderDictionary Headers(params (string Name, string Value)[] headers)
    {
        var dictionary = new HeaderDictionary();
        foreach (var (name, value) in headers)
        {
            dictionary[name] = value;
        }

        return dictionary;
    }

    private static string Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Bearer(string head, string body, string signature) => $"Bearer {head}.{body}.{signature}";

    [Fact]
    public void A_signed_scheme_without_a_secret__refuses_every_call()
    {
        var validator = Validator();
        var now = _clock.GetUtcNow().ToUnixTimeSeconds();

        validator.Check(Security(WebhookSecuritySchemes.Hmac), null, Headers(("X-Timestamp", $"{now}"), ("X-Signature", "abc")), []).Should().Be("hmac timestamp");
        validator.Check(Security(WebhookSecuritySchemes.Jwt), null, Headers(("Authorization", "Bearer a.b.c")), []).Should().Be("jwt missing");
        validator.Check(Security(WebhookSecuritySchemes.Token), null, Headers(("X-Webhook-Token", "anything")), []).Should().Be("token");
    }

    [Fact]
    public void A_jwt_without_an_algorithm_or_with_a_signature_that_is_not_base64__is_refused()
    {
        var validator = Validator();
        var now = _clock.GetUtcNow().ToUnixTimeSeconds();
        var claims = Url(JsonSerializer.SerializeToUtf8Bytes(new { exp = now + 60 }));
        var noAlgorithm = Url(JsonSerializer.SerializeToUtf8Bytes(new { typ = "JWT" }));
        var hs256 = Url(JsonSerializer.SerializeToUtf8Bytes(new { alg = "HS256" }));

        validator.Check(Security(WebhookSecuritySchemes.Jwt), "jwt-key", Headers(("Authorization", Bearer(noAlgorithm, claims, "sig"))), []).Should().Be("jwt algorithm");
        validator.Check(Security(WebhookSecuritySchemes.Jwt), "jwt-key", Headers(("Authorization", Bearer(hs256, claims, "!!!"))), []).Should().Be("jwt encoding");
    }

    [Fact]
    public void A_jwt_that_lacks_the_issuer_or_audience_the_webhook_asks_for__or_names_its_audience_otherwise__is_refused()
    {
        var validator = Validator();
        var now = _clock.GetUtcNow().ToUnixTimeSeconds();
        string? Check(WebhookSecurity security, object claims) =>
            validator.Check(security, "jwt-key", Headers(("Authorization", "Bearer " + WebhookSecurityValidatorTests.Jwt("jwt-key", claims))), []);

        Check(Security(WebhookSecuritySchemes.Jwt, issuer: "crm"), new { exp = now + 60 }).Should().Be("jwt issuer");
        Check(Security(WebhookSecuritySchemes.Jwt, audience: "prismrag"), new { exp = now + 60 }).Should().Be("jwt audience");
        Check(Security(WebhookSecuritySchemes.Jwt, audience: "prismrag"), new { exp = now + 60, aud = 7 }).Should().Be("jwt audience");
        Check(Security(WebhookSecuritySchemes.Jwt), new { exp = now + 60, nbf = now - 10 }).Should().BeNull("a token without an issuer or audience passes a webhook that asks for neither");
    }

    [Fact]
    public void A_token_id_seen_before__passes_again_once_its_token_has_expired_within_the_tolerance()
    {
        var validator = Validator();
        var now = _clock.GetUtcNow().ToUnixTimeSeconds();
        var token = "Bearer " + WebhookSecurityValidatorTests.Jwt("jwt-key", new { exp = now + 10, jti = "once" });

        var first = validator.Check(Security(WebhookSecuritySchemes.Jwt), "jwt-key", Headers(("Authorization", token)), []);
        var replay = validator.Check(Security(WebhookSecuritySchemes.Jwt), "jwt-key", Headers(("Authorization", token)), []);
        _clock.Advance(TimeSpan.FromSeconds(30));
        var afterExpiry = validator.Check(Security(WebhookSecuritySchemes.Jwt), "jwt-key", Headers(("Authorization", token)), []);

        first.Should().BeNull();
        replay.Should().Be("jwt replay");
        afterExpiry.Should().BeNull("the replay cache forgets a token id once its token has expired");
    }

    [Fact]
    public void The_replay_cache__forgets_what_expired_as_it_grows__and_still_refuses_a_replay_of_what_did_not()
    {
        var validator = Validator();
        var start = _clock.GetUtcNow().ToUnixTimeSeconds();
        for (var i = 0; i <= 10_000; i++)
        {
            var body = Encoding.UTF8.GetBytes($"{{\"i\":{i}}}");
            validator.Check(Security(WebhookSecuritySchemes.Hmac), "key", Headers(("X-Timestamp", $"{start}"), ("X-Signature", WebhookSecurityValidator.Sign("key", start, body))), body).Should().BeNull();
        }

        _clock.Advance(TimeSpan.FromSeconds(301));
        var now = _clock.GetUtcNow().ToUnixTimeSeconds();
        var fresh = Encoding.UTF8.GetBytes("{\"fresh\":true}");
        var signature = WebhookSecurityValidator.Sign("key", now, fresh);

        validator.Check(Security(WebhookSecuritySchemes.Hmac), "key", Headers(("X-Timestamp", $"{now}"), ("X-Signature", signature)), fresh).Should().BeNull();
        validator.Check(Security(WebhookSecuritySchemes.Hmac), "key", Headers(("X-Timestamp", $"{now}"), ("X-Signature", signature)), fresh).Should().Be("hmac replay");
    }
}
