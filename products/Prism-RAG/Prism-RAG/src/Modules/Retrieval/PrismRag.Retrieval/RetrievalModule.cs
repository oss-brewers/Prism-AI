using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Retrieval.Analysis;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Pipeline;
using PrismRag.Retrieval.Ranking;

namespace PrismRag.Retrieval;

/// <summary>
/// The Retrieval module as a host sees it: query analysis (WP-4.1), fusion and ranking (WP-4.2), and the retrieval
/// pipeline behind <see cref="IRetrievalService"/> (WP-4.3), its route (WP-4.4), and citations (WP-4.5).
/// </summary>
public static class RetrievalModule
{
    /// <summary>
    /// Registers the module: its validated settings, the query analyser with its term weighting, synonyms and statistics,
    /// the fusion strategies and the ranker, the built-in steps of the pipeline and the retrieval service.
    /// </summary>
    public static IServiceCollection AddRetrievalModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<RetrievalOptions>().Bind(configuration.GetSection(RetrievalOptions.Section))
            .Validate(options => options.Problem() is null, $"{RetrievalOptions.Section}: the settings of retrieval are not valid.").ValidateOnStart();
        services.TryAddSingleton(provider => provider.GetRequiredService<IOptions<RetrievalOptions>>().Value.Analysis);
        services.TryAddSingleton<ITermWeighter, TermWeighter>();
        services.TryAddSingleton<ICorpusStatistics, NoCorpusStatistics>();
        services.TryAddSingleton<BundledSynonymProvider>();
        services.TryAddScoped<WorkspaceSynonymProvider>();
        services.TryAddScoped<ISynonymProvider, CompositeSynonymProvider>();
        services.TryAddScoped<IQueryAnalyzer, QueryAnalyzer>();
        services.AddSetting(RetrievalSettingKeys.Synonyms);

        // Fusion and ranking (WP-4.2).
        services.TryAddSingleton(provider => provider.GetRequiredService<IOptions<RetrievalOptions>>().Value.Ranking);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IFusionStrategy, WeightedSumFusion>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IFusionStrategy, ReciprocalRankFusion>());
        services.TryAddSingleton<CandidateTokenCache>();
        services.TryAddSingleton<HybridRanker>();
        services.TryAddSingleton<RerankInvoker>();
        services.TryAddScoped<ITagExamples, TagExamples>();
        services.TryAddScoped<QueryTagInference>();
        services.TryAddScoped<ISqlAnswerService, Sql.SqlAnswerService>();
        services.AddModuleDbContext<Evaluation.RetrievalDbContext>();
        services.AddTenantRowEraser("retrieval", "evaluation_runs", "evaluation_sets", "saved_queries");
        services.AddScoped<Evaluation.EvaluationSets>();

        // The pipeline and the service (WP-4.3). A plugin's steps are its IRetrievalStep singletons.
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => provider.GetRequiredService<IOptions<RetrievalOptions>>().Value.Pipeline);
        services.TryAddSingleton<QueryEmbeddingCache>();
        services.TryAddSingleton<QueryModelCache>();
        services.TryAddScoped<QueryModelCalls>();
        services.TryAddSingleton<RetrievalMetrics>();
        services.TryAddEnumerable(
        [
            ServiceDescriptor.Scoped<IBuiltInRetrievalStep, ScopeStep>(),
            ServiceDescriptor.Scoped<IBuiltInRetrievalStep, AclFilterStep>(),
            ServiceDescriptor.Scoped<IBuiltInRetrievalStep, CompiledAccessStep>(),
            ServiceDescriptor.Scoped<IBuiltInRetrievalStep, MultiTurnRewriteStep>(),
            ServiceDescriptor.Scoped<IBuiltInRetrievalStep, ExpansionStep>(),
            ServiceDescriptor.Scoped<IBuiltInRetrievalStep, MetadataFilterStep>(),
            ServiceDescriptor.Scoped<IBuiltInRetrievalStep, QueryAnalysisStep>(),
            ServiceDescriptor.Scoped<IBuiltInRetrievalStep, RecallStep>(),
            ServiceDescriptor.Scoped<IBuiltInRetrievalStep, GenerationGuardStep>(),
            ServiceDescriptor.Scoped<IBuiltInRetrievalStep, RankingStep>(),
            ServiceDescriptor.Scoped<IBuiltInRetrievalStep, ThresholdAndPageStep>(),
            ServiceDescriptor.Scoped<IBuiltInRetrievalStep, ParentExpansionStep>(),
            ServiceDescriptor.Scoped<IBuiltInRetrievalStep, StructureExpansionStep>(),
            ServiceDescriptor.Scoped<IBuiltInRetrievalStep, GraphExpansionStep>(),
            ServiceDescriptor.Scoped<IBuiltInRetrievalStep, ShapeResultsStep>(),
        ]);
        services.TryAddScoped<DocumentAccessFilter>();
        services.TryAddScoped<RetrievalPipeline>();
        services.TryAddScoped<IRetrievalService, RetrievalService>();
        services.AddSingleton<PrismRag.Abstractions.Retrieval.IRetrievalStrategy, HybridStrategy>();
        services.AddSingleton<PrismRag.Abstractions.Retrieval.IRetrievalStrategy, Sql.SqlStrategy>();
        services.TryAddSingleton<StrategyRegistry>();
        services.AddScoped<PrismRag.Templates.Contracts.ITemplateTrialRunner, RetrievalTrial>();
        services.TryAddSingleton(provider => provider.GetRequiredService<IOptions<RetrievalOptions>>().Value.Reading);
        services.TryAddScoped<IChunkReader, Reading.ChunkReader>();
        services.TryAddScoped<IRetrievalToolset, RetrievalToolset>();
        services.TryAddScoped<IAnswerService>(provider => new Answers.AnswerService(provider.GetRequiredService<IRetrievalService>(), provider.GetRequiredService<PrismRag.Abstractions.Models.IModelResolver>(), provider.GetRequiredService<ICitationService>(), provider.GetService<PrismRag.Abstractions.Models.ITokenCounterProvider>(), provider.GetService<PrismRag.Templates.Contracts.ITemplateResolver>()));
        services.AddDataProtection();
        services.TryAddScoped<IPassageRefs, Reading.PassageRefService>();
        services.TryAddScoped<IDatasetDirectory, DatasetDirectory>();
        services.AddEndpointModule<Endpoints.RetrievalEndpointModule>();
        services.AddEndpointModule<Endpoints.AnswerEndpointModule>();
        services.AddEndpointModule<Endpoints.ToolEndpointModule>();
        services.TryAddScoped<Endpoints.ToolCaller>();
        services.AddEndpointModule<Endpoints.EvaluationEndpointModule>();

        // Citations (WP-4.5).
        services.TryAddSingleton(provider => provider.GetRequiredService<IOptions<RetrievalOptions>>().Value.Citations);
        services.TryAddScoped<ICitationService, Citations.CitationService>();
        return services;
    }
}
