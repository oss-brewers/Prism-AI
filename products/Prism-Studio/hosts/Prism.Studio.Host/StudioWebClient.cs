using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Microsoft.Net.Http.Headers;
using Prism.Studio.Infrastructure.Api;

namespace Prism.Studio.Host;

/// <summary>Serves the web client's build under the role <c>design</c> (L10, sections 12 and 15): hashed assets with long-lived caching, the
/// application's page for any other path that is not an API route, and the content security policy on every page. A path under <c>/api</c>,
/// <c>/health</c>, <c>/.well-known</c> or <c>/openapi</c> is never answered with a page.</summary>
public static class StudioWebClient
{
    /// <summary>The setting that names the folder of the client's build; by default <c>web</c> beside the host's assemblies.</summary>
    public const string PathKey = "Prism:Studio:Host:WebClient:Path";

    /// <summary>The prefixes the client's fallback never answers.</summary>
    public static readonly IReadOnlyList<string> Reserved = ["/api", "/health", "/.well-known", "/openapi"];

    /// <summary>The placeholder of the page's meta element <c>csp-nonce</c>, which each page served carries in place of a fresh nonce.</summary>
    public const string NoncePlaceholder = "__CSP_NONCE__";

    /// <summary>The policy of the application's page: script and style from Studio's origin only, no inline script, never in a frame. A page
    /// served also allows the style elements that carry its own nonce (<see cref="WithNonce"/>): the style engine inserts them at run time.</summary>
    public const string ApplicationPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; font-src 'self'; connect-src 'self'; " +
        "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

    /// <summary>The policy of the embedded chat's page without a valid token in its address: it may not be framed. With one, its frame ancestors
    /// are the token's origins (L10, section 12; T9.2): <see cref="EmbedPolicyFor"/>.</summary>
    public const string EmbedPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; font-src 'self'; connect-src 'self'; " +
        "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

    private const string ImmutableCache = "public, max-age=31536000, immutable";

