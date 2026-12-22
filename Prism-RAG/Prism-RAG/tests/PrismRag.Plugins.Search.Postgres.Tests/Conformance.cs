using PrismRag.Abstractions.Search;
using PrismRag.Conformance;

namespace PrismRag.Plugins.Search.Postgres.Tests;

/// <summary>The store on a database of its own, with some capabilities masked for the runs that prove the platform's fallbacks.</summary>
public abstract class PostgresSearchFixture(SearchCapabilities masked) : SearchIndexFixture
{
    private PostgresSearchIndexProvider? _provider;

    public override ISearchIndexProvider Provider => _provider!;

    public override async ValueTask InitializeAsync() => _provider = await SearchServer.CreateAsync(CancellationToken.None, masked);

    public override async ValueTask DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.Database.DisposeAsync();
        }

        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}

public sealed class PostgresSearchIndexFixture() : PostgresSearchFixture(SearchCapabilities.None);

public sealed class PostgresWithoutFusionFixture() : PostgresSearchFixture(SearchCapabilities.ServerSideFusion);

public sealed class PostgresWithoutRankFeaturesFixture() : PostgresSearchFixture(SearchCapabilities.RankFeatures);

public sealed class PostgresWithoutRegexFixture() : PostgresSearchFixture(SearchCapabilities.Regex);

public sealed class PostgresWithoutHighlightFixture() : PostgresSearchFixture(SearchCapabilities.Highlight);

public sealed class PostgresWithoutOptionalCapabilitiesFixture() : PostgresSearchFixture(
    SearchCapabilities.ServerSideFusion | SearchCapabilities.RankFeatures | SearchCapabilities.Regex | SearchCapabilities.Highlight
    | SearchCapabilities.Facets | SearchCapabilities.PartialUpdate);

/// <summary>The whole kit against the store with every capability it declares.</summary>
[Trait("Category", "Conformance")]
public sealed class PostgresSearchIndexConformance(PostgresSearchIndexFixture fixture)
    : SearchIndexConformanceTests<PostgresSearchIndexFixture>(fixture), IClassFixture<PostgresSearchIndexFixture>;

// The whole kit again, each time with capabilities masked: the cases that need them are answered by the reference
// computation of the kit over what the store still does, or skipped where the platform has no fallback.

[Trait("Category", "Conformance")]
public sealed class PostgresSearchIndexWithoutFusionConformance(PostgresWithoutFusionFixture fixture)
    : SearchIndexConformanceTests<PostgresWithoutFusionFixture>(fixture), IClassFixture<PostgresWithoutFusionFixture>;

[Trait("Category", "Conformance")]
public sealed class PostgresSearchIndexWithoutRankFeaturesConformance(PostgresWithoutRankFeaturesFixture fixture)
    : SearchIndexConformanceTests<PostgresWithoutRankFeaturesFixture>(fixture), IClassFixture<PostgresWithoutRankFeaturesFixture>;

[Trait("Category", "Conformance")]
public sealed class PostgresSearchIndexWithoutRegexConformance(PostgresWithoutRegexFixture fixture)
    : SearchIndexConformanceTests<PostgresWithoutRegexFixture>(fixture), IClassFixture<PostgresWithoutRegexFixture>;

[Trait("Category", "Conformance")]
public sealed class PostgresSearchIndexWithoutHighlightConformance(PostgresWithoutHighlightFixture fixture)
    : SearchIndexConformanceTests<PostgresWithoutHighlightFixture>(fixture), IClassFixture<PostgresWithoutHighlightFixture>;

[Trait("Category", "Conformance")]
public sealed class PostgresSearchIndexWithoutOptionalCapabilitiesConformance(PostgresWithoutOptionalCapabilitiesFixture fixture)
    : SearchIndexConformanceTests<PostgresWithoutOptionalCapabilitiesFixture>(fixture), IClassFixture<PostgresWithoutOptionalCapabilitiesFixture>;
