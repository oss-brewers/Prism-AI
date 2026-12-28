using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Documents;
using PrismRag.Compilation.Application;
using PrismRag.Compilation.Endpoints;
using PrismRag.Compilation.Infrastructure;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;

namespace PrismRag.Compilation;

/// <summary>
/// The Compilation module as a host sees it (WP-7.3): template groups, artifacts, the backlog and its scheduler, and the
/// compilation of one document that the ingestion pipeline's Compiler stage asks for. The API host maps its routes; the
/// worker with the <c>compilation</c> role runs the scheduler.
/// </summary>
public static class CompilationModule
{
    /// <summary>
    /// Registers the module: its context, the handlers, the resolver of a template group for the permission filter, the
    /// compilers' registry, the stores, the document compilation, the scheduler and its settings, the consumer of
    /// deleted documents, and the routes.
    /// </summary>
    public static IServiceCollection AddCompilationModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<CompilationDbContext>();
        services.AddTenantRowEraser("compilation", "artifact_edges", "artifacts", "compilation_cache", "compile_backlog", "compile_runs", "compilation_templates", "compilation_template_groups");
        services.TryAddEnumerable(ServiceDescriptor.Scoped<PrismRag.Abstractions.Operations.ITenantExportContributor, CompilationExportContributor>());
        services.AddPrismRagDispatching();
        services.AddRequestHandlersFrom(typeof(CompilationModule).Assembly);
        services.AddPrismRagEndpointSecurity();
        services.AddScoped<IResourceRefResolver, TemplateGroupRefResolver>();
        services.AddScoped<PrismRag.Templates.Contracts.ITemplateTrialRunner, Application.CompilationTrial>();

        services.TryAddSingleton<CompilerRegistry>();
        services.AddScoped<ArtifactStore>();
        services.AddScoped<BacklogStore>();
        services.AddScoped<CompilationCache>();
        services.AddScoped<CompileRunner>();
        services.TryAddScoped<IDocumentCompilation, DocumentCompilation>();
        services.TryAddScoped(provider => new CompiledAccess(provider.GetService<PrismRag.Knowledge.Contracts.IDocumentAccessDirectory>()));
        services.TryAddScoped<INavigationService, NavigationService>();
        services.AddScoped<Artifacts>();

        services.AddOptions<CompilationSchedulerOptions>().BindConfiguration(CompilationSchedulerOptions.Section)
            .Validate(options => options.Problem() is null, $"{CompilationSchedulerOptions.Section}: the quiet period is not negative, the intervals are more than zero, and the pool allows at least one run.")
            .ValidateOnStart();
        services.AddSingleton<CompilationScheduler>();
        services.AddHostedService(provider => provider.GetRequiredService<CompilationScheduler>());

        services.AddIntegrationEventHandler<DocumentsDeleted, DocumentsDeletedHandler, CompilationDbContext>(DocumentsDeletedHandler.Consumer);
        services.AddEndpointModule<CompilationEndpointModule>();
        return services;
    }
}
