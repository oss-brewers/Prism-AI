using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Net.Http.Headers;
using PrismRag.Infrastructure.Api;

namespace PrismRag.Api;

/// <summary>
/// Serves the built web client from <c>wwwroot</c>: its hashed assets cached for good, its entry page never cached and
/// sent with a content security policy whose style nonce is new for every response. A client route that is not a file
/// gets the entry page; an address under the API never does.
/// </summary>
internal static partial class StaticClient
{
    /// <summary>The text in <c>index.html</c> that each response replaces with its nonce; the web client reads it from its meta tag.</summary>
    public const string NoncePlaceholder = "__CSP_NONCE__";

    /// <summary>The caching of a file whose name carries its content hash: it never changes under that name.</summary>
    public const string ImmutableCaching = "public, max-age=31536000, immutable";

    private const string EntryPage = "index.html";

    /// <summary>The web client's public pages, which an embed token opens and a widget frames.</summary>
    private const string PublicPages = "/public";

    /// <summary>The address prefixes of the API, the compatible APIs and the API description, which never fall back to the web client.</summary>
    private static readonly string[] _serverPrefixes = ["/api", "/openai", "/mcp", "/openapi"];

    /// <summary>Whether a web root holds a built client.</summary>
    public static bool IsPresent(IWebHostEnvironment environment) => File.Exists(Path.Combine(environment.WebRootPath ?? string.Empty, EntryPage));

    /// <summary>Adds the static files and the entry page of the built web client.</summary>
    public static WebApplication UsePrismRagWebClient(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var template = File.ReadAllText(Path.Combine(app.Environment.WebRootPath, EntryPage));

        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(app.Environment.WebRootPath),
            OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = IsHashed(context.Context.Request.Path) ? ImmutableCaching : "no-cache",
        });

        // Routed, so that the static files never send the entry page without its policy.
        app.MapGet("/" + EntryPage, context => WriteEntryPageAsync(context, template))
            .AllowAnonymousBecause("The web client's entry page is public; the pages it shows ask the API for a session.")
            .ExcludeFromDescription();
        app.MapFallback("{*path:nonfile}", async context =>
            {
                if (IsServerAddress(context.Request.Path))
                {
                    await WriteNotFoundAsync(context).ConfigureAwait(false);
                    return;
                }

                await WriteEntryPageAsync(context, template, await FrameAncestorsAsync(context).ConfigureAwait(false)).ConfigureAwait(false);
            })
            .AllowAnonymousBecause("The web client's routes are public; the pages they show ask the API for a session.")
            .ExcludeFromDescription();
        return app;
    }

    /// <summary>Whether a file carries a content hash in its name, as the bundler names the files it writes under <c>assets/</c>.</summary>
    public static bool IsHashed(PathString path) => path.StartsWithSegments("/assets", StringComparison.Ordinal) && HashedName().IsMatch(path.Value!);

    private static bool IsServerAddress(PathString path) => _serverPrefixes.Any(prefix => path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase));

    private static Task WriteNotFoundAsync(HttpContext context)
    {
        // The status code pages write the problem document.
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Who may frame a page (FR-CHAT-019): a public page that an embed token opens, the origins the token allows, so that a
    /// widget mounts on those origins and the browser refuses it on any other; every other page, no one.
    /// </summary>
    private static async Task<string> FrameAncestorsAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments(PublicPages, StringComparison.OrdinalIgnoreCase)
            || context.Request.Query["token"].ToString() is not { Length: > 0 } token
            || await context.RequestServices.GetRequiredService<PrismRag.Identity.Contracts.IEmbedTokens>().OriginsAsync(token, context.RequestAborted).ConfigureAwait(false) is not { Count: > 0 } origins)
        {
            return "'none'";
        }

        // An origin is written as the browser sends it; anything that could break out of the directive is left out.
        return string.Join(' ', ["'self'", .. origins.Where(origin => Uri.TryCreate(origin, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" && origin.All(character => !char.IsWhiteSpace(character) && character is not (';' or ',' or '\'')))]);
    }

    private static Task WriteEntryPageAsync(HttpContext context, string template, string frameAncestors = "'none'")
    {
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        context.Response.Headers.ContentSecurityPolicy = ContentSecurityPolicy(nonce, frameAncestors);
        var headers = context.Response.Headers;
        headers.CacheControl = "no-cache";
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        context.Response.ContentType = "text/html; charset=utf-8";
        return context.Response.WriteAsync(template.Replace(NoncePlaceholder, nonce, StringComparison.Ordinal), context.RequestAborted);
    }

    /// <summary>
    /// The content security policy of a page of the web client (threat T7). Scripts come from the host alone, never inline
    /// and never evaluated; styles from the host or with the response's nonce, which the design system's style elements carry.
    /// The client shows what it fetched with the session as <c>blob:</c> addresses: images and avatars, audio and video, the
    /// file preview's sandboxed frame and the document opened in a tab, so those directives take <c>blob:</c> too (WP-9.10).
    /// The PDF viewer's worker is a file of the host. Plugins (<c>object-src</c>) are refused.
    /// </summary>
    public static string ContentSecurityPolicy(string nonce, string frameAncestors) => string.Join(
        "; ",
        "default-src 'self'",
        "script-src 'self'",
        $"style-src 'self' 'nonce-{nonce}'",
        "img-src 'self' data: blob:",
        "media-src 'self' blob:",
        "font-src 'self' data:",
        "connect-src 'self'",
        "worker-src 'self'",
        "frame-src 'self' blob:",
        "manifest-src 'self'",
        "object-src 'none'",
        "base-uri 'self'",
        "form-action 'self'",
        $"frame-ancestors {frameAncestors}");

    // Vite names a built file <name>-<hash>.<extension>, with a hash of eight characters or more.
    [GeneratedRegex(@"-[A-Za-z0-9_-]{8,}\.[A-Za-z0-9]+$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HashedName();
}
