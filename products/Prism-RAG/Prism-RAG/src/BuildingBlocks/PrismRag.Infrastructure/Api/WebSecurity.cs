using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace PrismRag.Infrastructure.Api;

/// <summary>
/// The security headers every response of the API host carries (WP-9.10, threats T7 and T8 of design document 07,
/// section 5), under <c>Prism:Rag:Security:Headers</c>.
/// </summary>
public sealed class SecurityHeadersOptions
{
    /// <summary>The configuration section the options are read from.</summary>
    public const string Section = "Prism:Rag:Security:Headers";

    /// <summary>
    /// How long a browser keeps to HTTPS for the host after a response over HTTPS, in days (<c>Strict-Transport-Security</c>,
    /// NFR-SEC-006). Sent outside development only; 0 sends no such header, for a deployment whose proxy sends its own.
    /// </summary>
    public int HstsMaxAgeDays { get; set; } = 365;

    /// <summary>Whether the HTTPS rule covers the host's subdomains too (<c>includeSubDomains</c>).</summary>
    public bool HstsIncludeSubDomains { get; set; } = true;

    /// <summary>Whether the header asks to be preloaded into browsers (<c>preload</c>); only for a domain submitted to the preload list.</summary>
    public bool HstsPreload { get; set; }
}

/// <summary>
/// The cross-origin policy of the API (NFR-SEC-015: deny by default), under <c>Prism:Rag:Security:Cors</c>. With no origin
/// listed, no response says another origin may read it. A listed origin may call the API with a key or a token in the
/// <c>Authorization</c> header, never with the session cookie: credentials are not allowed across origins.
/// </summary>
public sealed class CrossOriginOptions
{
    /// <summary>The configuration section the options are read from.</summary>
    public const string Section = "Prism:Rag:Security:Cors";

    /// <summary>The origins, such as <c>https://portal.example.com</c>, whose pages may call the API with a key; none by default.</summary>
    public IList<string> AllowedOrigins { get; } = [];

    /// <summary>How long a browser may keep the answer to a preflight request.</summary>
    public TimeSpan PreflightMaxAge { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>The problems of the options, each naming its key; none when they are valid.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        foreach (var origin in AllowedOrigins)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var address) || address.Scheme is not ("https" or "http")
                || address.PathAndQuery != "/" || origin.EndsWith('/', StringComparison.Ordinal) || !string.IsNullOrEmpty(address.UserInfo))
            {
                problems.Add($"{Section}:{nameof(AllowedOrigins)} has '{origin}', which is not an origin such as https://portal.example.com (a scheme and a host, no path, no wildcard).");
            }
        }

        if (PreflightMaxAge < TimeSpan.Zero || PreflightMaxAge > TimeSpan.FromDays(1))
        {
            problems.Add($"{Section}:{nameof(PreflightMaxAge)} is {PreflightMaxAge}; choose from 0 to one day.");
        }

        return problems;
    }
}

/// <summary>
/// Puts the security headers on every response, whatever answered it: an endpoint, the static files, the status code
/// pages or the exception handler (WP-9.10). A header a response set itself is kept, so that the web client's entry page
/// keeps its own content security policy and a public page the origins that may frame it.
/// </summary>
/// <param name="options">The options.</param>
/// <param name="environment">The host's environment: development sends no HSTS.</param>
public sealed class SecurityHeadersMiddleware(IOptions<SecurityHeadersOptions> options, IHostEnvironment environment) : IMiddleware
{
    /// <summary>
    /// The content security policy of every response that is not a page of the web client: nothing it holds may run, load
    /// or be framed, so that content the browser is tricked into rendering as a page does nothing (threat T7).
    /// </summary>
    public const string DefaultContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";

    /// <summary>The browser features a page of the platform may use: the microphone, for dictation in chat, and nothing else.</summary>
    public const string PermissionsPolicy = "accelerometer=(), autoplay=(), camera=(), display-capture=(), geolocation=(), gyroscope=(), hid=(), magnetometer=(), microphone=(self), midi=(), payment=(), serial=(), usb=(), xr-spatial-tracking=()";

    /// <summary>
    /// The address of the scripts other sites load to embed the platform, such as the chat widget's <c>/embed/v1.js</c>
    /// (FR-CHAT-019): another origin's page loads them, so they are the one resource another origin may embed.
    /// </summary>
    public const string EmbedScripts = "/embed";

    /// <summary>Where no response may be cached by the browser or a proxy: the API and its compatible surfaces, whose answers hold a workspace's data.</summary>
    private static readonly string[] _uncachedPrefixes = ["/api", "/openai", "/mcp"];

