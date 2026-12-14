using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Prism.Flowline.Api;
using PrismRag.Abstractions.Agents;
using PrismRag.Infrastructure.Api;
using PrismRag.Plugins.WorkflowHost.Flowline.Host;
using PrismRag.Plugins.WorkflowHost.Flowline.Stores;

namespace PrismRag.Plugins.WorkflowHost.Flowline.Composition;

/// <summary>
/// Flowline's own instance interface over the runs of the platform (FR-EXT-010), under <see cref="Prefix"/>, when
/// <see cref="FlowlineHostOptions.InstanceInterface"/> is on and Flowline is the selected workflow host. A run is found
/// by its run id as the instance's correlation id: <c>GET /internal/flowline/instances?correlationId=&lt;run id&gt;</c>
/// with the header <c>X-Tenant-Id</c> naming the workspace.
/// </summary>
/// <remarks>
/// The routes are Flowline's, served from the runtime's own container, so none of its services meets the platform's.
/// They need a platform administrator and are left out of the API description. They only read: a run is started,
/// answered, approved and cancelled through the platform's run API, which applies the platform's permissions, so every
/// other method is refused with 405. A request whose <c>X-Tenant-Id</c> names a workspace reads under that workspace's
/// row-level policies.
/// </remarks>
internal sealed class FlowlineInstanceInterface : IEndpointModule
{
    /// <summary>Where the interface is mapped.</summary>
    public const string Prefix = "/internal/flowline";

    /// <summary>The header that names the tenant, a workspace, as Flowline reads it.</summary>
    public const string TenantHeader = "X-Tenant-Id";

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        if (endpoints.ServiceProvider.GetService<IWorkflowHost>() is not FlowlineWorkflowHost host || !host.Runtime.Parts.Options.InstanceInterface)
        {
            return;
        }

        var services = host.Runtime.Services;
        var group = endpoints.MapGroup(Prefix)
            .WithTags("Flowline")
            .ExcludeFromDescription()
            .RequirePlatformAdmin("Reads the instances of the Flowline workflow host, the platform's runs among them.");

        // After the handler's delegate is built, so that it binds its services from the runtime's container.
        ((IEndpointConventionBuilder)group).Finally(builder =>
        {
            if (builder.RequestDelegate is { } handler)
            {
                builder.RequestDelegate = context => ServeAsync(context, handler, services);
            }
        });

        new RuntimeRoutes(group, services).MapWorkflowApi();
    }

    private static async Task ServeAsync(HttpContext context, RequestDelegate handler, IServiceProvider services)
    {
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            context.Response.Headers.Allow = "GET, HEAD";
            return;
        }

        var platform = context.RequestServices;
        var scope = services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var tenant = context.Request.Headers[TenantHeader].FirstOrDefault();
            using var workspace = FlowlineDatabase.WorkspaceOf(tenant) is null ? null : FlowlineTenantScope.Begin(tenant!);
            context.RequestServices = scope.ServiceProvider;
            try
            {
                await handler(context).ConfigureAwait(false);
            }
            finally
            {
                context.RequestServices = platform;
            }
        }
    }

    // The group's routes with the runtime's container as the services their handlers' parameters are bound from.
    private sealed class RuntimeRoutes(IEndpointRouteBuilder routes, IServiceProvider services) : IEndpointRouteBuilder
    {
        public IServiceProvider ServiceProvider => services;

        public ICollection<EndpointDataSource> DataSources => routes.DataSources;

        public IApplicationBuilder CreateApplicationBuilder() => routes.CreateApplicationBuilder();
    }
}
