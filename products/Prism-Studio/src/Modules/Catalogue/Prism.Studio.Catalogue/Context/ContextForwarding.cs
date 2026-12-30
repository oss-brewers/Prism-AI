using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Planes;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Catalogue.Context;

/// <summary>The forwarding of the Context area's requests to Prism-RAG (L06, section 7.2; design 05, section 3.4), in its five steps: the person and the
/// binding of their workspace; the route on the allow-list of Prism-RAG's description, administration routes never; the permission the route needs,
/// refused before any call; the request with its method, path, query and body and only the listed headers, its credential replaced by the plane; and the
/// response with its status and body unchanged and only the listed headers, a stream passed through as it comes.</summary>
public sealed class ContextForwarding(ContextBindingService bindings, IPermissionService permissions, IWorkspaceContext workspace, IConfiguration configuration)
{
    /// <summary>The configuration key of the largest request body forwarded.</summary>
    public const string MaxRequestBytesKey = "Prism:Studio:Planes:Context:MaxRequestBytes";

    /// <summary>The largest request body forwarded when the deployment sets none: 100 MiB.</summary>
    public const long DefaultMaxRequestBytes = 100L * 1024 * 1024;

    /// <summary>The request headers passed on (step 4). <c>Authorization</c> is the plane's, and <c>traceparent</c> is added by it.</summary>
    public static IReadOnlySet<string> RequestHeaders { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Accept", "Content-Type", "If-Match", "If-None-Match", "Idempotency-Key", "Last-Event-ID", "Range",
    };

    /// <summary>The response headers passed back (step 5): content, caching, range and entity-tag headers.</summary>
    public static IReadOnlySet<string> ResponseHeaders { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Type", "Content-Length", "Content-Disposition", "Content-Encoding", "Content-Language", "Content-Range", "Accept-Ranges",
        "Cache-Control", "Expires", "Last-Modified", "ETag", "Vary",
    };

    /// <summary>Forwards one request and writes Prism-RAG's response.</summary>
    public async Task ForwardAsync(HttpContext http, string binding, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        var plane = bindings.Plane;
        if (!plane.IsAvailable)
        {
            await WriteAsync(http, StudioErrors.Create(StudioErrors.ContextNotInstalled, "This deployment has no context layer: Prism-RAG is not installed."));
            return;
        }

        // Step 1: the person, and a binding of their workspace.
        if (workspace.Principal is not { Kind: PrincipalKind.User } principal || workspace.IsKey || workspace.IsEmbed)
        {
            await WriteAsync(http, StudioErrors.Create(StudioErrors.AuthForbidden, "The Context area is a person's; a key or an embedded app cannot reach Prism-RAG through it."));
            return;
        }

        if (await bindings.FindAsync(principal.Workspace, binding, ct) is null)
        {
            await WriteAsync(http, StudioErrors.Create(StudioErrors.NotFound, $"The workspace has no context binding '{binding}'."));
            return;
        }

        // Step 2: the route, on the allow-list of Prism-RAG's description.
        var path = ForwardedPath(http, binding);
        if (path is null || ContextRoutes.Match(http.Request.Method, path) is not { } route)
        {
            await WriteAsync(http, StudioErrors.Create(StudioErrors.NotFound, "Prism-RAG has no such route that Studio forwards."));
            return;
        }

        // Step 3: the permission the route needs, before any call. Reading needs Read on the binding, which every member holds; changing needs Edit:
        // a builder and above, or a grant on the binding. Prism-RAG then decides each resource with the person's own identity.
        var permission = route.Reads ? Permission.Read : Permission.Edit;
        var resource = new ResourceRef(ResourceKinds.ContextBinding, binding) { Sharing = SharingScope.Workspace };
        if (!(await permissions.CheckAsync(principal, permission, resource, ct) || (permission == Permission.Edit && workspace.HoldsOnOwn(Permission.Edit))))
        {
            await WriteAsync(http, StudioErrors.Create(StudioErrors.AuthForbidden, route.Reads ? "Only a member reads the workspace's context." : "Only a builder or above changes the workspace's context."));
            return;
        }

        // Step 4: the request, with the listed headers only and a body within the limit.
        var limit = configuration.GetValue(MaxRequestBytesKey, DefaultMaxRequestBytes);
        if (http.Request.ContentLength > limit)
        {
            await WriteAsync(http, new Error("studio.validation", $"A request to Prism-RAG carries at most {limit} bytes.", ErrorKind.TooLarge));
            return;
        }

        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = limit;
        }

        var request = new ForwardedRequest(http.Request.Method, path)
        {
            Query = http.Request.QueryString.HasValue ? http.Request.QueryString.Value : null,
            Headers = [.. http.Request.Headers.Where(h => RequestHeaders.Contains(h.Key)).SelectMany(h => h.Value.OfType<string>().Select(v => new KeyValuePair<string, string>(h.Key, v)))],
            Body = HasBody(http.Request) ? http.Request.Body : null,
        };