    /// <inheritdoc />
    public Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        context.Response.OnStarting(static state =>
        {
            var (middleware, http) = ((SecurityHeadersMiddleware, HttpContext))state;
            middleware.Apply(http);
            return Task.CompletedTask;
        }, (this, context));
        return next(context);
    }

    /// <summary>Adds the headers a response does not carry yet.</summary>
    public void Apply(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        SetIfAbsent(headers, "Referrer-Policy", "no-referrer");
        SetIfAbsent(headers, "Cross-Origin-Opener-Policy", "same-origin");
        // Everything is for this origin alone, but for the embed scripts, which other sites' pages load.
        SetIfAbsent(headers, "Cross-Origin-Resource-Policy", context.Request.Path.StartsWithSegments(EmbedScripts, StringComparison.OrdinalIgnoreCase) ? "cross-origin" : "same-origin");
        SetIfAbsent(headers, "Permissions-Policy", PermissionsPolicy);

        // A script is not a page: its policy would bind a worker that runs it (the PDF viewer's), which the page's policy governs.
        var contentType = context.Response.ContentType ?? string.Empty;
        if (!contentType.Contains("javascript", StringComparison.OrdinalIgnoreCase))
        {
            SetIfAbsent(headers, HeaderNames.ContentSecurityPolicy, DefaultContentSecurityPolicy);
        }

        // Framing: refused unless the response's own policy names who may frame it, as a public page's does.
        var policy = headers.ContentSecurityPolicy.ToString();
        if (!policy.Contains("frame-ancestors", StringComparison.Ordinal) || policy.Contains("frame-ancestors 'none'", StringComparison.Ordinal))
        {
            SetIfAbsent(headers, HeaderNames.XFrameOptions, "DENY");
        }

        if (_uncachedPrefixes.Any(prefix => context.Request.Path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            SetIfAbsent(headers, HeaderNames.CacheControl, "no-store");
        }

        var settings = options.Value;
        if (context.Request.IsHttps && !environment.IsDevelopment() && settings.HstsMaxAgeDays > 0)
        {
            var value = $"max-age={(long)TimeSpan.FromDays(settings.HstsMaxAgeDays).TotalSeconds}"
                + (settings.HstsIncludeSubDomains ? "; includeSubDomains" : string.Empty)
                + (settings.HstsPreload ? "; preload" : string.Empty);
            SetIfAbsent(headers, HeaderNames.StrictTransportSecurity, value);
        }
    }

    private static void SetIfAbsent(IHeaderDictionary headers, string name, string value)
    {
        if (!headers.ContainsKey(name))
        {
            headers[name] = value;
        }
    }
}

/// <summary>Registers and uses the security headers and the cross-origin policy.</summary>
public static class WebSecurityExtensions
{
    /// <summary>The name of the cross-origin policy of the API.</summary>
    public const string CorsPolicy = "PrismRag";

    /// <summary>The request headers a listed origin may send.</summary>
    public static IReadOnlyList<string> AllowedRequestHeaders { get; } = ["Authorization", "Content-Type", "Accept", "Accept-Language", "X-Workspace-Id", "Idempotency-Key", "If-Match", "If-None-Match", "Last-Event-ID", "Mcp-Session-Id", "Mcp-Protocol-Version"];

    /// <summary>The response headers a listed origin's script may read.</summary>
    public static IReadOnlyList<string> ExposedResponseHeaders { get; } = ["ETag", "Location", "Retry-After", "Deprecation", "Sunset", "Link", "Mcp-Session-Id"];

    /// <summary>Registers the security headers and the cross-origin policy, checking the configuration at start-up.</summary>
    /// <exception cref="InvalidOperationException">An origin is not one, naming the key.</exception>
    public static IServiceCollection AddPrismRagWebSecurity(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<SecurityHeadersOptions>().Bind(configuration.GetSection(SecurityHeadersOptions.Section))
            .Validate(options => options.HstsMaxAgeDays is >= 0 and <= 3650, $"{SecurityHeadersOptions.Section}:{nameof(SecurityHeadersOptions.HstsMaxAgeDays)} is from 0 to 3650.")
            .ValidateOnStart();
        services.AddSingleton<SecurityHeadersMiddleware>();

        var crossOrigin = new CrossOriginOptions();
        configuration.GetSection(CrossOriginOptions.Section).Bind(crossOrigin);
        if (crossOrigin.Problems() is { Count: > 0 } problems)
        {
            throw new InvalidOperationException(string.Join(' ', problems));
        }

        services.AddCors(cors => cors.AddPolicy(CorsPolicy, Policy(crossOrigin)));
        return services;
    }

    /// <summary>The cross-origin policy the options describe: the listed origins with a key, never with a cookie.</summary>
    public static CorsPolicy Policy(CrossOriginOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var builder = new CorsPolicyBuilder()
            .WithMethods(HttpMethods.Get, HttpMethods.Head, HttpMethods.Post, HttpMethods.Put, HttpMethods.Patch, HttpMethods.Delete)
            .WithHeaders([.. AllowedRequestHeaders])
            .WithExposedHeaders([.. ExposedResponseHeaders])
            .SetPreflightMaxAge(options.PreflightMaxAge)
            .DisallowCredentials();
        builder = options.AllowedOrigins.Count > 0 ? builder.WithOrigins([.. options.AllowedOrigins]) : builder.SetIsOriginAllowed(static _ => false);
        return builder.Build();
    }

    /// <summary>Puts the security headers on every response; the first middleware, so that an error's response carries them too.</summary>
    public static IApplicationBuilder UsePrismRagSecurityHeaders(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<SecurityHeadersMiddleware>();
    }

    /// <summary>Applies the cross-origin policy, before authentication, so that a preflight request is answered without a credential.</summary>
    public static IApplicationBuilder UsePrismRagCors(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseCors(CorsPolicy);
    }
}
