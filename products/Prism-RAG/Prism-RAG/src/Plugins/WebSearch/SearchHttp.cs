using System.Globalization;
using System.Net;
using System.Text.Json;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Plugins.WebSearch;

/// <summary>The HTTP of the web search providers: a JSON answer, and each failure as the port exception of its kind.</summary>
internal static class SearchHttp
{
    /// <summary>The JSON of a search's answer.</summary>
    /// <exception cref="PortException">The provider refused the key, limited the calls, failed, or did not answer in time.</exception>
    public static async Task<JsonDocument> GetJsonAsync(HttpClient client, Uri address, IReadOnlyDictionary<string, string>? headers, string provider, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Accept.ParseAdd("application/json");
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (TaskCanceledException failure) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutPortException($"{provider} did not answer in time.", failure);
        }
        catch (HttpRequestException failure)
        {
            throw new TransientPortException($"{provider} could not be reached: {failure.Message}", failure);
        }

        using (response)
        {
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    throw new AuthenticationPortException($"{provider} refused the key.");
                case HttpStatusCode.TooManyRequests:
                    throw response.Headers.RetryAfter?.Delta is { } wait
                        ? new ThrottledPortException($"{provider} is limiting calls.", wait)
                        : new ThrottledPortException($"{provider} is limiting calls.");
                case >= HttpStatusCode.InternalServerError:
                    throw new TransientPortException($"{provider} failed ({((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)}).");
                case >= HttpStatusCode.BadRequest:
                    throw new PermanentPortException($"{provider} refused the search ({((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)}).");
            }

            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                try
                {
                    return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                catch (JsonException failure)
                {
                    throw new PermanentPortException($"{provider} answered with something other than JSON.", failure);
                }
            }
        }
    }

    /// <summary>The text of a property, or null.</summary>
    public static string? Text(JsonElement value, string property) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString() : null;
}