    /// <summary>A policy that also allows the style elements carrying <paramref name="nonce"/>.</summary>
    public static string WithNonce(string policy, string nonce)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentException.ThrowIfNullOrEmpty(nonce);
        return policy.Replace("style-src 'self'", $"style-src 'self' 'nonce-{nonce}'", StringComparison.Ordinal);
    }

    /// <summary>A nonce for one page: 16 random bytes, in base64.</summary>
    public static string NewNonce() => Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

    /// <summary>The policy of the embedded chat's page for an embed token's origins: framed by pages of those origins only.</summary>
    public static string EmbedPolicyFor(IEnumerable<string> origins) =>
        EmbedPolicy.Replace("frame-ancestors 'none'", "frame-ancestors " + Infrastructure.Security.EmbedOrigins.FrameAncestors(origins), StringComparison.Ordinal);

    // The embedded page's policy for the token its address names (?token=), when the token is valid; otherwise it may not be framed.
    private static async Task<string> EmbedPolicyAsync(HttpContext context)
    {
        if (context.Request.Query["token"].ToString() is { Length: > 0 } token
            && context.RequestServices.GetService<Workspaces.Credentials.CredentialStore>() is { } store
            && await store.ResolveEmbedAsync(token, context.RequestAborted) is { IsSuccess: true } resolved)
        {
            return EmbedPolicyFor(resolved.Value.Origins);
        }

        return EmbedPolicy;
    }

    /// <summary>The folder of the client's build: the configured one, or <c>web</c> beside the host's assemblies; null when there is none, and
    /// the host then serves the API alone.</summary>
    public static string? Locate(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var path = configuration[PathKey] is { Length: > 0 } configured ? Path.GetFullPath(configured) : Path.Combine(AppContext.BaseDirectory, "web");
        return File.Exists(Path.Combine(path, "index.html")) ? path : null;
    }

    /// <summary>Serves the build in <paramref name="root"/>: its files, and the page for every other path that is not reserved. The fallback is an
    /// endpoint of the lowest order, so every route mapped before or after it wins.</summary>
    public static WebApplication UsePrismStudioWebClient(this WebApplication app, string root)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentException.ThrowIfNullOrEmpty(root);
        var files = new PhysicalFileProvider(root);
        // One endpoint below every route answers every other path, files included, so that a missing asset or an unknown API path is a problem and
        // never nothing. (The static-file middleware steps aside once routing has chosen an endpoint, so the files are served here.)
        app.MapFallback("{**path}", context => ServeAsync(context, files));
        return app;
    }

    /// <summary>Whether a path belongs to the API, which the fallback never answers with a page.</summary>
    public static bool IsReserved(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Reserved.Any(r => path.Equals(r, StringComparison.OrdinalIgnoreCase) || path.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase));
    }

    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    private static async Task ServeAsync(HttpContext context, PhysicalFileProvider files)
    {
        var path = context.Request.Path.Value ?? "/";
        var lastSegment = path[(path.LastIndexOf('/') + 1)..];
        var isRead = HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method);
        if (!isRead || IsReserved(path))
        {
            await StudioErrors.Create(StudioErrors.NotFound, "There is nothing at this address.").ToProblem().ExecuteAsync(context);
            return;
        }

        if (Path.HasExtension(lastSegment))
        {
            var file = files.GetFileInfo(path);
            if (!file.Exists || file.IsDirectory || !ContentTypes.TryGetContentType(file.Name, out var type))
            {
                await StudioErrors.Create(StudioErrors.NotFound, "There is nothing at this address.").ToProblem().ExecuteAsync(context);
                return;
            }

            var hashed = path.StartsWith("/assets/", StringComparison.Ordinal);
            var policy = !type.StartsWith("text/html", StringComparison.Ordinal) ? null
                : path.Equals("/embed.html", StringComparison.OrdinalIgnoreCase) ? await EmbedPolicyAsync(context) : ApplicationPolicy;
            if (policy is not null)
            {
                await SendPageAsync(context, file, policy);
                return;
            }

            await SendAsync(context, file, type, hashed ? ImmutableCache : "no-cache", policy);
            return;
        }
        var embed = path.Equals("/embed", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/embed/", StringComparison.OrdinalIgnoreCase);
        var page = files.GetFileInfo(embed ? "embed.html" : "index.html");
        if (!page.Exists)
        {
            await StudioErrors.Create(StudioErrors.NotFound, "The web client is not installed on this host.").ToProblem().ExecuteAsync(context);
            return;
        }

        await SendPageAsync(context, page, embed ? await EmbedPolicyAsync(context) : ApplicationPolicy);
    }

    // A page: its meta element csp-nonce given a fresh nonce, which its policy allows for style elements, never cached.
    private static async Task SendPageAsync(HttpContext context, IFileInfo file, string policy)
    {
        var nonce = NewNonce();
        string text;
        await using (var stream = file.CreateReadStream())
        using (var reader = new StreamReader(stream))
        {
            text = (await reader.ReadToEndAsync(context.RequestAborted)).Replace(NoncePlaceholder, nonce, StringComparison.Ordinal);
        }

        var body = System.Text.Encoding.UTF8.GetBytes(text);
        var headers = context.Response.Headers;
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength = body.Length;
        headers[HeaderNames.CacheControl] = "no-store";
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        headers[HeaderNames.ContentSecurityPolicy] = WithNonce(policy, nonce);
        if (!HttpMethods.IsHead(context.Request.Method))
        {
            await context.Response.Body.WriteAsync(body, context.RequestAborted);
        }
    }

    private static async Task SendAsync(HttpContext context, IFileInfo file, string contentType, string cache, string? policy)
    {
        var headers = context.Response.Headers;
        context.Response.ContentType = contentType;
        context.Response.ContentLength = file.Length;
        headers[HeaderNames.CacheControl] = cache;
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        if (policy is not null)
        {
            headers[HeaderNames.ContentSecurityPolicy] = policy;
        }

        if (!HttpMethods.IsHead(context.Request.Method))
        {
            await context.Response.SendFileAsync(file, context.RequestAborted);
        }
    }
}
