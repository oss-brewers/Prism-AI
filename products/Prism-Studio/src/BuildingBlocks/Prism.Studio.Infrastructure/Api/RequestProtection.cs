using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Studio.Kernel;

namespace Prism.Studio.Infrastructure.Api;

using Error = Prism.Studio.Kernel.Error;

/// <summary>
/// The protection every route group of the API takes: HTTPS outside development, and the anti-forgery token on
/// every state-changing request that a browser's cookie could carry (design document 07, section 2).
/// </summary>
public static class RequestProtection
{
    /// <summary>The header a state-changing request carries the anti-forgery token in.</summary>
    public const string AntiforgeryHeader = "X-CSRF-Token";

    /// <summary>Requires HTTPS outside development and the anti-forgery token on every state-changing request of the group.</summary>
    public static RouteGroupBuilder Protected(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        // Every route of the API may answer with a problem document; the description says so once, here.
        foreach (var status in new[] { StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict })
        {
            group.WithMetadata(new ProducesResponseTypeMetadata(status, typeof(ProblemDetails), ["application/problem+json"]));
        }

        return group.AddEndpointFilter(RequireHttpsAsync).AddEndpointFilter(RequireAntiforgeryAsync);
    }

    /// <summary>
    /// The setting that lets credentials travel over plain HTTP outside development: for a deployment reached on this
    /// machine only, such as the Minimal profile's quick start at <c>http://localhost:8080</c>. Never for one reached
    /// over a network: put TLS in front of it instead.
    /// </summary>
    public const string AllowPlainHttpSetting = "Prism:Studio:Security:AllowPlainHttp";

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

    private static async ValueTask<object?> RequireAntiforgeryAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;

        // Cross-site request forgery rides on cookies (L08, section 1): a request with a credential in its Authorization header (an API key,
        // an embed token, a service or provisioning token, a development key) carries no cookie's authority, and the public embed routes act
        // on an embed token alone.
        if (!context.Request.Headers.ContainsKey(Microsoft.Net.Http.Headers.HeaderNames.Authorization) && !HttpMethods.IsGet(context.Request.Method)
            && !HttpMethods.IsHead(context.Request.Method) && !HttpMethods.IsOptions(context.Request.Method)
            && !context.Request.Path.StartsWithSegments("/api/v1/public", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context).ConfigureAwait(false);
            }
            catch (AntiforgeryValidationException)
            {
                return Error.Validation(RequestProtectionCodes.AntiforgeryFailed, $"Send the forgery token of the readable cookie prism-studio-csrf in the {AntiforgeryHeader} header.").ToProblem();
            }
        }

        return await next(invocation).ConfigureAwait(false);
    }
}

/// <summary>The codes the request protection answers with (the values the Identity module used before C1.3).</summary>
public static class RequestProtectionCodes
{
    /// <summary>The request was not made over HTTPS.</summary>
    public const string HttpsRequired = "studio.auth.https_required";

    /// <summary>The request's antiforgery token was missing or wrong.</summary>
    public const string AntiforgeryFailed = "studio.auth.forgery_failed";
}
