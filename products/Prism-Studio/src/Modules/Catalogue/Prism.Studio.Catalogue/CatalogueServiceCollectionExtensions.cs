using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Catalogue.Guardrails;
using Prism.Studio.Catalogue.Prompts;
using Prism.Studio.Catalogue.Sandboxes;
using Prism.Studio.Infrastructure.Api;

namespace Prism.Studio.Catalogue;

/// <summary>Registers the Catalogue module: so far guardrail choices, sandbox profiles and prompts (T8.5); models, tools, MCP servers and skills
/// arrive with T8.1 to T8.4.</summary>
public static class CatalogueServiceCollectionExtensions
{
    /// <summary>Adds the catalogue's services and routes.</summary>
    public static IServiceCollection AddPrismStudioCatalogue(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<GuardrailChoiceService>();
        services.TryAddSingleton<SandboxProfileService>();
        services.TryAddSingleton<ISandboxCeilingReader>(sp => sp.GetRequiredService<SandboxProfileService>());
        services.TryAddSingleton<PromptService>();
        services.AddEndpointModule<GuardrailEndpoints>();
        services.AddEndpointModule<SandboxEndpoints>();
        services.AddEndpointModule<PromptEndpoints>();
        return services;
    }
}
