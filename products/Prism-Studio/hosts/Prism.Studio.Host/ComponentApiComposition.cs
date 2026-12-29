using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Prism.Agents.Server;
using Prism.Gateway.Server;
using Prism.Studio.Planes.InProcess;
using Prism.Studio.Stores.PostgreSql.Security;
using Prism.Workflows.Api;

namespace Prism.Studio.Host;

/// <summary>A runtime host that serves Prism Gateway's, Prism-Agents' and Prism AI Workflow's own APIs to the planes of the parts that run apart from it
/// (T12.3; L06, sections 2.2 and 9): Prism Gateway's at <c>/v1</c> and <c>/manage</c>, Prism-Agents' at <c>/agents-api</c>, Prism AI Workflow's at
/// its root paths, each mapped by the component's own package. A call needs a service token of Studio's for that component's audience, verified by
/// the host's published keys; the token's principal becomes the same caller the in-process bindings give the component (<see cref="ComponentCallers"/>),
/// so that Studio's authorisers decide over HTTP exactly as they do in process. Nothing in the components' code is changed.</summary>
internal static class ComponentApiComposition
{
    /// <summary>The authentication scheme of Studio's service tokens.</summary>
    public const string Scheme = "prism-studio-service";

    private static readonly string[] Audiences = [ComponentPermissions.Gateway, ComponentPermissions.Agents, ComponentPermissions.Workflow];

    public static void Add(WebApplicationBuilder builder, StudioHostSettings settings)
    {
        var services = builder.Services;
        var issuer = StudioHostComposition.Issuer(settings);
        services.TryAddSingleton(sp => new ServiceTokenValidator(sp.GetRequiredService<SigningKeyRing>(), issuer, sp.GetRequiredService<TimeProvider>()));
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, ServiceTokenHandler>(Scheme, _ => { });
        services.AddAuthorization(o =>
        {
            foreach (var audience in Audiences)
            {
                o.AddPolicy(audience, p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser().RequireClaim("aud", audience));
            }
        });

        // Prism Gateway reads the tenant of a call to /v1 from the caller; Studio's callers carry it as tenant_id.
        services.Replace(ServiceDescriptor.Singleton<ITenantFromPrincipal>(new ClaimTenantFromPrincipal(ComponentCallers.TenantClaim)));
        services.AddPrismAgentsServer();

        // A run started over HTTP takes Studio's run identifier, as in process (T12.4).
        StudioRunIdRunner.Decorate(services);
    }

    public static void Map(WebApplication app, bool authenticationInPlace)
    {
        if (!authenticationInPlace)
        {
            app.UseAuthentication();
        }

        app.UseAuthorization();

        // Each component in a group of its own, whose endpoint names take the component's prefix: the components name some routes alike
        // (UpdateTenantSettings), and a name must be unique in a host.
        var gateway = app.MapGroup(string.Empty);
        gateway.MapPrismGateway().RequireAuthorization(ComponentPermissions.Gateway);
        gateway.MapPrismGatewayManagement().RequireAuthorization(ComponentPermissions.Gateway);
        Prefixed(gateway, "Gateway");

        // Studio's host maps the health routes itself: the component's would collide with them. Every caller of these routes is a studio instance's
        // plane, acting for an app's key or visitor, whose streams Studio itself limits (L07, section 5): Prism-Agents' own limit of eight open
        // streams for one caller would cap an app at eight streams across the deployment (T12.5: the performance suite's two hundred streams of
        // one app were refused from the ninth). The limit is Prism:Studio:Runtime:ComponentApis:MaxStreamsPerCaller, 1,024 by default.
        var streams = app.Configuration.GetValue<int?>("Prism:Studio:Runtime:ComponentApis:MaxStreamsPerCaller") ?? 1024;
        var agents = app.MapGroup(string.Empty);
        agents.MapPrismAgents("/" + HttpPlaneComposition.AgentsPath, o =>
        {
            o.MapHealthChecks = false;
            o.MaxStreamsPerCaller = streams;
        }).RequireAuthorization(ComponentPermissions.Agents);
        Prefixed(agents, "Agents");

        var workflow = app.MapGroup(string.Empty);
        workflow.MapWorkflowApi(WorkflowApiGroups.All, ComponentPermissions.Workflow);
        Prefixed(workflow, "Workflow");
    }

    private static void Prefixed(IEndpointConventionBuilder group, string prefix) => group.Finally(endpoint =>
    {
        var names = endpoint.Metadata.OfType<IEndpointNameMetadata>().Select(n => n.EndpointName).ToList();
        var routes = endpoint.Metadata.OfType<IRouteNameMetadata>().Select(n => n.RouteName).OfType<string>().ToList();
        foreach (var named in endpoint.Metadata.Where(m => m is IEndpointNameMetadata or IRouteNameMetadata).ToList())
        {
            endpoint.Metadata.Remove(named);
        }

        foreach (var name in names.Distinct(StringComparer.Ordinal))
        {
            endpoint.Metadata.Add(new EndpointNameMetadata($"{prefix}.{name}"));
        }

        foreach (var name in routes.Distinct(StringComparer.Ordinal))
        {
            endpoint.Metadata.Add(new RouteNameMetadata($"{prefix}.{name}"));
        }
    });

    /// <summary>Authenticates a call by a service token of Studio's for one of the three components.</summary>
    private sealed class ServiceTokenHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, ServiceTokenValidator validator)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                return AuthenticateResult.NoResult();
            }

            if (await validator.ValidateAsync(header[7..].Trim(), Audiences, Context.RequestAborted) is not { } verified)
            {
                return AuthenticateResult.Fail("The service token did not verify.");
            }

            var caller = ComponentCallers.For(verified.Principal, verified.Audience);
            ((ClaimsIdentity)caller.Identity!).AddClaim(new Claim("aud", verified.Audience));
            return AuthenticateResult.Success(new AuthenticationTicket(caller, Scheme.Name));
        }
    }
}
