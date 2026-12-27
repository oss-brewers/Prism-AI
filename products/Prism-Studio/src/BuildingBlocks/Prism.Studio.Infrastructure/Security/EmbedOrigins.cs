using Microsoft.AspNetCore.Http;

namespace Prism.Studio.Infrastructure.Security;

/// <summary>The origins of an embed token (L08, section 1.2; T9.2): where a request to a public route comes from, whether a token admits it, and the
/// <c>frame-ancestors</c> of the embedded page. An origin is a scheme, a host and a port that is not the scheme's own, in lower case, and
/// nothing else, so that a stored origin can never carry more into a header than an origin.</summary>
public static class EmbedOrigins
{
    /// <summary>An origin in its one form (<c>https://shop.example</c>, <c>http://localhost:5173</c>); null for anything that is not an http or https
    /// origin without a user, a path beyond <c>/</c>, a query or a fragment.</summary>
    public static string? Normalise(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin) || origin.Length > 300 || origin.Any(c => char.IsWhiteSpace(c) || c is ';' or ',' or '\'' or '"' or '*')
            || !Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")
            || uri.UserInfo.Length > 0 || uri.AbsolutePath is not ("/" or "") || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.HostNameType == UriHostNameType.Unknown)
        {
            return null;
        }

        return uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }

    /// <summary>The origin of the request itself, as its page would be served: its scheme and host.</summary>
    public static string Own(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Normalise($"{request.Scheme}://{request.Host}") ?? $"{request.Scheme}://{request.Host}".ToLowerInvariant();
    }

    /// <summary>Where a request comes from: its <c>Origin</c> header; or, for a request of Studio's own page that a browser sends without one (a
    /// same-origin <c>GET</c>), the request's own origin, by <c>Sec-Fetch-Site: same-origin</c>. Null when neither says.</summary>
    public static string? Of(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Headers.Origin.ToString() is { Length: > 0 } origin)
        {
            return Normalise(origin);
        }

        return string.Equals(request.Headers["Sec-Fetch-Site"].ToString(), "same-origin", StringComparison.OrdinalIgnoreCase) ? Own(request) : null;
    }

    /// <summary>Whether a token's origins admit a request: from one of them, or from Studio's own embedded page, which a site frames only where its
    /// origin is one of them (<see cref="FrameAncestors"/>).</summary>
    public static bool Admits(HttpRequest request, IReadOnlyList<string> origins)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(origins);
        return Of(request) is { } origin && (origin == Own(request) || origins.Any(o => Normalise(o) == origin));
    }

    /// <summary>Whether the request comes from a page of another origin, which a browser lets read the answer only with the headers of CORS.</summary>
    public static bool IsCrossOrigin(HttpRequest request) => Of(request) is { } origin && origin != Own(request);

    /// <summary>The value of <c>frame-ancestors</c> for a token's origins: each in its one form, or <c>'none'</c> when none is valid.</summary>
    public static string FrameAncestors(IEnumerable<string>? origins)
    {
        var valid = (origins ?? []).Select(Normalise).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        return valid.Count == 0 ? "'none'" : string.Join(' ', valid);
    }
}
