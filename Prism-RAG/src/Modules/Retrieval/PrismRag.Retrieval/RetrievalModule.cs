using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PrismRag.Infrastructure.Api;
using PrismRag.Retrieval.Analysis;

namespace PrismRag.Retrieval;

/// <summary>
/// The Retrieval module as a host sees it: query analysis (WP-4.1), with ranking and the retrieval service to follow in
/// WP-4.2 and WP-4.3.
/// </summary>
public static class RetrievalModule
{
    /// <summary>Registers the module: its validated settings, the query analyser with its term weighting, synonyms and statistics.</summary>
    public static IServiceCollection AddRetrievalModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<RetrievalOptions>().Bind(configuration.GetSection(RetrievalOptions.Section))
            .Validate(options => options.Problem() is null, $"{RetrievalOptions.Section}: the settings of query analysis are not valid.").ValidateOnStart();
        services.TryAddSingleton(provider => provider.GetRequiredService<IOptions<RetrievalOptions>>().Value.Analysis);
        services.TryAddSingleton<ITermWeighter, TermWeighter>();
        services.TryAddSingleton<ICorpusStatistics, NoCorpusStatistics>();
        services.TryAddSingleton<BundledSynonymProvider>();
        services.TryAddScoped<WorkspaceSynonymProvider>();
        services.TryAddScoped<ISynonymProvider, CompositeSynonymProvider>();
        services.TryAddScoped<IQueryAnalyzer, QueryAnalyzer>();
        services.AddSetting(RetrievalSettings.Synonyms);
        return services;
    }
}
