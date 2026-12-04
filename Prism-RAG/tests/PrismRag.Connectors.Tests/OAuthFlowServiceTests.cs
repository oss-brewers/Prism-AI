using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Security;
using PrismRag.Client;
using PrismRag.Connectors.Application;
using PrismRag.Connectors.Contracts;

namespace PrismRag.Connectors.Tests;

/// <summary>
/// The OAuth flow against the fake source's authorisation server (FR-CON-002; design document 05, section 14): state and
/// proof key checked, the tokens kept in the secret store only, renewed before they expire and when the source refuses
/// them, one renewal for callers at once, and a revoked grant marking the source as needing its owner to sign in.
/// </summary>
[Trait("Category", "Component")]
public sealed class OAuthFlowServiceTests(ConnectorsApiHost host) : IClassFixture<ConnectorsApiHost>
{
    private const string Callback = "api/v1/oauth/callback/fake";

    [Fact]
    public async Task The_flow__checks_its_state_and_proof_key__and_keeps_the_tokens_in_the_secret_store_only()
    {
        using var owner = await host.OwnerAsync();
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix = ConnectorsApiHost.Prefix(), clientId = "client-1" });

        var query = await StartAsync(owner, source, "/settings/data-sources");
        var code = host.Source.Consent(query["code_challenge"]!);
        var exchanges = host.Source.Exchanges;
        var (status, location) = await CallbackAsync($"code={code}&state={Uri.EscapeDataString(query["state"]!)}");
        var (replayed, _) = await CallbackAsync($"code={code}&state={Uri.EscapeDataString(query["state"]!)}");
        var (_, signedIn) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{source}");

        (query["response_type"], query["client_id"], query["code_challenge_method"], query["scope"]).Should().Be(("code", "client-1", "S256", "read"));
        query["redirect_uri"].ToString().Should().EndWith($"/{Callback}");
        (status, location).Should().Be((HttpStatusCode.Redirect, "/settings/data-sources"));
        host.Source.Exchanges.Should().Be(exchanges + 1);
        replayed.Should().Be(HttpStatusCode.BadRequest, "a state is good once");
        (signedIn.GetProperty("authMethod").GetString(), signedIn.GetProperty("hasCredential").GetBoolean(), signedIn.GetProperty("account").GetString()).Should().Be(("oauth", true, "fake-user"));
        signedIn.GetProperty("credentialExpiresAt").GetDateTimeOffset().Should().BeAfter(TimeProvider.System.GetUtcNow().AddMinutes(30));
        signedIn.ToString().Should().NotContain("token-");
        ((string)(await host.ScalarAsync($"SELECT row_to_json(d)::text FROM data_sources d WHERE id = '{source}'"))!).Should().NotContain("token-", "the data source keeps the reference of the tokens only");
        string? kept = null;
        await host.InTeamAsync(async services =>
        {
            var reference = (string)(await host.ScalarAsync($"SELECT secret_ref FROM data_sources WHERE id = '{source}'"))!;
            kept = await services.GetRequiredService<ISecretStore>().RevealAsync(new SecretRef(reference), TestContext.Current.CancellationToken);
        });
        JsonDocument.Parse(kept!).RootElement.GetProperty("access_token").GetString().Should().StartWith("token-");
    }

    [Fact]
    public async Task A_wrong_state__a_wrong_proof_key__a_refused_consent__or_a_return_elsewhere__signs_nobody_in()
    {
        using var owner = await host.OwnerAsync();
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix = ConnectorsApiHost.Prefix(), clientId = "client-1" });
        var (elsewhere, refusedReturn) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/oauth/start", new { returnUrl = "https://evil.example/" });
        var (protocolRelative, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/oauth/start", new { returnUrl = "//evil.example/" });

        var query = await StartAsync(owner, source, null);
        var (wrongState, _) = await CallbackAsync($"code={host.Source.Consent(query["code_challenge"]!)}&state=not-the-state");
        var (noState, _) = await CallbackAsync("code=c");
        var (wrongKey, keyProblem) = await CallbackAsync($"code={host.Source.Consent("another challenge")}&state={Uri.EscapeDataString(query["state"]!)}");

        var again = await StartAsync(owner, source, null);
        var (refused, refusal) = await CallbackAsync($"error=access_denied&state={Uri.EscapeDataString(again["state"]!)}");
        var third = await StartAsync(owner, source, null);
        var (empty, emptyAnswer) = await CallbackAsync($"state={Uri.EscapeDataString(third["state"]!)}");
        var (_, unsigned) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{source}");

        (elsewhere, refusedReturn.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, ConnectorErrors.OAuthInvalid));
        protocolRelative.Should().Be(HttpStatusCode.BadRequest);
        (wrongState, noState).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest));
        wrongKey.Should().Be(HttpStatusCode.BadRequest, keyProblem);
        keyProblem.Should().Contain("proof key");
        refused.Should().Be(HttpStatusCode.BadRequest);
        refusal.Should().Contain("access_denied");
        (empty, emptyAnswer.Contains("no code", StringComparison.Ordinal)).Should().Be((HttpStatusCode.BadRequest, true));
        unsigned.GetProperty("hasCredential").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task A_source_without_oauth_or_without_a_client_id__cannot_start_the_flow()
    {
        using var owner = await host.OwnerAsync();
        var noClient = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix = ConnectorsApiHost.Prefix() });

        var (status, problem) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{noClient}/oauth/start", new { });
        var (missing, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{IdFactoryGuid()}/oauth/start", new { });

        (status, problem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, ConnectorErrors.DataSourceInvalid));
        missing.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_token__is_renewed_before_it_expires__and_when_the_source_refuses_it()
    {
        using var owner = await host.OwnerAsync();
        var prefix = ConnectorsApiHost.Prefix();
        host.Add(prefix, 1);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);

        // A token that lasts less than the renewal margin is renewed before the sync uses it.
        host.Source.TokenLifetime = TimeSpan.FromMinutes(2);
        var source = await SignedInAsync(owner, prefix);
        host.Source.TokenLifetime = TimeSpan.FromHours(1);
        var refreshes = host.Source.Refreshes;
        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset);
        var first = (await ConnectorsApiHost.RunsAsync(owner, source, link, 1))[0];
        var afterExpiry = host.Source.Refreshes;
        var (_, renewed) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{source}");

        // A token the source refuses, though not expired, is renewed once and the sync goes on.
        host.Source.AcceptedToken = "a token given to another client";
        try
        {
            host.Add(prefix, 2);
            await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links/{link}:sync");
            var second = (await ConnectorsApiHost.RunsAsync(owner, source, link, 2))[0];

            first.GetProperty("status").GetString().Should().Be("succeeded");
            afterExpiry.Should().Be(refreshes + 1);
            renewed.GetProperty("credentialExpiresAt").GetDateTimeOffset().Should().BeAfter(TimeProvider.System.GetUtcNow().AddMinutes(30));
            second.GetProperty("status").GetString().Should().Be("succeeded", second.ToString());
            host.Source.Refreshes.Should().Be(afterExpiry + 1, "the refused token was renewed once");
        }
        finally
        {
            host.Source.AcceptedToken = null;
        }
    }

    [Fact]
    public async Task Callers_that_find_a_token_expiring_at_once__renew_it_once()
    {
        using var owner = await host.OwnerAsync();
        host.Source.TokenLifetime = TimeSpan.FromMinutes(2);
        var source = Guid.Parse(await SignedInAsync(owner, ConnectorsApiHost.Prefix()));
        host.Source.TokenLifetime = TimeSpan.FromHours(1);
        var refreshes = host.Source.Refreshes;

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            var fresh = false;
            await host.InTeamAsync(async services =>
                fresh = (await services.GetRequiredService<OAuthFlowService>().EnsureFreshAsync(source, refused: false, TestContext.Current.CancellationToken)).IsSuccess);
            return fresh;
        })));

        results.Should().OnlyContain(fresh => fresh);
        host.Source.Refreshes.Should().Be(refreshes + 1, "the others waited for the lock and found the token renewed");
    }

    [Fact]
    public async Task A_revoked_grant__marks_the_source_as_needing_its_owner_to_sign_in_again()
    {
        using var owner = await host.OwnerAsync();
        var prefix = ConnectorsApiHost.Prefix();
        host.Add(prefix, 1);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        host.Source.TokenLifetime = TimeSpan.FromMinutes(2);
        var source = await SignedInAsync(owner, prefix);
        host.Source.TokenLifetime = TimeSpan.FromHours(1);
        host.Source.Revoked = true;
        try
        {
            var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset);
            var run = (await ConnectorsApiHost.RunsAsync(owner, source, link, 1))[0];
            var (_, revoked) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{source}");

            run.GetProperty("status").GetString().Should().Be("failed");
            run.GetProperty("error").GetString().Should().Contain("sign in again");
            revoked.GetProperty("status").GetString().Should().Be("needs_authorization");

            // Signing in again makes it active.
            host.Source.Revoked = false;
            var query = await StartAsync(owner, source, null);
            await CallbackAsync($"code={host.Source.Consent(query["code_challenge"]!)}&state={Uri.EscapeDataString(query["state"]!)}");
            var (_, active) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{source}");
            active.GetProperty("status").GetString().Should().Be("active");
        }
        finally
        {
            host.Source.Revoked = false;
        }
    }

    private static string IdFactoryGuid() => SharedKernel.Ids.IdFactory.System.NewGuid().ToString();

    private static async Task<Dictionary<string, Microsoft.Extensions.Primitives.StringValues>> StartAsync(PrismRagClient owner, string source, string? returnUrl)
    {
        var (status, started) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/oauth/start", new { returnUrl });
        status.Should().Be(HttpStatusCode.OK, started.ToString());
        var url = new Uri(started.GetProperty("authorizationUrl").GetString()!);
        url.GetLeftPart(UriPartial.Path).Should().Be("https://auth.fake.example/authorize");
        return QueryHelpers.ParseQuery(url.Query);
    }

    // The browser comes back from the consent page, signed in to nothing.
    private async Task<(HttpStatusCode Status, string Answer)> CallbackAsync(string query)
    {
        // The test server's own client, which does not follow the redirect to the web client.
        using var anonymous = ((TestServer)host.Host.App.Services.GetRequiredService<IServer>()).CreateClient();
        anonymous.BaseAddress = host.Host.Address;
        using var response = await anonymous.GetAsync(new Uri($"{Callback}?{query}", UriKind.Relative), TestContext.Current.CancellationToken);
        var answer = response.Headers.Location?.OriginalString ?? await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, answer);
    }

    // A data source signed in through the flow.
    private async Task<string> SignedInAsync(PrismRagClient owner, string prefix)
    {
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix, clientId = "client-1" });
        var query = await StartAsync(owner, source, null);
        var (status, answer) = await CallbackAsync($"code={host.Source.Consent(query["code_challenge"]!)}&state={Uri.EscapeDataString(query["state"]!)}");
        status.Should().Be(HttpStatusCode.Redirect, answer);
        return source;
    }
}
