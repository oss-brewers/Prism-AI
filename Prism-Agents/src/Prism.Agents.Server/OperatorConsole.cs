using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;

namespace Prism.Agents.Server;

/// <summary>Serves the operator console (<c>src/Prism.Agents.WebUI.Operator</c>, built to static files) from a host's application (WP-8.11; design 11,
/// section 9.1), as Prism Gateway's reference host serves its console. The files need no authentication and the console adds none: it calls the
/// routes of <see cref="PrismAgentsEndpoints.MapPrismAgents"/> with the host's own credential, a cookie of the host's sign-in or a bearer token
/// the operator pastes. A path under the console's path that is not a file falls back to its <c>index.html</c>, so that a deep link works; every
/// response under it carries a content security policy that allows only the application's own origin.</summary>
public static class PrismAgentsOperatorConsole
{
    /// <summary>The path the console is served under by default, and the base it is built with (its <c>vite.config.ts</c>).</summary>
    public const string DefaultPath = "/console";

    /// <summary>The element of the console's <c>index.html</c> that names the prefix of the routes it calls; its <c>content</c> is replaced by the
    /// prefix given to <see cref="MapPrismAgentsOperatorConsole"/>.</summary>
    public const string ApiPrefixMetaName = "prism-agents-api";

    /// <summary>The headers of every response under the console's path.</summary>
    public static IReadOnlyDictionary<string, string> SecurityHeaders { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self'; " +
            "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'",
        ["X-Content-Type-Options"] = "nosniff",
        ["X-Frame-Options"] = "DENY",
        ["Referrer-Policy"] = "no-referrer",
        ["Cross-Origin-Opener-Policy"] = "same-origin",
        ["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()",
    };

    /// <summary>Serves the built console from <paramref name="root"/> under <paramref name="path"/>, telling it that the routes of Prism-Agents are
    /// mapped under <paramref name="apiPrefix"/>. The console must have been built with <paramref name="path"/> as its base
    /// (<c>PRISM_WEBUI_BASE</c>, <c>/console/</c> by default). Call it before the routes are mapped; it shadows no route outside its path.</summary>
    /// <param name="app">The host's application.</param>
    /// <param name="root">The folder of the built console (its <c>dist</c>), absolute or relative to the working directory.</param>
    /// <param name="apiPrefix">The prefix the host gave <see cref="PrismAgentsEndpoints.MapPrismAgents"/>, such as <c>/agents-api</c>.</param>
    /// <param name="path">The path to serve the console under; <see cref="DefaultPath"/> by default.</param>
    /// <returns>The application.</returns>
    /// <exception cref="InvalidOperationException">The folder holds no <c>index.html</c>, or that file has no element naming the prefix.</exception>
    public static IApplicationBuilder MapPrismAgentsOperatorConsole(this IApplicationBuilder app, string root, string apiPrefix, string path = DefaultPath)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(apiPrefix);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var basePath = new PathString("/" + path.Trim('/'));
        var folder = Path.GetFullPath(root);
        var index = Path.Combine(folder, "index.html");
        if (!File.Exists(index))
        {
            throw new InvalidOperationException($"The operator console is not built: {index} does not exist. Build src/Prism.Agents.WebUI.Operator (build.ps1 webui), or give its dist folder.");
        }

        var page = Encoding.UTF8.GetBytes(WithApiPrefix(File.ReadAllText(index), apiPrefix.TrimEnd('/')));
        var files = new PhysicalFileProvider(folder);
        app.UseWhen(c => c.Request.Path.StartsWithSegments(basePath), branch =>
        {
            branch.Use(async (context, next) =>
            {
                // The base without its slash: the console's relative routes need the base with it.
                if (string.Equals(context.Request.Path.Value, basePath.Value, StringComparison.Ordinal))
                {
                    context.Response.Redirect(basePath + "/" + context.Request.QueryString, permanent: false);
                    return;
                }

                context.Response.OnStarting(() =>
                {
                    foreach (var (name, value) in SecurityHeaders)
                    {
                        context.Response.Headers[name] = value;
                    }

                    return Task.CompletedTask;
                });
                await next(context);
            });

            // index.html is always the copy that names the prefix, never the file as built.
            branch.Use((context, next) => IsIndex(context, basePath) ? SendIndexAsync(context, page) : next(context));
            branch.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = files,
                RequestPath = basePath,
                OnPrepareResponse = c =>
                {
                    // Hashed bundles never change; the rest is checked again, so that a new release is picked up at once.
                    c.Context.Response.Headers.CacheControl = c.Context.Request.Path.StartsWithSegments(basePath + "/assets")
                        ? "public, max-age=31536000, immutable"
                        : "no-cache";
                },
            });

            // A deep link: a path under the console's that no file answers gets the console, which routes in the browser. A missing asset, and any
            // method but GET and HEAD, is a 404. This ends the branch, so a path with a dot in it (a run or tenant identifier) still reaches the console.
            branch.Run(context =>
            {
                if (context.Request.Path.StartsWithSegments(basePath + "/assets") || (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method)))
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return Task.CompletedTask;
                }

                return SendIndexAsync(context, page);
            });
        });

        return app;
    }

    private static bool IsIndex(HttpContext context, PathString basePath) =>
        (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
        && context.Request.Path.StartsWithSegments(basePath, out var rest) && (rest.Value is "/" or "/index.html");

    private static Task SendIndexAsync(HttpContext context, byte[] page)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.ContentLength = page.Length;
        return HttpMethods.IsHead(context.Request.Method) ? Task.CompletedTask : context.Response.Body.WriteAsync(page, context.RequestAborted).AsTask();
    }

    // The console reads the prefix from <meta name="prism-agents-api" content="...">, which its index.html carries with the default prefix.
    private static string WithApiPrefix(string html, string apiPrefix)
    {
        var marker = $"<meta name=\"{ApiPrefixMetaName}\" content=\"";
        var start = html.IndexOf(marker, StringComparison.Ordinal);
        var end = start < 0 ? -1 : html.IndexOf('"', start + marker.Length);
        if (end < 0)
        {
            throw new InvalidOperationException($"The operator console's index.html has no <meta name=\"{ApiPrefixMetaName}\"> element: it is not the console's, or it was built from another version.");
        }

        return string.Concat(html.AsSpan(0, start + marker.Length), HtmlEncoder.Default.Encode(apiPrefix), html.AsSpan(end));
    }
}
