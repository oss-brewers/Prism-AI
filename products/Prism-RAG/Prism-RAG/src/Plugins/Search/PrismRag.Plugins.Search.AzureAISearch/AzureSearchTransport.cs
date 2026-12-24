using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Plugins.Search.AzureAISearch;

/// <summary>
/// The REST calls to the search service through an <see cref="HttpClient"/> of the host's factory, signed with the API key
/// or a token of the host's Azure identity, and what a failure means: an unreachable or overloaded service is transient,
/// a refused credential an authentication failure, a call that outlived its time a timeout, anything else permanent.
/// </summary>
internal sealed class AzureSearchTransport(IHttpClientFactory clients, string clientName, AzureAISearchOptions options, TokenCredential? credential)
{
    // The service may begin a plain-text answer, such as a count, with a byte order mark.
    private const char ByteOrderMark = (char)0xFEFF;

    private static readonly MediaTypeHeaderValue _json = new("application/json");

    private readonly Lazy<string?> _apiKey = new(() =>
        !string.IsNullOrEmpty(options.ApiKeyFile) ? File.ReadAllText(options.ApiKeyFile).Trim() : options.ApiKey);

    /// <summary>Sends a JSON body, or none, to a path of the service and returns the answer; null for a 404 when <paramref name="missingIsNull"/> is set.</summary>
    /// <param name="method">The method.</param>
    /// <param name="path">The path, without the version, which is added.</param>
    /// <param name="body">The body, or null.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <param name="missingIsNull">Whether a 404 is an answer of nothing rather than a failure.</param>
    public async Task<JsonNode?> SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken cancellationToken, bool missingIsNull = false)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(options.Timeout);
        var separator = path.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        using var request = new HttpRequestMessage(method, new Uri(options.Endpoint!, $"{path}{separator}api-version={Uri.EscapeDataString(options.ApiVersion)}"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8);
            request.Content.Headers.ContentType = _json;
        }

        try
        {
            await SignAsync(request, limit.Token).ConfigureAwait(false);
            var client = clients.CreateClient(clientName);
            using var response = await client.SendAsync(request, limit.Token).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return text.Length == 0 ? null : JsonNode.Parse(text.TrimStart(ByteOrderMark));
            }

            if (response.StatusCode == HttpStatusCode.NotFound && missingIsNull)
            {
                return null;
            }

            throw Failure(response.StatusCode, Reason(text));
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutPortException($"Azure AI Search did not answer within {options.Timeout}.", exception);
        }
        catch (HttpRequestException exception)
        {
            throw new TransientPortException($"Azure AI Search cannot be reached: {exception.Message}", exception);
        }
        catch (Azure.Identity.AuthenticationFailedException exception)
        {
            throw new AuthenticationPortException($"The host's Azure identity could not sign in to Azure AI Search: {exception.Message}", exception);
        }
    }

    /// <summary>What a refused call means, by its status.</summary>
    public static PortException Failure(HttpStatusCode status, string reason)
    {
        var message = $"Azure AI Search refused the call ({(int)status}): {reason}";
        return status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new AuthenticationPortException(message),
            HttpStatusCode.TooManyRequests => new ThrottledPortException(message),
            HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => new TimeoutPortException(message),
            >= HttpStatusCode.InternalServerError => new TransientPortException(message),
            _ => new PermanentPortException(message),
        };
    }

    /// <summary>The message of the error the service answered with, or the answer itself.</summary>
    public static string Reason(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is JsonObject answer && answer["error"] is JsonObject error)
            {
                return $"{error["code"]}: {error["message"]}";
            }
        }
        catch (JsonException)
        {
            // Not JSON: the text itself says what went wrong.
        }

        return text.Length > 500 ? text[..500] : text;
    }

    private async Task SignAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (_apiKey.Value is { Length: > 0 } key)
        {
            request.Headers.Add("api-key", key);
            return;
        }

        if (credential is not null)
        {
            var token = await credential.GetTokenAsync(new TokenRequestContext([options.TokenScope]), cancellationToken).ConfigureAwait(false);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        }
    }
}
