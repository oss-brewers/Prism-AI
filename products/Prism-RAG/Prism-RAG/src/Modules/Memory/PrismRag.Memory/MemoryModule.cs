using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Memory.Application;
using PrismRag.Memory.Contracts;
using PrismRag.Memory.Endpoints;
using PrismRag.Memory.Infrastructure;

namespace PrismRag.Memory;

/// <summary>
/// The Memory module as a host sees it (WP-7.8): memories, their messages and items, the memory service that agents and
/// nodes write and search with, the extraction job and the forgetting policy. The API host maps its routes; the workers
/// serve the <c>memory</c> queue.
/// </summary>
public static class MemoryModule
{
    /// <summary>Registers the module: its context, settings, the resolver of a memory for the permission filter, the index, the service, the extraction job and the routes.</summary>
    public static IServiceCollection AddMemoryModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<PrismRag.Abstractions.Operations.IQuotaMeasure, MemoryQuotaMeasure>());
        services.AddModuleDbContext<MemoryDbContext>();
        services.AddPrismRagEndpointSecurity();
        services.AddScoped<IResourceRefResolver, MemoryRefResolver>();
        services.AddOptions<MemoryOptions>().BindConfiguration(MemoryOptions.Section)
            .Validate(options => options.Problem() is null, $"{MemoryOptions.Section}: the largest size limit is at least 64 KiB, the extraction batch from 1 to 500 and the duplicate similarity from 0 to 1.")
            .ValidateOnStart();

        services.AddScoped<MemoryIndex>();
        // A tenant's lifecycle (C6.5): its memories' index records and rows erased, probed and exported.
        services.AddScoped<PrismRag.Abstractions.Operations.ITenantDataEraser, MemoryIndexEraser>();
        services.AddTenantRowEraser("memory", "memory_items", "memory_messages", "memories");
        services.TryAddEnumerable(ServiceDescriptor.Singleton<PrismRag.Abstractions.Operations.IDeletionProbe, MemoryDeletionProbe>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<PrismRag.Abstractions.Operations.ITenantExportContributor, MemoryExportContributor>());
        services.AddScoped<ForgettingPolicy>();
        services.TryAddScoped<IMemoryService, MemoryService>();
        services.AddScoped<Memories>();
        services.AddScoped<UserForgetting>();
        services.AddJobHandler<MemoryExtractionJob, MemoryExtractionJobHandler>();
        services.AddEndpointModule<MemoryEndpointModule>();
        return services;
    }
}
