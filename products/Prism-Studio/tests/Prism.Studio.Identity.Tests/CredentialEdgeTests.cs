using PrismRag.Abstractions.Access;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// The limits of API keys and embed tokens (FR-ID-030, FR-ID-031) called as the endpoints call them: the longest name and
/// the soonest expiry, the forms of a resource scope and of an origin, the words of each refusal, the caller's keys newest
/// first, and the embed tokens as the module that owns a resource sees them (<see cref="IEmbedTokens"/>).
/// </summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class CredentialEdgeTests(PostgresFixture server) : IAsyncLifetime
{
    private const string Origin = "https://example.com";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
    private WorkspaceApi _api = null!;
    private UserId _owner;
    private WorkspaceId _workspace;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _api = await WorkspaceApi.StartAsync(server, _time);
        (_, _owner) = await _api.SignedInAsync("owner@example.com", "Owner");
        _workspace = (await _api.App.Services.GetRequiredService<IMembershipLookup>().PersonalWorkspaceOfAsync(_owner, Cancellation))!.Value;
    }

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task A_key__takes_the_longest_name__and_refuses_an_expiry_that_is_now__scopes_left_out_and_an_empty_resource_list()
    {
        var now = _time.GetUtcNow();

        var longest = await _api.SendAsUserAsync(new CreateApiKeyCommand(_owner, _workspace, new string('k', ApiKey.MaximumNameLength), ["datasets:read"], null, null));
        var refused = await _api.SendAsUserAsync(new CreateApiKeyCommand(_owner, _workspace, new string('k', ApiKey.MaximumNameLength + 1), null!, now, []));
        var halfScope = await _api.SendAsUserAsync(new CreateApiKeyCommand(_owner, _workspace, "ci", ["datasets:read"], now.AddSeconds(1), ["dataset:", ":d1"]));

        longest.IsSuccess.Should().BeTrue();
        Fields(refused.Error).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["name"] = $"Enter a name of 1 to {ApiKey.MaximumNameLength} characters.",
            ["scopes"] = $"Choose one or more of {string.Join(", ", Scopes.All)}.",
            ["expiresAt"] = "Choose a time in the future, or none.",
            ["resourceScope"] = "List resources as kind:id, or leave the list out.",
        });
        Fields(halfScope.Error).Keys.Should().Equal("resourceScope");
    }

    [Fact]
    public async Task The_callers_keys__are_listed_newest_first__in_the_workspace_asked_about_only()
    {
        var first = await _api.SendAsUserAsync(new CreateApiKeyCommand(_owner, _workspace, "first", ["datasets:read"], null, null));
        _time.Advance(TimeSpan.FromMinutes(1));
        var second = await _api.SendAsUserAsync(new CreateApiKeyCommand(_owner, _workspace, "second", ["datasets:read"], null, null));
        var (_, other) = await _api.SignedInAsync("other@example.com", "Other");
        var otherWorkspace = (await _api.App.Services.GetRequiredService<IMembershipLookup>().PersonalWorkspaceOfAsync(other, Cancellation))!.Value;
        await _api.SendAsUserAsync(new CreateApiKeyCommand(other, otherWorkspace, "theirs", ["datasets:read"], null, null));

        var listed = await _api.QueryAsUserAsync(new ListApiKeysQuery(_owner, _workspace));
        var elsewhere = await _api.QueryAsUserAsync(new ListApiKeysQuery(_owner, otherWorkspace));

        listed.Value.Select(key => key.Id).Should().Equal(second.Value.Key.Id, first.Value.Key.Id);
        elsewhere.Value.Should().BeEmpty();
    }

    [Theory]
    [InlineData("https://example.com/", true)]
    [InlineData("http://localhost:5173", true)]
    [InlineData("https://example.com/path", false)]
    [InlineData("https://example.com/?q=1", false)]
    [InlineData("https://example.com/#top", false)]
    [InlineData("ftp://example.com", false)]
    [InlineData("example.com", false)]
    public async Task An_origin__is_a_scheme_and_a_host_only(string origin, bool taken)
    {
        var issued = await _api.SendAsUserAsync(new IssueEmbedTokenCommand(_owner, _workspace, "assistant", "a1", [origin], _time.GetUtcNow().AddDays(1)));

        if (taken)
        {
            issued.IsSuccess.Should().BeTrue();
        }
        else
        {
            Fields(issued.Error).Should().Equal(new Dictionary<string, string> { ["allowedOrigins"] = "List the origins of the pages that embed it, such as https://example.com." });
        }
    }

    [Fact]
    public async Task An_embed_token__takes_an_id_of_a_hundred_characters__and_refuses_longer__an_expiry_that_is_now__and_no_origin__in_words()
    {
        var now = _time.GetUtcNow();

        var longest = await _api.SendAsUserAsync(new IssueEmbedTokenCommand(_owner, _workspace, "agent", new string('i', 100), [Origin], now.AddSeconds(1)));
        var refused = await _api.SendAsUserAsync(new IssueEmbedTokenCommand(_owner, _workspace, "dataset", new string('i', 101), null!, now));

        longest.IsSuccess.Should().BeTrue();
        Fields(refused.Error).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["resourceKind"] = "The kind is one of assistant, agent, search_app.",
            ["resourceId"] = "Name the resource by its id.",
            ["allowedOrigins"] = "List the origins of the pages that embed it, such as https://example.com.",
            ["expiresAt"] = "Choose a time in the future.",
        });
    }

    [Fact]
    public async Task The_origins_of_a_token__are_given_while_it_is_usable__and_for_nothing_else()
    {
        var tokens = _api.App.Services.CreateScope().ServiceProvider.GetRequiredService<IEmbedTokens>();
        var issued = await tokens.IssueAsync(_owner, _workspace, new IssueEmbedTokenRequest("search_app", "s1", [Origin + "/", "https://Other.example"], _time.GetUtcNow().AddHours(1)), Cancellation);
        var token = issued.Value.Token;
        var tampered = token[..^4] + (token[^4..] == "AAAA" ? "BBBB" : "AAAA");

        var origins = await tokens.OriginsAsync(token, Cancellation);
        var forTampered = await tokens.OriginsAsync(tampered, Cancellation);
        var forNothing = await tokens.OriginsAsync(" ", Cancellation);
        var forGarbage = await tokens.OriginsAsync("pet_not-a-token", Cancellation);
        _time.Advance(TimeSpan.FromHours(1));
        var expired = await tokens.OriginsAsync(token, Cancellation);

        origins.Should().Equal(Origin, "https://Other.example");
        forTampered.Should().BeNull();
        forNothing.Should().BeNull();
        forGarbage.Should().BeNull();
        expired.Should().BeNull();
        await FluentActions.Awaiting(() => tokens.IssueAsync(_owner, _workspace, null!, Cancellation)).Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task A_token__is_revoked_through_its_own_resource_only()
    {
        var tokens = _api.App.Services.CreateScope().ServiceProvider.GetRequiredService<IEmbedTokens>();
        var issued = (await tokens.IssueAsync(_owner, _workspace, new IssueEmbedTokenRequest("assistant", "a1", [Origin], _time.GetUtcNow().AddDays(1)), Cancellation)).Value;

        var otherId = await tokens.RevokeAsync(_owner, _workspace, "assistant", "a2", issued.Id, Cancellation);
        var otherKind = await tokens.RevokeAsync(_owner, _workspace, "agent", "a1", issued.Id, Cancellation);
        var otherWorkspace = await tokens.RevokeAsync(_owner, WorkspaceId.New(), "assistant", "a1", issued.Id, Cancellation);
        var stillOpen = await tokens.OriginsAsync(issued.Token, Cancellation);
        var revoked = await tokens.RevokeAsync(_owner, _workspace, "assistant", "a1", issued.Id, Cancellation);

        otherId.Error.Code.Should().Be(CredentialErrorCodes.EmbedTokenNotFound);
        otherKind.Error.Code.Should().Be(CredentialErrorCodes.EmbedTokenNotFound);
        otherWorkspace.Error.Code.Should().Be(CredentialErrorCodes.EmbedTokenNotFound);
        stillOpen.Should().Equal(Origin);
        revoked.IsSuccess.Should().BeTrue();
        (await tokens.OriginsAsync(issued.Token, Cancellation)).Should().BeNull();
    }

    [Fact]
    public async Task A_token__is_admitted_from_the_platforms_own_origin__as_well_as_those_it_allows()
    {
        var issued = (await _api.SendAsUserAsync(new IssueEmbedTokenCommand(_owner, _workspace, "assistant", "a1", [Origin], _time.GetUtcNow().AddDays(1)))).Value;

        var own = await _api.QueryAsUserAsync(new ValidateEmbedTokenQuery(issued.Token, "https://rag.example.test/", "https://rag.example.test"));
        var stranger = await _api.QueryAsUserAsync(new ValidateEmbedTokenQuery(issued.Token, "https://evil.example", "https://rag.example.test"));
        var noSelf = await _api.QueryAsUserAsync(new ValidateEmbedTokenQuery(issued.Token, "https://rag.example.test", ""));
        var empty = await _api.QueryAsUserAsync(new ValidateEmbedTokenQuery(" ", Origin));

        own.Value.Should().Be(new EmbedGrant(_workspace, "assistant", "a1") { TokenId = issued.Id });
        stranger.Error.Code.Should().Be(CredentialErrorCodes.EmbedTokenInvalid);
        noSelf.Error.Code.Should().Be(CredentialErrorCodes.EmbedTokenInvalid);
        empty.Error.Code.Should().Be(CredentialErrorCodes.EmbedTokenInvalid);
    }

    private static Dictionary<string, string> Fields(Error error) =>
        ((ValidationError)error).Errors.ToDictionary(field => field.Key, field => string.Join(" | ", field.Value), StringComparer.Ordinal);
}

internal static class ApiQueries
{
    /// <summary>Sends a query in a scope of the application's own, as an endpoint would.</summary>
    public static async Task<Result<T>> QueryAsUserAsync<T>(this WorkspaceApi api, IQuery<T> query)
    {
        await using var scope = api.App.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IDispatcher>().QueryAsync(query, TestContext.Current.CancellationToken);
    }
}
