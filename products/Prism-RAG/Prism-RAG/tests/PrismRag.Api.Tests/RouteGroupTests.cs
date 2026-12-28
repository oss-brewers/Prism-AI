using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Server;
using PrismRag.Testing.Plugins;

namespace PrismRag.Api.Tests;

/// <summary>
/// The route groups (C6.6; L11, section 2): every route of the reference host is of a group, a host that maps a subset
/// serves only it and behind its own policy, and the reference host answers the old root as the new one.
/// </summary>
[Trait("Category", "Component")]
public sealed class RouteGroupTests
{
    private const string HostPolicy = "embedding-host";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_route_of_the_reference_host__is_under_rag_v1__and_of_a_group()
    {
        await using var app = await TestApi.StartAsync();

        var routes = Routes(app).ToList();

        routes.Should().NotBeEmpty();
        routes.Where(route => !route.StartsWith(EndpointModuleExtensions.ApiRoot + "/", StringComparison.Ordinal) && !route.StartsWith("/health", StringComparison.Ordinal) && !route.StartsWith("/alive", StringComparison.Ordinal) && !route.StartsWith("/openapi", StringComparison.Ordinal) && !route.StartsWith("/scalar", StringComparison.Ordinal) && !route.StartsWith("/mcp", StringComparison.Ordinal))
            .Should().BeEmpty("every route of Prism-RAG is under /rag/v1");
        routes.Where(route => route.StartsWith(EndpointModuleExtensions.ApiRoot + "/", StringComparison.Ordinal) && PrismRagRouteGroupRules.Of(route) == PrismRagRouteGroups.None)
            .Should().BeEmpty("a new route is given a group in PrismRagRouteGroupRules");
    }

    [Fact]
    public async Task A_host_that_maps_a_subset__serves_only_it__behind_its_own_policy()
    {
        await using var app = await EmbeddingHostAsync(PrismRagRouteGroups.Catalogue | PrismRagRouteGroups.Retrieval);
        using var client = app.GetTestClient();

        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Where(endpoint => (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/').StartsWith(EndpointModuleExtensions.ApiRoot.TrimStart('/'), StringComparison.Ordinal))
            .ToList();
        using var catalogue = await client.GetAsync(new Uri($"{EndpointModuleExtensions.ApiRoot}/catalog/strategies", UriKind.Relative), Cancellation);
        using var datasets = await client.GetAsync(new Uri($"{EndpointModuleExtensions.ApiRoot}/datasets", UriKind.Relative), Cancellation);

        routes.Should().NotBeEmpty();
        routes.Select(route => PrismRagRouteGroupRules.Of(route.RoutePattern.RawText)).Distinct().Should().BeSubsetOf([PrismRagRouteGroups.Catalogue, PrismRagRouteGroups.Retrieval]);
        routes.Should().Contain(route => PrismRagRouteGroupRules.Of(route.RoutePattern.RawText) == PrismRagRouteGroups.Catalogue);
        routes.Should().Contain(route => PrismRagRouteGroupRules.Of(route.RoutePattern.RawText) == PrismRagRouteGroups.Retrieval);
        routes.Should().OnlyContain(route => route.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(data => data.Policy == HostPolicy), "every route is behind the host's policy");
        catalogue.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a route of a mapped group is served, and asks for a credential");
        datasets.StatusCode.Should().Be(HttpStatusCode.NotFound, "a route of a group not mapped is not served");
    }

    [Fact]
    public async Task The_reference_host__answers_the_old_root_as_the_new_one()
    {
        await using var app = await TestApi.StartAsync();
        using var client = app.GetTestClient();

        using var legacy = await client.GetAsync(new Uri($"{EndpointModuleExtensions.LegacyApiRoot}/catalog/strategies", UriKind.Relative), Cancellation);
        using var current = await client.GetAsync(new Uri($"{EndpointModuleExtensions.ApiRoot}/catalog/strategies", UriKind.Relative), Cancellation);

        legacy.StatusCode.Should().Be(current.StatusCode).And.NotBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("/rag/v1/datasets/{datasetId}/documents/{documentId}/chunks", PrismRagRouteGroups.Knowledge)]
    [InlineData("/rag/v1/datasets/{datasetId}/documents:parse", PrismRagRouteGroups.Ingestion)]
    [InlineData("/rag/v1/datasets/{datasetId}/graph/entities", PrismRagRouteGroups.Graph)]
    [InlineData("/rag/v1/datasets/{datasetId}/grants", PrismRagRouteGroups.Access)]
    [InlineData("/rag/v1/memories/{memoryId:guid}/grants", PrismRagRouteGroups.Access)]
    [InlineData("/rag/v1/memories/{memoryId}/items", PrismRagRouteGroups.Memory)]
    [InlineData("/rag/v1/catalog/strategies", PrismRagRouteGroups.Catalogue)]
    [InlineData("/rag/v1/tools/grep-chunks", PrismRagRouteGroups.Tools)]
    [InlineData("/rag/v1/external/retrieval", PrismRagRouteGroups.External)]
    [InlineData("/rag/v1/admin/tenants/{tenant}", PrismRagRouteGroups.Administration)]
    [InlineData("/api/v1/datasets", PrismRagRouteGroups.None)]
    [InlineData("/mcp", PrismRagRouteGroups.None)]
    public void A_route__is_of_the_group_its_path_names(string pattern, PrismRagRouteGroups group) =>
        PrismRagRouteGroupRules.Of(pattern).Should().Be(group);

    private static IEnumerable<string> Routes(WebApplication app) =>
        ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Select(endpoint => "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/'))
            .Distinct(StringComparer.Ordinal);

    // A host that embeds Prism-RAG: its own policy, and the groups it chose.
    private static async Task<WebApplication> EmbeddingHostAsync(PrismRagRouteGroups groups)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(InMemoryPlugin.Settings);
        builder.AddPrismRag(rag => rag.UsePlugins(PluginCatalog.FromAssemblies(typeof(InMemoryPlugin).Assembly)).UseBearerAndKeyAuthentication());
        builder.Services.AddAuthorizationBuilder().AddPolicy(HostPolicy, policy => policy.RequireClaim("host-member", "yes"));

        var app = builder.Build();
        app.UsePrismRag();
        app.MapPrismRag(groups, HostPolicy);
        await app.StartAsync(Cancellation);
        return app;
    }
}
