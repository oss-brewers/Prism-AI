using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PrismRag.SharedKernel;

namespace PrismRag.Infrastructure.Api;

/// <summary>
/// The protection every route group of the API takes: HTTPS outside development. Credentials travel in a header only, a
/// token or a key, never in a cookie, so no request needs an anti-forgery token (C3.4).
/// </summary>
public static class RequestProtection
{
    /// <summary>Requires HTTPS outside development on every request of the group.</summary>
    public static RouteGroupBuilder Protected(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        // Every route of the API may answer with a problem document; the description says so once, here.
        foreach (var status in new[] { StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict })
        {
            group.WithMetadata(new ProducesResponseTypeMetadata(status, typeof(ProblemDetails), ["application/problem+json"]));
        }

        return group.AddEndpointFilter(RequireHttpsAsync);
    }

    /// <summary>
    /// The setting that lets credentials travel over plain HTTP outside development: for a deployment reached on this
    /// machine only, such as the Minimal profile's quick start at <c>http://localhost:8080</c>. Never for one reached
    /// over a network: put TLS in front of it instead.
    /// </summary>
    public const string AllowPlainHttpSetting = "Prism:Rag:Security:AllowPlainHttp";

    /// <summary>Whether credentials may travel over plain HTTP: in development, or where <see cref="AllowPlainHttpSetting"/> says so.</summary>
    public static bool AllowsPlainHttp(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        return environment.IsDevelopment() || string.Equals(configuration[AllowPlainHttpSetting], bool.TrueString, StringComparison.OrdinalIgnoreCase);
    }

    // Credentials never travel over plain HTTP outside development (FR-ID-002), unless the deployment says so.
    private static async ValueTask<object?> RequireHttpsAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        if (!context.Request.IsHttps && !AllowsPlainHttp(context.RequestServices.GetRequiredService<IConfiguration>(), context.RequestServices.GetRequiredService<IHostEnvironment>()))
        {
            return Error.Validation(RequestProtectionCodes.HttpsRequired, "Use HTTPS: credentials are not accepted over plain HTTP.").ToProblem();
        }

        return await next(invocation).ConfigureAwait(false);
    }
}

/// <summary>The codes the request protection answers with (the values the Identity module used before C1.3).</summary>
public static class RequestProtectionCodes
{
    /// <summary>The request was not made over HTTPS.</summary>
    public const string HttpsRequired = "auth.https_required";
}
