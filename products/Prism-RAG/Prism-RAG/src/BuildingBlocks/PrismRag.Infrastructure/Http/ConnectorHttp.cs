using System.Net;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Infrastructure.Http;

/// <summary>
/// The HTTP calls of data source connectors (WP-8.1; design document 05, section 14): a guarded client named for the
/// connector, so that its calls are kept apart and refused on private addresses, and the source's answers as the port's
/// failures. A source that asks to wait (429, or 503 with <c>Retry-After</c>) is a <see cref="ThrottledPortException"/>
/// with the time it asked for, which pauses the sync without using a retry; a refused credential (401, 403) is an
/// <see cref="AuthenticationPortException"/>, which renews an OAuth token once; a timeout or a fault of the source (408,
/// 5xx) is transient and retried by the job; anything else is permanent.
/// </summary>
public static class ConnectorHttp
{
    /// <summary>How long a source that asks to wait without saying how long is waited for.</summary>
    public static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromMinutes(1);

    /// <summary>The guarded client of a connector.</summary>
    public static HttpClient CreateClient(IGuardedHttpClientFactory clients, string connectorId)
    {
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectorId);
        return clients.CreateClient($"connector:{connectorId}");
    }

    /// <summary>Sends a request and returns a successful answer; any other answer, or a call that fails, is thrown as the port's failure.</summary>
    public static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(clock);
        var what = $"The source at {request.RequestUri?.Host}";
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or TimeoutException && !cancellationToken.IsCancellationRequested)
        {
            throw GuardedHttpServiceCollectionExtensions.Failure(failure, what);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            throw FailureOf(response, what, clock);
        }
    }

    /// <summary>The port's failure an unsuccessful answer is.</summary>
    public static PortException FailureOf(HttpResponseMessage response, string what, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(clock);
        var status = (int)response.StatusCode;
        return response.StatusCode switch
        {
            HttpStatusCode.TooManyRequests => new ThrottledPortException($"{what} asks to wait (429).", RetryAfterOf(response, clock)),
            HttpStatusCode.ServiceUnavailable when response.Headers.RetryAfter is not null => new ThrottledPortException($"{what} asks to wait (503).", RetryAfterOf(response, clock)),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new AuthenticationPortException($"{what} refused the credential ({status})."),
            HttpStatusCode.RequestTimeout => new TimeoutPortException($"{what} did not answer in time (408)."),
            _ when status >= 500 => new TransientPortException($"{what} failed ({status})."),
            _ => new PermanentPortException($"{what} refused the request ({status})."),
        };
    }

    /// <summary>How long the source asked to wait: its <c>Retry-After</c> as seconds or a date, at least one second, or the default.</summary>
    public static TimeSpan RetryAfterOf(HttpResponseMessage response, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(clock);
        var wait = response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - clock.GetUtcNow(),
            _ => DefaultRetryAfter,
        };
        return wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait;
    }
}
