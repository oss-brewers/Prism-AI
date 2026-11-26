using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PrismRag.Identity.Contracts;
using PrismRag.SharedKernel;

namespace PrismRag.Infrastructure.Api;

/// <summary>
/// The protection every route group of the API takes: HTTPS outside development, and the anti-forgery token on
/// every state-changing request that a browser's cookie could carry (design document 07, section 2).
/// </summary>
public static class RequestProtection
{
    /// <summary>The header a state-changing request carries the anti-forgery token in.</summary>
    public const string AntiforgeryHeader = "X-CSRF-TOKEN";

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

    // Credentials never travel over plain HTTP outside development (FR-ID-002).
    private static async ValueTask<object?> RequireHttpsAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        if (!context.Request.IsHttps && !context.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            return Error.Validation(IdentityErrorCodes.HttpsRequired, "Use HTTPS: credentials are not accepted over plain HTTP.").ToProblem();
        }

        return await next(invocation).ConfigureAwait(false);
    }

    private static async ValueTask<object?> RequireAntiforgeryAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;

        // Cross-site request forgery rides on cookies; a request with a key or a token in its header carries no cookie to ride on.
        var credential = context.User.FindFirstValue(PrismRagClaimTypes.Credential);
        if (credential is not (CredentialKinds.ApiKey or CredentialKinds.EmbedToken) && !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            try
            {
                await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context).ConfigureAwait(false);
            }
            catch (AntiforgeryValidationException)
            {
                return Error.Validation(IdentityErrorCodes.AntiforgeryFailed, $"Send the anti-forgery token from GET /api/v1/auth/antiforgery in the {AntiforgeryHeader} header.").ToProblem();
            }
        }

        return await next(invocation).ConfigureAwait(false);
    }
}
