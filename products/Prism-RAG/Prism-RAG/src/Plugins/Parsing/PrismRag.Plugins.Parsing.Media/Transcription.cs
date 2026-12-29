using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;

namespace PrismRag.Plugins.Parsing.Media;

/// <summary>
/// The Media parsers' settings (<c>Prism:Rag:Plugins:Catalogue:parsing.media</c>, C2.2): the speech-to-text service the
/// audio parser transcribes with. Prism Gateway serves chat, embeddings and reranking, not transcription (RAG-DEP-2), so the
/// parser that needs it holds its client. Without an endpoint the parser asks the host's document models, until C2.3.
/// </summary>
public sealed class MediaParsingOptions
{
    /// <summary>The base address of a transcription API that speaks OpenAI's <c>/audio/transcriptions</c>, such as https://api.openai.com/v1/.</summary>
    public Uri? TranscriptionEndpoint { get; set; }

    /// <summary>The transcription model.</summary>
    public string TranscriptionModel { get; set; } = "whisper-1";

    /// <summary>The API key, sent as a bearer token; set it from a secret store or the environment, never in a file.</summary>
    public string? TranscriptionApiKey { get; set; }

    /// <summary>How long one piece of a recording may take to transcribe.</summary>
    public TimeSpan TranscriptionTimeout { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>A speech-to-text client over an OpenAI-compatible transcription API (C2.2).</summary>
/// <param name="clients">The host's client factory, which holds <see cref="ClientName"/>.</param>
/// <param name="settings">The settings.</param>
public sealed class HttpSpeechToText(IHttpClientFactory clients, MediaParsingOptions settings) : ISpeechToText
{
    /// <summary>The name of the client in the host's client factory.</summary>
    public const string ClientName = "parsing.media.transcription";

    /// <inheritdoc />
    public async Task<Transcript> TranscribeAsync(Stream audio, TranscriptionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audio);
        var endpoint = settings.TranscriptionEndpoint ?? throw new PermanentPortException("No transcription endpoint is configured for the audio parser.");
        using var form = new MultipartFormDataContent();
        using var file = new StreamContent(audio);
        file.Headers.ContentType = new MediaTypeHeaderValue(options?.MediaType ?? "application/octet-stream");
        using var model = new StringContent(settings.TranscriptionModel);
        using var format = new StringContent("verbose_json");
        using var granularity = new StringContent("segment");
        using var language = new StringContent(options?.Language ?? string.Empty);
        using var prompt = new StringContent(options?.Prompt ?? string.Empty);
        form.Add(file, "file", "audio" + Extension(options?.MediaType));
        form.Add(model, "model");
        form.Add(format, "response_format");
        form.Add(granularity, "timestamp_granularities[]");
        if (options?.Language is { Length: > 0 })
        {
            form.Add(language, "language");
        }

        if (options?.Prompt is { Length: > 0 })
        {
            form.Add(prompt, "prompt");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint.ToString().TrimEnd('/') + "/audio/transcriptions")) { Content = form };
        if (settings.TranscriptionApiKey is { Length: > 0 } key)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        var http = clients.CreateClient(ClientName);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.TranscriptionTimeout);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new TransientPortException($"The transcription service could not be reached: {exception.Message}", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TransientPortException("The transcription service did not answer in time.", exception);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                var message = string.Create(CultureInfo.InvariantCulture, $"The transcription service answered {status}.");
                throw status is 408 or 429 or >= 500 ? new TransientPortException(message) : new PermanentPortException(message);
            }

            return Parse(text);
        }
    }

    /// <summary>A transcript from the API's verbose answer: the text, the language, the duration and the timed segments.</summary>
    public static Transcript Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var segments = root.TryGetProperty("segments", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(segment => new TranscriptSegment(Seconds(segment, "start"), Seconds(segment, "end"), segment.TryGetProperty("text", out var said) ? said.GetString() ?? string.Empty : string.Empty)).ToList()
                : null;
            return new Transcript(
                root.TryGetProperty("text", out var text) ? text.GetString() ?? string.Empty : string.Empty,
                root.TryGetProperty("language", out var language) && language.ValueKind == JsonValueKind.String ? language.GetString() : null,
                root.TryGetProperty("duration", out var duration) && duration.ValueKind == JsonValueKind.Number ? TimeSpan.FromSeconds(duration.GetDouble()) : null,
                segments);
        }
        catch (JsonException exception)
        {
            throw new PermanentPortException("The transcription service's answer could not be read.", exception);
        }
    }

    private static TimeSpan Seconds(JsonElement segment, string name) =>
        segment.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? TimeSpan.FromSeconds(value.GetDouble()) : TimeSpan.Zero;

    private static string Extension(string? mediaType) => mediaType switch
    {
        "audio/wav" => ".wav",
        "audio/mpeg" => ".mp3",
        "audio/aac" => ".aac",
        "audio/flac" => ".flac",
        "audio/ogg" => ".ogg",
        "audio/mp4" => ".m4a",
        _ => ".bin",
    };
}
