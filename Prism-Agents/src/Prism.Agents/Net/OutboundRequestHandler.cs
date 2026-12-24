using System.Net;
using System.Runtime.ExceptionServices;
using Prism.Agents.Security;

namespace Prism.Agents.Net;

/// <summary>The outer handler of a guarded client (design 06, section 8): it checks each request's address, follows redirects itself up to
/// <see cref="OutboundHttpOptions.MaxRedirects"/>, each one checked as a new destination and never from <c>https</c> to <c>http</c>, drops the
/// credentials of a request whose redirect changes its origin, and surfaces the guard's refusal at connection as the
/// <see cref="OutboundBlockedException"/> itself rather than inside an <see cref="HttpRequestException"/>.</summary>
internal sealed class OutboundRequestHandler(OutboundGuard guard) : DelegatingHandler
{
    private static readonly string[] OriginBound = ["Authorization", "Cookie", "Proxy-Authorization"];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var current = request;
        for (var hops = 0; ; hops++)
        {
            guard.CheckUri(current.RequestUri);
            var response = await SendCheckedAsync(current, cancellationToken).ConfigureAwait(false);
            if (guard.Options.MaxRedirects == 0 || !IsRedirect(response.StatusCode) || response.Headers.Location is not { } location)
            {
                return response;
            }

            var from = current.RequestUri!;
            var target = location.IsAbsoluteUri ? location : new Uri(from, location);
            response.Dispose();
            if (hops >= guard.Options.MaxRedirects)
            {
                throw new OutboundBlockedException(OutboundBlockReason.Redirects, target.IsAbsoluteUri ? target.IdnHost : string.Empty,
                    $"The outbound guard stopped after {guard.Options.MaxRedirects} redirects ({OutboundHttpOptions.Section}:MaxRedirects).");
            }

            if (from.Scheme == Uri.UriSchemeHttps && target.IsAbsoluteUri && target.Scheme == Uri.UriSchemeHttp)
            {
                throw new OutboundBlockedException(OutboundBlockReason.TlsRequired, target.IdnHost, $"The outbound guard refused a redirect from https to http at {target.IdnHost}.");
            }

            guard.CheckUri(target);
            current = Follow(current, response.StatusCode, target);
        }
    }

    private async Task<HttpResponseMessage> SendCheckedAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException failure) when (failure.InnerException is OutboundBlockedException blocked)
        {
            ExceptionDispatchInfo.Throw(blocked);
            throw;
        }
    }

    private static bool IsRedirect(HttpStatusCode status) => status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
        or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    // The next hop's request: 303, and 301 or 302 after a POST, become a GET without content; 307 and 308 keep the method and the content.
    private static HttpRequestMessage Follow(HttpRequestMessage previous, HttpStatusCode status, Uri target)
    {
        var toGet = (status == HttpStatusCode.SeeOther && previous.Method != HttpMethod.Head)
            || (status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found && previous.Method == HttpMethod.Post);
        var next = new HttpRequestMessage(toGet ? HttpMethod.Get : previous.Method, target)
        {
            Version = previous.Version,
            VersionPolicy = previous.VersionPolicy,
            Content = toGet ? null : previous.Content,
        };
        var sameOrigin = Uri.Compare(previous.RequestUri, target, UriComponents.SchemeAndServer, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;
        foreach (var (name, values) in previous.Headers)
        {
            if (sameOrigin || !OriginBound.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                next.Headers.TryAddWithoutValidation(name, values);
            }
        }

        foreach (var (key, value) in previous.Options)
        {
            ((IDictionary<string, object?>)next.Options)[key] = value;
        }

        return next;
    }
}
