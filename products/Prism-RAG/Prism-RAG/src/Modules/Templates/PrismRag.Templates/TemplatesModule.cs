using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Functions;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Templates.Application;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Endpoints;
using PrismRag.Templates.Infrastructure;

namespace PrismRag.Templates;

/// <summary>
/// The Templates module as a host sees it (design/Prism-RAG, design 04; work packages C1.7 and C4): the template engine,
/// the template store and its routes (C4.2), and, as later packages add them, the validator, the skill library and the
/// function catalogue.
/// </summary>
public static class TemplatesModule
{
    /// <summary>Registers the module.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The host's configuration.</param>
    public static IServiceCollection AddTemplatesModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<TemplatesDbContext>();
        services.AddTenantRowEraser("templates", "skill_files", "skill_versions", "skills", "template_versions", "templates");
        services.TryAddEnumerable(ServiceDescriptor.Scoped<PrismRag.Abstractions.Operations.ITenantExportContributor, TemplatesExportContributor>());
        services.AddPrismRagEndpointSecurity();
        services.TryAddSingleton<ResolvedTemplateCache>();
        services.AddPrismRagFunctions();
        services.TryAddSingleton<Skills.BuiltInSkills>();
        services.AddScoped<Skills.SkillLibrary>();
        services.TryAddScoped<ISkillLibrary>(provider => provider.GetRequiredService<Skills.SkillLibrary>());
        services.TryAddSingleton<IStrategyCatalogue, DefaultStrategyCatalogue>();
        services.TryAddSingleton(provider => new HostCapabilities(
            SkillScripts: provider.GetService<PrismRag.Abstractions.Hosting.ISkillScriptRunner>() is not null,
            AgenticRetriever: false,
            WebSearch: provider.GetService<PrismRag.Abstractions.Retrieval.IWebSearchProvider>() is not null));
        services.AddScoped<TemplateResolver>();
        services.AddScoped<ITemplateResolver>(provider => provider.GetRequiredService<TemplateResolver>());
        services.AddScoped<PluginDescriptors>();
        services.AddScoped<TemplateValidator>();
        services.AddScoped<TemplateCatalogue>();
        services.AddScoped<TemplateService>();
        services.AddScoped<ProfileApplier>();
        services.AddScoped<OntologyRollout>();
        services.AddScoped<Extraction.ExtractionRunner>();
        services.TryAddScoped<IExtractionService>(provider => provider.GetRequiredService<Extraction.ExtractionRunner>());
        services.TryAddSingleton<TemplateTestLimiter>();
        services.AddScoped<TemplateTests>();
        services.AddScoped<TemplateArchive>();
        services.AddScoped<ITemplateTrialRunner, Extraction.ExtractionTrial>();
        foreach (var rule in typeof(ITemplateRule).Assembly.GetTypes().Where(type => type is { IsClass: true, IsAbstract: false } && typeof(ITemplateRule).IsAssignableFrom(type)))
        {
            services.AddScoped(typeof(ITemplateRule), rule);
        }
        services.AddSingleton<IIntegrationEventMapper, TemplatesEventMapper>();
        services.AddEndpointModule<TemplateEndpointModule>();
        services.AddEndpointModule<SkillEndpointModule>();
        return services;
    }
}
