using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// The audit coverage of FR-ID-040 (WP-9.1) through the whole API: every security-relevant action of the list (signing
/// in, locally and through a provider, and out; making and revoking a key; changing a sharing scope; inviting, changing
/// the role of and removing a member; deleting a dataset, a workspace and an account) writes exactly one audit record,
/// with its actor, its target and its outcome.
/// </summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class AuditCoverageTests(PostgresFixture server) : IAsyncLifetime
{
    private readonly FakeIdentityProvider _provider = new();
    private LifecycleApi _api = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        const string Provider = "Prism:Rag:Identity:ExternalProviders:corp";
        _api = await LifecycleApi.StartAsync(
            server,
            workers: false,
            new Dictionary<string, string?>
            {
                [$"{Provider}:Authority"] = FakeIdentityProvider.Authority,
                [$"{Provider}:ClientId"] = FakeIdentityProvider.ClientId,
                [$"{Provider}:ClientSecret"] = FakeIdentityProvider.ClientSecret,
            },
            builder => builder.Services.AddHttpClient(ExternalLoginService.ClientName).ConfigurePrimaryHttpMessageHandler(() => _provider));
    }

    public async ValueTask DisposeAsync()
    {
        await _api.DisposeAsync();
        _provider.Dispose();
    }

    [Fact]
    public async Task Each_listed_action__yields_exactly_one_audit_event_with_actor_target_and_outcome()
    {
        var owner = await _api.SignUpAsync("Owner");
        var member = await _api.SignUpAsync("Member");
        var leaving = await _api.SignUpAsync("Leaving");
        var team = await LifecycleApi.TeamAsync(owner, "Team", (member, "viewer"));
        var (dataset, _) = await LifecycleApi.DatasetAsync(owner, team, "private");
        var doomed = await LifecycleApi.TeamAsync(owner, "Doomed");
        owner.Browser.Workspace = team;
        var failures = new List<string>();

        await ExpectAsync("auth.sign_in", "user", owner.Id.ToString(), owner.Id.Value, () => owner.Browser.PostAsync("/api/v1/auth/sign-in", new SignInRequest(owner.Email, ApiTestHost.Password)));
        await owner.Browser.RefreshAntiforgeryAsync();
        var external = _api.NewBrowser();
        await ExpectAsync("auth.external_sign_in", "provider", "corp", null, async () =>
        {
            var start = await external.GetAsync("/api/v1/auth/external/corp/start");
            return await external.GetAsync(_provider.Authorize(start.Headers.Location!, new FakePerson("subject-audit", "audited@example.com", EmailVerified: true, "Audited")).PathAndQuery);
        });
        var key = Guid.Empty;
        await ExpectAsync("api_key.create", "api_key", null, owner.Id.Value, async () =>
        {
            var created = await owner.Browser.PostAsync("/api/v1/api-keys", new CreateApiKeyRequest("audited", ["datasets:read"]));
            key = (await LifecycleApi.ReadAsync<CreatedApiKeyResponse>(created)).Key.Id;
            return created;
        });
        await ExpectAsync("api_key.revoke", "api_key", key.ToString(), owner.Id.Value, () => owner.Browser.DeleteAsync($"/api/v1/api-keys/{key}"));
        var current = await owner.Browser.GetAsync($"/api/v1/datasets/{dataset}");
        owner.Browser.Headers["If-Match"] = current.Headers.ETag!.Tag;
        await ExpectAsync("dataset.sharing_change", "dataset", dataset, owner.Id.Value, () => owner.Browser.PatchAsync($"/api/v1/datasets/{dataset}", new { sharingScope = "workspace" }));
        owner.Browser.Headers.Remove("If-Match");
        await ExpectAsync("workspace.member_invite", "workspace", team.ToString(), owner.Id.Value, () => owner.Browser.PostAsync($"/api/v1/workspaces/{team}/invitations", new InviteMemberRequest("invited@example.com")));
        await ExpectAsync("workspace.member_role_change", "user", member.Id.ToString(), owner.Id.Value, () => owner.Browser.PatchAsync($"/api/v1/workspaces/{team}/members/{member.Id}", new ChangeMemberRoleRequest("editor")));
        await ExpectAsync("workspace.member_remove", "user", member.Id.ToString(), owner.Id.Value, () => owner.Browser.DeleteAsync($"/api/v1/workspaces/{team}/members/{member.Id}"));
        await ExpectAsync("dataset.delete", "dataset", dataset, owner.Id.Value, () => owner.Browser.DeleteAsync($"/api/v1/datasets/{dataset}"));
        owner.Browser.Workspace = null;
        await ExpectAsync("workspace.delete", "workspace", doomed.ToString(), owner.Id.Value, () => owner.Browser.DeleteAsync($"/api/v1/workspaces/{doomed}"));
        await ExpectAsync("account.delete", "user", leaving.Id.ToString(), leaving.Id.Value, () => leaving.Browser.SendAsync(HttpMethod.Delete, "/api/v1/me", new DeleteAccountRequest(leaving.Email, ApiTestHost.Password)));
        await ExpectAsync("auth.sign_out", "user", owner.Id.ToString(), owner.Id.Value, () => owner.Browser.PostAsync("/api/v1/auth/sign-out", null));

        failures.Should().BeEmpty();

        // Calls the action, and checks that it added exactly one record of it, and none of any other action, with the
        // outcome success, the actor (or, for a sign-in through a provider, the account it signed in) and the target.
        async Task ExpectAsync(string action, string kind, string? target, Guid? actor, Func<Task<HttpResponseMessage>> call)
        {
            var before = await CountsAsync();
            var response = await call();
            var after = await CountsAsync();
            var added = after.Where(pair => pair.Value != before.GetValueOrDefault(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value - before.GetValueOrDefault(pair.Key));
            if (added.Count != 1 || added.GetValueOrDefault(action) != 1)
            {
                failures.Add($"{action}: {(int)response.StatusCode}, records added {string.Join(", ", added.Select(pair => $"{pair.Key} {pair.Value}"))}");
                return;
            }

            var (outcome, recordedActor, recordedKind, recordedTarget) = await LastAsync(action);
            if (outcome != "success" || recordedActor is null || (actor is { } expected && recordedActor != expected) || recordedKind != kind || recordedTarget is null || (target is not null && recordedTarget != target))
            {
                failures.Add($"{action}: outcome {outcome}, actor {recordedActor}, target {recordedKind} {recordedTarget}");
            }
        }
    }

    [Fact]
    public async Task A_refused_external_sign_in__is_audited_as_a_failure_with_its_reason()
    {
        var browser = _api.NewBrowser();
        var start = await browser.GetAsync("/api/v1/auth/external/corp/start");

        var callback = await browser.GetAsync(_provider.Authorize(start.Headers.Location!, new FakePerson("subject-unverified", "unverified@example.com", EmailVerified: false, "Unverified")).PathAndQuery);

        callback.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var (outcome, actor, kind, target) = await LastAsync("auth.external_sign_in");
        (outcome, actor, kind, target).Should().Be(("failure", (Guid?)null, "provider", "corp"));
        (await _api.ScalarAsync("SELECT count(*) FROM audit_events WHERE action = 'auth.external_sign_in' AND details ->> 'reason' = @p0", IdentityErrorCodes.ExternalEmailUnverified)).Should().Be(1);
    }

    private async Task<Dictionary<string, long>> CountsAsync()
    {
        await using var connection = new NpgsqlConnection(_api.Database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand("SELECT action, count(*) FROM audit_events GROUP BY action", connection);
        await using var reader = await command.ExecuteReaderAsync(Cancellation);
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        while (await reader.ReadAsync(Cancellation))
        {
            counts[reader.GetString(0)] = reader.GetInt64(1);
        }

        return counts;
    }

    private async Task<(string Outcome, Guid? Actor, string? Kind, string? Target)> LastAsync(string action)
    {
        await using var connection = new NpgsqlConnection(_api.Database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand("SELECT outcome, actor, target_kind, target_id FROM audit_events WHERE action = @action ORDER BY sequence DESC LIMIT 1", connection);
        command.Parameters.AddWithValue("action", action);
        await using var reader = await command.ExecuteReaderAsync(Cancellation);
        await reader.ReadAsync(Cancellation);
        return (
            reader.GetString(0),
            await reader.IsDBNullAsync(1, Cancellation) ? null : reader.GetGuid(1),
            await reader.IsDBNullAsync(2, Cancellation) ? null : reader.GetString(2),
            await reader.IsDBNullAsync(3, Cancellation) ? null : reader.GetString(3));
    }
}
