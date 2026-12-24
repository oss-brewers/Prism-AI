using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Protocols.A2A;

/// <summary>The caller of one request to a served agent, as the gate in front of the protocol's routes resolved it: the authenticated principal,
/// its tenant from the host's <see cref="ITenantResolver"/>, the request's headers and services. The protocol's server calls one handler for
/// every request and gives it no request, so the gate sets the call for the request's flow and the handler reads it from there.</summary>
internal sealed record A2ACall(ClaimsPrincipal User, TenantId Tenant, IReadOnlyDictionary<string, string> Headers, IServiceProvider Services)
{
    private static readonly AsyncLocal<A2ACall?> Ambient = new();

    /// <summary>The call of the request in whose flow the code runs; null outside the gate.</summary>
    public static A2ACall? Current => Ambient.Value;

    /// <summary>Wraps every route of the group, after its request delegate is made: resolves the caller's tenant, refuses a request with none
    /// (401 when the caller is not authenticated, 403 otherwise, with <c>tenant.unresolved</c>), and runs the route with the call set. A tenant
    /// named in the protocol's own request is never read.</summary>
    public static void Gate(EndpointBuilder endpoint)
    {
        var inner = endpoint.RequestDelegate ?? throw new InvalidOperationException("The route has no request delegate.");
        endpoint.RequestDelegate = async http =>
        {
            var headers = HeadersOf(http.Request);
            var resolver = http.RequestServices.GetRequiredService<ITenantResolver>();
            var tenant = await resolver.ResolveAsync(new TenantResolutionContext(http.User, http.RequestServices) { Headers = headers }, http.RequestAborted);
            if (tenant is not { } resolved)
            {
                await RefuseAsync(http);
                return;
            }

            Ambient.Value = new A2ACall(http.User, resolved, headers, http.RequestServices);
            try
            {
                await inner(http);
            }
            finally
            {
                Ambient.Value = null;
            }
        };
    }

    /// <summary>The headers of a request, the first value of each by name, for a resolver that reads one.</summary>
    private static Dictionary<string, string> HeadersOf(HttpRequest request)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in request.Headers)
        {
            if (values.FirstOrDefault() is { } first)
            {
                headers[name] = first;
            }
        }

        return headers;
    }

    private static Task RefuseAsync(HttpContext http)
    {
        var authenticated = http.User.Identity?.IsAuthenticated == true;
        var status = authenticated ? StatusCodes.Status403Forbidden : StatusCodes.Status401Unauthorized;
        return Results.Problem(detail: AgentErrorCatalogue.Get(AgentErrorCodes.TenantUnresolved).DefaultMessage, statusCode: status,
            title: authenticated ? "The caller may not do this." : "The caller is not authenticated.", type: "urn:prism:agents:error:" + AgentErrorCodes.TenantUnresolved,
            extensions: new Dictionary<string, object?>
            {
                ["code"] = AgentErrorCodes.TenantUnresolved,
                ["retryable"] = false,
                ["traceId"] = Activity.Current?.Id ?? http.TraceIdentifier,
            }).ExecuteAsync(http);
    }
}
