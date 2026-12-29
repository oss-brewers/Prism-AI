using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Prism.Studio.Infrastructure.Api;

/// <summary>The endpoints of one module. A module registers its own with <see cref="EndpointModuleExtensions.AddEndpointModule{TModule}"/>, and
/// the server maps every registered module with <see cref="EndpointModuleExtensions.MapPrismStudioEndpoints"/>.</summary>
public interface IEndpointModule
{
    /// <summary>Maps the module's routes.</summary>
    void MapEndpoints(IEndpointRouteBuilder endpoints);
}

/// <summary>Registers and maps the modules' endpoints (design 08, section 1).</summary>
public static class EndpointModuleExtensions
{
    /// <summary>The route value that names the workspace.</summary>
    public const string WorkspaceRouteValue = "workspace";

    /// <summary>Registers a module's endpoints, once.</summary>
    public static IServiceCollection AddEndpointModule<TModule>(this IServiceCollection services)
        where TModule : class, IEndpointModule
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IEndpointModule, TModule>());
        return services;
    }

    /// <summary>Maps the routes of every registered module, in the order they were registered.</summary>
    public static IEndpointRouteBuilder MapPrismStudioEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        foreach (var module in endpoints.ServiceProvider.GetServices<IEndpointModule>())
        {
            module.MapEndpoints(endpoints);
        }

        return endpoints;
    }

    /// <summary>The group of a module's routes under <c>/api/v1</c>, with the module's tag.</summary>
    public static RouteGroupBuilder MapApiGroup(this IEndpointRouteBuilder endpoints, string prefix, string tag)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        return endpoints.MapGroup("/api/v1/" + prefix.TrimStart('/')).WithTags(tag).AddEndpointFilter<PlaneProblemFilter>();
    }

    /// <summary>The group of a module's routes in a workspace: <c>/api/v1/workspaces/{workspace}/…</c>. The workspace middleware has opened the
    /// scope by the time a handler runs.</summary>
    public static RouteGroupBuilder MapWorkspaceGroup(this IEndpointRouteBuilder endpoints, string prefix, string tag)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return endpoints.MapApiGroup($"workspaces/{{{WorkspaceRouteValue}}}/{prefix.TrimStart('/')}".TrimEnd('/'), tag);
    }
}

/// <summary>Answers a component's refusal, thrown by a plane, as its problem (L09, section 6): the component's code passes through.</summary>
public sealed class PlaneProblemFilter : IEndpointFilter
{
    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        try
        {
            return await next(context);
        }
        catch (Planes.PlaneException exception) when (!context.HttpContext.Response.HasStarted)
        {
            return exception.Error.ToProblem();
        }
    }
}
