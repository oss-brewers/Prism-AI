using PrismRag.Abstractions.Access;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Conversations.Application;
using PrismRag.Conversations.Contracts;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Tests;

/// <summary>The refusals and edges of search apps: unknown apps and callers without a user, sharing, and the datasets an embed token opens.</summary>
[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class SearchAppEdgeTests : IClassFixture<SearchHost>, IDisposable
{
    private readonly SearchHost _fixture;

    public SearchAppEdgeTests(SearchHost fixture)
    {
        _fixture = fixture;
        fixture.Reset();
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Reset();

    private async Task<T> InWorkspaceAsync<T>(Func<IServiceProvider, Task<T>> work, UserId? user = null)
    {
        await using var scope = _fixture.Host.App.Services.CreateAsyncScope();
        using var acting = user is { } given ? WorkspaceScope.Begin(WorkspaceId.Parse(_fixture.Team), given, WorkspaceRole.Owner) : WorkspaceScope.Begin(WorkspaceId.Parse(_fixture.Team));
        return await work(scope.ServiceProvider);
    }

    [Fact]
    public async Task An_unknown_app__is_not_found_by_every_operation__and_a_caller_without_a_user_creates_and_issues_nothing()
    {
        var unknown = IdFactory.System.NewGuid();
        var request = new SearchAppRequest("Edge") { Datasets = [DatasetId.New()] };

        var withUser = await InWorkspaceAsync(async services =>
        {
            var apps = services.GetRequiredService<SearchApps>();
            return new[]
            {
                (await apps.UpdateAsync(unknown, request, Cancellation)).Error.Code,
                (await apps.DeleteAsync(unknown, Cancellation)).Error.Code,
                (await apps.PublishingAsync(unknown, Cancellation)).Error.Code,
                (await apps.SetPublishingAsync(unknown, new SearchAppPublishSettingsDto(true), Cancellation)).Error.Code,
                (await apps.IssueAsync(unknown, new IssueSearchAppEmbedTokenRequest([], new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero)), Cancellation)).Error.Code,
            };
        }, UserId.New());
        var withoutUser = await InWorkspaceAsync(async services =>
        {
            var apps = services.GetRequiredService<SearchApps>();
            return new[]
            {
                (await apps.CreateAsync(request, Cancellation)).Error.Code,
                (await apps.IssueAsync(unknown, new IssueSearchAppEmbedTokenRequest([], new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero)), Cancellation)).Error.Code,
                (await apps.RevokeAsync(unknown, IdFactory.System.NewGuid(), Cancellation)).Error.Code,
            };
        });

        withUser.Should().OnlyContain(code => code == SearchAppErrors.NotFound);
        withoutUser.Should().Equal(PermissionErrorCodes.Forbidden, SearchAppErrors.NotFound, SearchAppErrors.NotFound);
    }

    [Fact]
    public async Task Sharing_an_app__is_its_owner_s__and_an_editor_may_change_the_rest()
    {
        using var owner = await _fixture.OwnerAsync();
        using var editor = await _fixture.MemberAsync("editor");
        var app = await SearchHost.AppAsync(owner, new { summary = false, related = false, mindMap = false }, sharing: "workspace");
        var (_, read, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/search-apps/{app}");
        var datasets = read.GetProperty("datasets");

        var (private_, _, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Put, $"api/v1/search-apps/{app}", new { name = "Edited", datasets, sharingScope = "private" });
        var (renamed, renamedBody, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Put, $"api/v1/search-apps/{app}", new { name = "Edited", datasets });
        var (owned, ownedBody, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/search-apps/{app}", new { name = "Mine again", datasets, sharingScope = "private" });
        var (invalid, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/search-apps/{app}", new { name = " ", datasets });
        var (malformed, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, "api/v1/search-apps/not-a-guid");

        private_.Should().Be(HttpStatusCode.Forbidden);
        renamed.Should().Be(HttpStatusCode.OK, renamedBody.ToString());
        renamedBody.GetProperty("sharingScope").GetString().Should().Be("workspace");
        owned.Should().Be(HttpStatusCode.OK, ownedBody.ToString());
        ownedBody.GetProperty("sharingScope").GetString().Should().Be("private");
        invalid.Should().Be(HttpStatusCode.BadRequest);
        malformed.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_datasets_an_embed_token_opens__are_the_app_s__and_none_for_an_app_that_is_not_there()
    {
        using var owner = await _fixture.OwnerAsync();
        var app = await SearchHost.AppAsync(owner, new { summary = false, related = false, mindMap = false });
        var (_, read, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/search-apps/{app}");

        var (own, unknown, malformed) = await InWorkspaceAsync(async services =>
        {
            var datasets = services.GetServices<IEmbedResourceDatasets>().Single(resource => resource.ResourceKind == SearchAppResources.SearchApp);
            return (
                await datasets.DatasetsAsync(app, Cancellation),
                await datasets.DatasetsAsync(IdFactory.System.NewGuid().ToString(), Cancellation),
                await datasets.DatasetsAsync("not-a-guid", Cancellation));
        });

        own.Select(dataset => dataset.ToString()).Should().Equal(read.GetProperty("datasets").EnumerateArray().Select(dataset => dataset.GetString()));
        unknown.Should().BeEmpty();
        malformed.Should().BeEmpty();
    }

    [Fact]
    public async Task A_search_whose_model_cannot_be_reached__ends_its_stream__after_the_results()
    {
        using var owner = await _fixture.OwnerAsync();
        var app = await SearchHost.AppAsync(owner, new { summary = true, related = false, mindMap = false });
        _fixture.Knowledge.Chunks = [SearchHost.Annual];

        var (status, _, events, body) = await SearchHost.SearchAsync(owner, $"api/v1/search-apps/{app}/search", new { query = "How much leave?" });

        status.Should().Be(HttpStatusCode.OK, body);
        events.Select(item => item.Name).Should().Contain(SearchEvents.Results);
    }
}
