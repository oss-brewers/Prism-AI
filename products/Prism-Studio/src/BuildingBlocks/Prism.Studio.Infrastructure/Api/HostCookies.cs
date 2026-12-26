using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Prism.Studio.Infrastructure.Api;

/// <summary>
/// The names and attributes of the cookies the hosts issue: the session, anti-forgery, external sign-in and
/// second-factor cookies (design document 07, section 2). Where credentials may not travel over plain HTTP, which is
/// the default outside development, every name takes the <c>__Host-</c> prefix and every cookie meets its rules:
/// <c>Secure</c>, <c>Path=/</c> and no <c>Domain</c>, so that a browser takes it only from this host over HTTPS, and a
/// sibling subdomain or a man in the middle on plain HTTP cannot set or shadow it. Where plain HTTP is allowed (in
/// development, or with <see cref="RequestProtection.AllowPlainHttpSetting"/>), a browser would refuse a prefixed
/// cookie over HTTP, so the names stay unprefixed and a host-written cookie keeps its narrower path.
/// </summary>
public sealed class HostCookies
{
    /// <summary>The prefix of every cookie name where plain HTTP is not allowed.</summary>
    public const string Prefix = "__Host-";

    /// <summary>Cookies for a host whose credentials travel over HTTPS only: prefixed.</summary>
    public static readonly HostCookies HttpsOnly = new(prefixed: true);

    /// <summary>Cookies for a host that allows plain HTTP: unprefixed.</summary>
    public static readonly HostCookies PlainHttpAllowed = new(prefixed: false);

    private HostCookies(bool prefixed) => Prefixed = prefixed;

    /// <summary>Whether the names take <see cref="Prefix"/>.</summary>
    public bool Prefixed { get; }

    /// <summary>The cookies of a host in an environment with its configuration.</summary>
    public static HostCookies For(IConfiguration configuration, IHostEnvironment environment) =>
        RequestProtection.AllowsPlainHttp(configuration, environment) ? PlainHttpAllowed : HttpsOnly;

    /// <summary>The name a cookie is issued and read under.</summary>
    /// <param name="name">Its name without the prefix, such as <c>prismrag_session</c>.</param>
    public string Name(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return Prefixed ? Prefix + name : name;
    }

    /// <summary>
    /// The attributes of a short-lived cookie a host writes itself: HTTP-only, with the given same-site mode. Prefixed it
    /// is secure and on the whole site; unprefixed it is on <paramref name="path"/>, and secure over HTTPS.
    /// </summary>
    public CookieOptions Options(HttpRequest request, SameSiteMode sameSite, string path, TimeSpan? maxAge = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(path);
        return new CookieOptions
        {
            HttpOnly = true,
            SameSite = sameSite,
            Secure = Prefixed || request.IsHttps,
            Path = Prefixed ? "/" : path,
            Domain = null,
            MaxAge = maxAge,
            IsEssential = true,
        };
    }
}
