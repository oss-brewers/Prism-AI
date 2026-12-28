using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Permissions;
using Prism.Workflows.Dsl.Hosting;

namespace Prism.Studio.Host;

/// <summary>Prism AI Workflow's routes that describe its document format (T12.1; STU-DEP-3): <c>/dsl/schema</c>, <c>/dsl/nodes</c>,
/// <c>/dsl/functions</c>, <c>/dsl/documents</c> and <c>/dsl/validate</c>, as the component maps them with <c>MapDslApi</c>, mounted under a
/// workspace at <c>/api/v1/workspaces/{workspace}/workflow</c> behind Studio's own authorisation. The component takes the host's authorisation
/// for them and has none of its own; here the workspace's middleware names the caller and a builder's permission to create designs is required,
/// so that a viewer, an embed token or an anonymous caller is refused. They are the component's routes, described by its schema and left out of
/// Studio's OpenAPI description.</summary>
public static class WorkflowFormatRoutes
{
    /// <summary>Where the routes are mounted, under a workspace.</summary>
    public const string Prefix = "workflow";

    /// <summary>The permission a caller holds to read the format: a builder's, who writes the documents it describes.</summary>
    public const Permission Required = Permission.Create;

    /// <summary>Registers the registry the routes read, once: Studio registers no document and no custom node of its own, so the node catalogue
    /// it describes is the component's built-in kinds.</summary>
    public static IServiceCollection AddWorkflowFormatRoutes(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(d => d.ServiceType == typeof(DslRegistry) && d.ImplementationInstance is DslRegistry))
        {
            var registry = new DslRegistry();
            services.AddSingleton(registry);
            services.AddSingleton(registry.Catalog);
        }

        return services;
    }

    /// <summary>Maps the routes behind Studio's authorisation.</summary>
    public static IEndpointRouteBuilder MapWorkflowFormatRoutes(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var group = endpoints.MapWorkspaceGroup(Prefix, "Workflow").RequirePermission(Required).ExcludeFromDescription();
        group.MapDslApi();
        return endpoints;
    }
}