        ForwardedResponse response;
        try
        {
            response = await plane.ForwardAsync(principal, binding, request, ct);
        }
        catch (PlaneException exception)
        {
            await WriteAsync(http, exception.Error);
            return;
        }

        // Step 5: the status and body unchanged, the listed headers only; a stream is written as it arrives.
        await using (response.Body)
        {
            http.Response.StatusCode = response.Status;
            foreach (var group in response.Headers.Where(h => ResponseHeaders.Contains(h.Key)).GroupBy(h => h.Key, StringComparer.OrdinalIgnoreCase))
            {
                http.Response.Headers[group.Key] = group.Select(h => h.Value).ToArray();
            }

            if (response.Body is null)
            {
                return;
            }

            var streaming = response.Headers.Any(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) && h.Value.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase));
            if (streaming)
            {
                http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
                http.Response.Headers.CacheControl = "no-cache";
            }

            var buffer = new byte[16 * 1024];
            try
            {
                int read;
                while ((read = await response.Body.ReadAsync(buffer, ct)) > 0)
                {
                    await http.Response.Body.WriteAsync(buffer.AsMemory(0, read), ct);
                    if (streaming)
                    {
                        await http.Response.Body.FlushAsync(ct);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // The person left; the call to Prism-RAG ends with the body's disposal.
            }
        }
    }

    /// <summary>The path after <c>/context/{binding}</c>, escaped as it travels; null when the request is not under it.</summary>
    public static string? ForwardedPath(HttpContext http, string binding)
    {
        ArgumentNullException.ThrowIfNull(http);
        var path = http.Request.Path.Value ?? string.Empty;
        var marker = "/context/" + binding;
        var at = path.IndexOf(marker + "/", StringComparison.Ordinal);
        return at < 0 ? null : new PathString(path[(at + marker.Length)..]).ToUriComponent();
    }

    private static bool HasBody(HttpRequest request) =>
        request.ContentLength > 0 || (request.ContentLength is null && request.Headers.TransferEncoding.Count > 0) || request.HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true;

    private static Task WriteAsync(HttpContext http, Error error) => error.ToProblem().ExecuteAsync(http);
}

/// <summary>The routes of context bindings and of forwarding (L09; design 08, section 2.3): <c>GET</c> and <c>POST /context-bindings</c>,
/// <c>PATCH</c> and <c>DELETE /context-bindings/{binding}</c>, <c>POST /context-bindings/{binding}:check</c>, and <c>/context/{binding}/{**path}</c>, which Prism-RAG's own description describes.</summary>
public sealed class ContextEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var bindings = endpoints.MapWorkspaceGroup("context-bindings", "Catalogue");
        bindings.MapGet("/", async (ContextBindingService service, CancellationToken ct) => (await service.ListAsync(ct)).ToHttpResult())
            .WithName("ListContextBindings").WithSummary("The workspace's connections to Prism-RAG, each with what its last check found.")
            .Produces<Page<ContextBindingView>>().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status409Conflict);
        bindings.MapPost("/", async (ContextBindingService service, [FromBody] ContextBindingBody? body, CancellationToken ct) =>
            {
                var made = await service.CreateAsync(body, ct);
                return made.IsSuccess ? Results.Created($"context-bindings/{made.Value.Id}", made.Value) : made.Error!.ToProblem();
            })
            .WithName("CreateContextBinding").WithSummary("Connects the workspace to Prism-RAG, in process or at an address of the operator's list, and makes its tenant there.")
            .Produces<ContextBindingView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        bindings.MapPatch("/{binding}", async (ContextBindingService service, string binding, [FromBody] ContextBindingPatchBody? body, CancellationToken ct) =>
                (await service.UpdateAsync(binding, body, ct)).ToHttpResult())
            .WithName("UpdateContextBinding").WithSummary("Changes a binding's name, its address, within the operator's list, or its credential; a new address or credential is checked anew.")
            .Produces<ContextBindingView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        bindings.MapDelete("/{binding}", async (ContextBindingService service, string binding, CancellationToken ct) =>
                await service.DeleteAsync(binding, ct) is { IsSuccess: false } failed ? failed.Error!.ToProblem() : Results.NoContent())
            .WithName("DeleteContextBinding").WithSummary("Removes a binding that no context layer's draft names and no version in use was published through; what Prism-RAG holds stays.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        bindings.MapPost("/{binding}:check", async (ContextBindingService service, string binding, CancellationToken ct) => (await service.CheckAsync(binding, ct)).ToHttpResult())
            .WithName("CheckContextBinding").WithSummary("Checks a binding against Prism-RAG's health and API version, and records its state.")
            .Produces<ContextBindingCheckView>().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);

        // Forwarding: Prism-RAG's own routes, described by its own description, from which the client's types are generated; not Studio's.
        var context = endpoints.MapWorkspaceGroup("context", "Context");
        context.MapMethods("/{binding}/{**path}", ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE"],
                (HttpContext http, ContextForwarding forwarding, string binding, CancellationToken ct) => forwarding.ForwardAsync(http, binding, ct))
            .WithName("ForwardToContext").ExcludeFromDescription();
    }
}
