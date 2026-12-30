using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Catalogue.Guardrails;
using Prism.Studio.Catalogue.Mcp;
using Prism.Studio.Catalogue.Models;
using Prism.Studio.Catalogue.Nodes;
using Prism.Studio.Catalogue.Prompts;
using Prism.Studio.Catalogue.Sandboxes;
using Prism.Studio.Catalogue.Tools;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Nodes;

namespace Prism.Studio.Catalogue;

/// <summary>Registers the Catalogue module: the node catalogue (T5.3), models and the playground (T8.1), tools and their credentials (T8.2),
/// MCP servers with their hourly refresh and their projection into Prism-Agents (T8.3), skills (T8.4), guardrail choices, sandbox profiles
/// and prompts (T8.5).</summary>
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
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ModelSettingsService>();
        services.TryAddSingleton<PlaygroundService>();
        services.TryAddSingleton<ToolStore>();
        services.TryAddSingleton<ToolService>();
        services.TryAddSingleton<ToolCredentialService>();
        services.TryAddSingleton<Skills.SkillService>();
        services.TryAddSingleton<McpServerStore>();
        services.TryAddSingleton<McpServerService>();
        services.TryAddSingleton<IMcpServerProjectionReader, McpServerProjection>();
        services.AddHostedService<McpRefreshService>();
        services.TryAddSingleton<Reading.CatalogueReader>();
        services.TryAddSingleton<ICatalogueReader>(sp => sp.GetRequiredService<Reading.CatalogueReader>());
        services.TryAddSingleton<ICatalogueIndexReader>(sp => sp.GetRequiredService<Reading.CatalogueReader>());
        services.TryAddSingleton<ICataloguePackaging, Packaging.CataloguePackaging>();

        // The catalogue items and context bindings a grant names (L08, section 3.2).
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Workspaces.IResourceDirectory, CatalogueResourceDirectory>());

        // The module's part of the search of a workspace (L10, section 8).
        services.TryAddEnumerable(ServiceDescriptor.Scoped<Workspaces.IWorkspaceSearchSource, Reading.CatalogueSearchSource>());
        services.AddEndpointModule<GuardrailEndpoints>();
        services.AddEndpointModule<SandboxEndpoints>();
        services.AddEndpointModule<PromptEndpoints>();
        services.AddEndpointModule<ToolEndpoints>();
        services.AddEndpointModule<ToolCredentialEndpoints>();
        services.AddEndpointModule<Skills.SkillEndpoints>();
        services.AddEndpointModule<McpServerEndpoints>();

        // The node catalogue: Studio's own types first; the node pack and extension packages add their sources.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<INodeDescriptorSource>(BuiltInNodes.Instance));
        services.TryAddSingleton<INodeCatalogueProvider, NodeCatalogueProvider>();
        services.TryAddScoped<CapabilityReader>();
        services.TryAddScoped<ICapabilityReader>(sp => sp.GetRequiredService<CapabilityReader>());
        services.AddEndpointModule<NodeCatalogueEndpoints>();

        // Models and the playground (T8.1), after the node catalogue so that the API description only grows.
        services.AddEndpointModule<ModelEndpoints>();

        // Context bindings and the forwarding of the Context area to Prism-RAG (T10.1). Every route answers studio.context.not_installed while
        // the deployment's context plane is the null one.
        services.TryAddSingleton<Context.ContextBindingService>();
        services.TryAddSingleton<Context.ContextForwarding>();
        services.AddEndpointModule<Context.ContextEndpoints>();
        return services;
    }
}
