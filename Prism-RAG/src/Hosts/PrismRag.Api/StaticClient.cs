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
        app.MapFallback("{*path:nonfile}", context => IsServerAddress(context.Request.Path) ? WriteNotFoundAsync(context) : WriteEntryPageAsync(context, template))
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

    private static Task WriteEntryPageAsync(HttpContext context, string template)
    {
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy = string.Join(
            "; ",
            "default-src 'self'",
            "script-src 'self'",
            $"style-src 'self' 'nonce-{nonce}'",
            "img-src 'self' data:",
            "font-src 'self'",
            "connect-src 'self'",
            "object-src 'none'",
            "base-uri 'self'",
            "form-action 'self'",
            "frame-ancestors 'none'");
        headers.CacheControl = "no-cache";
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        context.Response.ContentType = "text/html; charset=utf-8";
        return context.Response.WriteAsync(template.Replace(NoncePlaceholder, nonce, StringComparison.Ordinal), context.RequestAborted);
    }

    // Vite names a built file <name>-<hash>.<extension>, with a hash of eight characters or more.
    [GeneratedRegex(@"-[A-Za-z0-9_-]{8,}\.[A-Za-z0-9]+$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HashedName();
}
