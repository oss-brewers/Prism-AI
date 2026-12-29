using System.Net;
using System.Text.Json;
using Prism.Studio.Identity.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// The deletion of an account (FR-ID-042, WP-9.1) through the whole API, with the workers that run its job: once it
/// completes, no table holds the user's address, name or conversations, their personal workspace's index records are
/// gone, and the address can register again; a workspace the user owns must be transferred or deleted first.
/// </summary>
[Trait("Category", "Integration")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class AccountDeletionTests(PostgresFixture server) : IAsyncLifetime
{
    private LifecycleApi _api = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _api = await LifecycleApi.StartAsync(server, workers: true);

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task After_completion__no_personal_data_remains_in_any_table_or_the_index__and_the_address_registers_again()
    {
        var marker = $"marker{IdFactory.System.NewGuid():N}";
        var owner = await _api.SignUpAsync("Owner");
        var user = await _api.SignUpAsync($"Zoe {marker}");
        var team = await LifecycleApi.TeamAsync(owner, "Team", (user, "editor"));

        // Their own data: a document in their personal workspace, indexed; a conversation of theirs in the team; a key.
        var (personalDataset, dimensions) = await LifecycleApi.DatasetAsync(user, user.Personal);
        var document = await LifecycleApi.UploadAsync(user, user.Personal, personalDataset, $"{marker}.txt", $"The private diary of {marker}.", parse: true);
        await LifecycleApi.IndexedAsync(user, user.Personal, personalDataset, document);
        (await _api.RecordsAsync(dimensions, user.Personal, personalDataset)).Should().BePositive();
        var instance = $"chat-{IdFactory.System.NewGuid():N}";
        owner.Browser.Workspace = team;
        (await owner.Browser.PostAsync("/api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = instance, apiKey = ScriptedModelProvider.ValidKey })).StatusCode.Should().Be(HttpStatusCode.Created);
        user.Browser.Workspace = team;
        var assistant = (await LifecycleApi.ReadAsync<JsonElement>(await user.Browser.PostAsync("/api/v1/assistants", new { name = $"assistant {marker}", chatModel = $"{ScriptedModelProvider.ChatModel}@{instance}@{ScriptedModelProvider.ProviderId}" }))).GetProperty("id").GetString();
        (await user.Browser.PostAsync($"/api/v1/assistants/{assistant}/conversations", new { title = $"conversation {marker}" })).StatusCode.Should().Be(HttpStatusCode.Created);
        (await user.Browser.PostAsync("/api/v1/api-keys", new CreateApiKeyRequest($"key {marker}", ["datasets:read"]))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await _api.TextOccurrencesAsync(user.Email)).Should().NotBeEmpty("the scan must find the address while the account exists");

        user.Browser.Workspace = null;
        var deletion = await user.Browser.SendAsync(HttpMethod.Delete, "/api/v1/me", new DeleteAccountRequest(user.Email.ToUpperInvariant(), ApiTestHost.Password));
        var afterwards = await user.Browser.GetAsync("/api/v1/me");
        await _api.CompletedAsync("account.deletion_completed", user.Id.ToString());
        await _api.CompletedAsync("workspace.deletion_completed", user.Personal.ToString());

        deletion.StatusCode.Should().Be(HttpStatusCode.Accepted);
        afterwards.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the session ends with the account");
        (await _api.TextOccurrencesAsync(user.Email)).Should().BeEmpty("no table keeps the address");

        // The other modules remove what they keep of the user when the deletion event reaches them, after the job.
        IReadOnlyDictionary<string, long> left = new Dictionary<string, long>();
        try
        {
            await Eventually.BecomesTrueAsync(async () => (left = await _api.TextOccurrencesAsync(marker)).Count == 0, "the modules handle the deletion event", TimeSpan.FromMinutes(1), Cancellation);
        }
        catch (EventuallyException)
        {
            // The assertion below names what is left.
        }

        left.Should().BeEmpty("no table keeps the name, the conversations, the assistants or the documents");
        (await _api.RecordsAsync(dimensions, user.Personal, personalDataset)).Should().Be(0, "the personal workspace's index records go with it");

        var again = _api.NewBrowser();
        await again.RefreshAntiforgeryAsync();
        (await again.PostAsync("/api/v1/auth/register", new RegisterRequest(user.Email, ApiTestHost.Password, "Zoe again"))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await again.PostAsync("/api/v1/auth/sign-in", new SignInRequest(user.Email, ApiTestHost.Password))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await LifecycleApi.ReadAsync<ProfileResponse>(await again.GetAsync("/api/v1/me"))).Id.Should().NotBe(user.Id, "the address belongs to a new account");
    }

    [Fact]
    public async Task An_owned_workspace__must_be_transferred_first__and_the_confirmation_must_match()
    {
        var user = await _api.SignUpAsync("Founder");
        var partner = await _api.SignUpAsync("Partner");
        var name = $"Acme {IdFactory.System.NewGuid():N}";
        var team = await LifecycleApi.TeamAsync(user, name, (partner, "admin"));

        var owning = await user.Browser.SendAsync(HttpMethod.Delete, "/api/v1/me", new DeleteAccountRequest(user.Email, ApiTestHost.Password));
        var wrongAddress = await user.Browser.SendAsync(HttpMethod.Delete, "/api/v1/me", new DeleteAccountRequest(partner.Email, ApiTestHost.Password));
        var wrongPassword = await user.Browser.SendAsync(HttpMethod.Delete, "/api/v1/me", new DeleteAccountRequest(user.Email, "not the passphrase"));
        (await user.Browser.PostAsync($"/api/v1/workspaces/{team}/transfer", new TransferOwnershipRequest(partner.Id))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var transferred = await user.Browser.SendAsync(HttpMethod.Delete, "/api/v1/me", new DeleteAccountRequest(user.Email, ApiTestHost.Password));
        await _api.CompletedAsync("account.deletion_completed", user.Id.ToString());
        partner.Browser.Workspace = team;
        var members = await LifecycleApi.ReadAsync<List<MemberResponse>>(await partner.Browser.GetAsync($"/api/v1/workspaces/{team}/members"));

        owning.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await LifecycleApi.CodeOfAsync(owning)).Should().Be(IdentityErrorCodes.OwnsWorkspaces);
        (await owning.Content.ReadAsStringAsync(Cancellation)).Should().Contain(name);
        (await LifecycleApi.CodeOfAsync(wrongAddress)).Should().Be(IdentityErrorCodes.DeletionUnconfirmed);
        (await LifecycleApi.CodeOfAsync(wrongPassword)).Should().Be(IdentityErrorCodes.DeletionUnconfirmed);
        transferred.StatusCode.Should().Be(HttpStatusCode.Accepted);
        members.Select(member => member.UserId).Should().Equal(partner.Id);
    }
}
