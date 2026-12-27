using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;

namespace Prism.Studio.Apps.Public;

/// <summary>Who a visitor of a shared or embedded app is (L07, section 2; T9.2): a random identifier of 128 bits in a cookie of the embedded page's
/// own origin, scoped to the token's public routes, protected so that only Studio makes one, and bound to the token that made it. A visitor's
/// sessions are theirs while they hold it. The cookie is <c>HttpOnly</c>, <c>Secure</c>, <c>SameSite=None</c> and <c>Partitioned</c>, so that it
/// travels from a page framed by another site and is kept apart for each site that frames it.</summary>
public sealed class PublicVisitors(IDataProtectionProvider protection)
{
    /// <summary>The cookie's name.</summary>
    public const string Cookie = "prism-visitor";

    /// <summary>The prefix of the public routes of an app, before its token.</summary>
    public const string RoutePrefix = "/api/v1/public/apps/";

    /// <summary>How long a visitor is known without coming back.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    private const int IdentifierLength = 22;

    private readonly IDataProtector _protector = protection.CreateProtector("Prism.Studio.Apps.PublicVisitor.v1");

    /// <summary>The visitor a request names for a token, by its cookie: <c>&lt;prefix&gt;:&lt;identifier&gt;</c>; null without one, or with one that
    /// Studio did not make for this token.</summary>
    public string? Find(HttpContext http, string prefix)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        if (http.Request.Cookies[Cookie] is not { Length: > 0 and <= 1024 } value)
        {
            return null;
        }

        try
        {
            var visitor = _protector.Unprotect(value);
            return visitor.Length == prefix.Length + 1 + IdentifierLength && visitor.StartsWith(prefix + ":", StringComparison.Ordinal) ? visitor : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>The visitor a request names for a token, or a new one; either way the response sets the cookie again, for another
    /// <see cref="Lifetime"/>.</summary>
    public string Ensure(HttpContext http, string token, string prefix)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrEmpty(token);
        var visitor = Find(http, prefix) ?? $"{prefix}:{Base64Url(RandomNumberGenerator.GetBytes(16))}";
        var options = new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.None,
            Path = RoutePrefix + token,
            MaxAge = Lifetime,
            IsEssential = true,
        };
        options.Extensions.Add("Partitioned");
        http.Response.Cookies.Append(Cookie, _protector.Protect(visitor), options);
        return visitor;
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
