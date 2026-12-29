using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Search;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.AzureAISearch.Tests;

/// <summary>
/// The real service the search kit runs against, when an owner names one. There is no emulator of Azure AI Search, and
/// the tests never hold an account: set <c>PRISM_RAG_TEST_AZURE_SEARCH_ENDPOINT</c> (such as
/// <c>https://my-service.search.windows.net</c>) and <c>PRISM_RAG_TEST_AZURE_SEARCH_API_KEY</c> (an admin key) to run it,
/// and optionally <c>PRISM_RAG_TEST_AZURE_SEARCH_DELAY_SECONDS</c> (2 unless set), the time a write waits to be
/// searchable. Each fixture makes indexes under a prefix of its own and drops them when it is done. Without the endpoint
/// and the key, every case of the kit is skipped.
/// </summary>
internal static class AzureAISearchServer
{
    /// <summary>The variable that names the service's endpoint.</summary>
    public const string EndpointVariable = "PRISM_RAG_TEST_AZURE_SEARCH_ENDPOINT";

    /// <summary>The variable that holds an admin key of the service.</summary>
    public const string KeyVariable = "PRISM_RAG_TEST_AZURE_SEARCH_API_KEY";

    /// <summary>The variable that sets how long a write waits to be searchable, in seconds.</summary>
    public const string DelayVariable = "PRISM_RAG_TEST_AZURE_SEARCH_DELAY_SECONDS";

    private static readonly ServiceProvider _services = new ServiceCollection().AddHttpClient().BuildServiceProvider();

    /// <summary>Why the kit is skipped, or null when a service is named.</summary>
    public static string? Missing =>
        string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EndpointVariable)) || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(KeyVariable))
            ? $"No Azure AI Search service is named: set {EndpointVariable} and {KeyVariable} to run the search kit against one."
            : null;

    /// <summary>The store on the named service, its indexes under a prefix of their own, and some capabilities masked if asked.</summary>
    public static AzureSearchIndexProvider Create(SearchCapabilities masked)
    {
        var delay = Environment.GetEnvironmentVariable(DelayVariable);
        var options = new AzureAISearchOptions
        {
            Endpoint = new Uri(Environment.GetEnvironmentVariable(EndpointVariable)!),
            ApiKey = Environment.GetEnvironmentVariable(KeyVariable),
            IndexPrefix = $"tck-{IdFactory.System.NewGuid():N}-",
            Exhaustive = true,
            VisibilityDelay = TimeSpan.FromSeconds(string.IsNullOrEmpty(delay) ? 2 : double.Parse(delay, CultureInfo.InvariantCulture)),
            Timeout = TimeSpan.FromMinutes(3),
        };
        return new AzureSearchIndexProvider(options, _services.GetRequiredService<IHttpClientFactory>(), TimeProvider.System, null, masked);
    }
}

/// <summary>The store on the named service, with some capabilities masked for the run that proves the platform's fallbacks.</summary>
public abstract class AzureAISearchFixture(SearchCapabilities masked) : SearchIndexFixture
{
    private AzureSearchIndexProvider? _provider;

    public override ISearchIndexProvider Provider => _provider!;

    // A service's free tier holds 10,000 records an index at most; the bulk case writes fewer.
    public override int BulkRecords => 2_000;

    public override ValueTask InitializeAsync()
    {
        if (AzureAISearchServer.Missing is null)
        {
            _provider = AzureAISearchServer.Create(masked);
        }

        return ValueTask.CompletedTask;
    }

    public override async ValueTask DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DropCollectionAsync(SearchKit.Collection, CancellationToken.None);
        }

        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}

public sealed class AzureAISearchSearchIndexFixture() : AzureAISearchFixture(SearchCapabilities.None);

public sealed class AzureAISearchWithoutOptionalCapabilitiesFixture() : AzureAISearchFixture(
    SearchCapabilities.ServerSideFusion | SearchCapabilities.RankFeatures | SearchCapabilities.Highlight | SearchCapabilities.Facets | SearchCapabilities.PartialUpdate);

/// <summary>The whole kit against the named service with every capability the store declares; skipped when none is named.</summary>
[Trait("Category", "Conformance")]
public sealed class AzureAISearchSearchIndexConformance : SearchIndexConformanceTests<AzureAISearchSearchIndexFixture>, IClassFixture<AzureAISearchSearchIndexFixture>
{
    public AzureAISearchSearchIndexConformance(AzureAISearchSearchIndexFixture fixture)
        : base(fixture) => Assert.SkipWhen(AzureAISearchServer.Missing is not null, AzureAISearchServer.Missing ?? string.Empty);
}

/// <summary>The whole kit again with the store's own fusion, rank features, highlighting, facets and patches masked; skipped when no service is named.</summary>
[Trait("Category", "Conformance")]
public sealed class AzureAISearchSearchIndexWithoutOptionalCapabilitiesConformance
    : SearchIndexConformanceTests<AzureAISearchWithoutOptionalCapabilitiesFixture>, IClassFixture<AzureAISearchWithoutOptionalCapabilitiesFixture>
{
    public AzureAISearchSearchIndexWithoutOptionalCapabilitiesConformance(AzureAISearchWithoutOptionalCapabilitiesFixture fixture)
        : base(fixture) => Assert.SkipWhen(AzureAISearchServer.Missing is not null, AzureAISearchServer.Missing ?? string.Empty);
}
