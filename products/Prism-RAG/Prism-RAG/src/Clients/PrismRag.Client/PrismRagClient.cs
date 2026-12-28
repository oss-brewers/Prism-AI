using System.Runtime.CompilerServices;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Abstractions.Serialization;
using Microsoft.Kiota.Bundle;
using Microsoft.Kiota.Http.HttpClientLibrary;
using Microsoft.Kiota.Http.HttpClientLibrary.Middleware.Options;
using PrismRag.Client.Generated;
using PrismRag.Client.Generated.Rag.V1;
using PrismRag.Client.Generated.Models;

namespace PrismRag.Client;

/// <summary>
/// A client of one deployment: the generated API (<see cref="Api"/>) and the event streams, over one
/// <see cref="HttpClient"/> that carries the credential, the workspace and the retry policy.
/// </summary>
public sealed class PrismRagClient : IDisposable
{
    /// <summary>The header that names the workspace a request acts in.</summary>
    public const string WorkspaceHeader = "X-Workspace-Id";

    private readonly HttpClient _http;
    private readonly DefaultRequestAdapter _adapter;
    private readonly PrismRagClientOptions _options;

    private PrismRagClient(HttpClient http, DefaultRequestAdapter adapter, PrismRagClientOptions options)
    {
        _http = http;
        _adapter = adapter;
        _options = options;
        Api = new PrismRagApiClient(adapter);
        Datasets = new DatasetOperations(this);
        Documents = new DocumentOperations(this);
    }

    /// <summary>The workspace the following requests act in, such as one switched to after signing in; the personal one when null.</summary>
    public string? Workspace
    {
        get => _options.Workspace;
        set => _options.Workspace = value;
    }

    /// <summary>The generated API from its root. A failure surfaces as a <c>Problem</c>, with the stable code of the error.</summary>
    public PrismRagApiClient Api { get; }

    /// <summary>Version 1 of the management API, such as <c>V1.Me.GetAsync()</c>.</summary>
    public V1RequestBuilder V1 => Api.Rag.V1;

    /// <summary>Datasets beyond the generated API: <see cref="DatasetOperations.UploadAsync(string, Stream, string, UploadOptions?, CancellationToken)"/>, a file sent in parts that resumes after a failed part.</summary>
    public DatasetOperations Datasets { get; }

    /// <summary>Documents beyond the generated API: <see cref="DocumentOperations.WaitForIngestionAsync"/>.</summary>
    public DocumentOperations Documents { get; }


    /// <summary>The HTTP client underneath, with the same credential, workspace and retries, for what the generated API does not cover.</summary>
    public HttpClient Http => _http;

    /// <summary>Creates a client of the deployment the options name.</summary>
    /// <param name="options">The address, the credential and the workspace.</param>
    /// <returns>The client; dispose of it when done.</returns>
    public static PrismRagClient Create(PrismRagClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var http = CreateHttpClient(options);
        var adapter = new DefaultRequestAdapter(new AnonymousAuthenticationProvider(), httpClient: http)
        {
            BaseUrl = options.BaseAddress.GetLeftPart(UriPartial.Authority) + options.BaseAddress.AbsolutePath.TrimEnd('/'),
        };
        return new PrismRagClient(http, adapter, options);
    }

    /// <summary>
    /// Creates the HTTP client a <see cref="PrismRagClient"/> uses: retries and redirects, then the credential and the
    /// workspace, then the transport.
    /// </summary>
    /// <param name="options">The address, the credential and the workspace.</param>
    /// <returns>A client whose base address is the deployment's.</returns>
    public static HttpClient CreateHttpClient(PrismRagClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxRetries);
        var transport = options.Transport ?? new SocketsHttpHandler { UseCookies = false };
        var handlers = KiotaClientFactory.CreateDefaultHandlers([new RetryHandlerOption { MaxRetry = options.MaxRetries }]);
        handlers.Add(new CredentialHandler(options));

        var http = new HttpClient(KiotaClientFactory.ChainHandlersCollectionAndGetFirstLink(transport, [.. handlers])!)
        {
            BaseAddress = options.BaseAddress,
        };
        if (options.Timeout is { } timeout)
        {
            http.Timeout = timeout;
        }

        return http;
    }

    /// <summary>
    /// Reads the server-sent events of a stream, such as the progress of an operation, and reconnects with
    /// <c>Last-Event-ID</c> when the connection drops, so that only later events arrive.
    /// </summary>
    /// <param name="path">The stream's address, relative to the deployment.</param>
    /// <param name="lastEventId">The id of the last event already seen, to resume after it.</param>
    /// <param name="cancellationToken">Stops reading.</param>
    /// <returns>The events, until the server ends the stream.</returns>
    public IAsyncEnumerable<ServerEvent> StreamEventsAsync(string path, string? lastEventId = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return _http.StreamEventsAsync(new Uri(path.TrimStart('/'), UriKind.Relative), new ServerEventStreamOptions { LastEventId = lastEventId }, cancellationToken);
    }

    /// <summary>
    /// Sends a request whose answer is an event stream, such as a test prompt to a model, and reads its events. An answer
    /// is not resumed when its connection drops: ask for it again. A failure before the stream begins is thrown as the
    /// <see cref="Problem"/> the API answered with.
    /// </summary>
    /// <param name="path">The address, relative to the deployment, such as <c>/rag/v1/models/chat</c>.</param>
    /// <param name="body">The request, a model of the generated client.</param>
    /// <param name="cancellationToken">Stops the request and the reading.</param>
    /// <returns>The events, until the server ends the stream.</returns>
    public async IAsyncEnumerable<ServerEvent> PostEventsAsync<TBody>(string path, TBody body, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        where TBody : IParsable
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(body);
        var json = await KiotaJsonSerializer.SerializeAsStringAsync(body, serializeOnlyChangedValues: false, cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path.TrimStart('/'), UriKind.Relative))
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("text/event-stream");

        // The deployment retries its own provider; an answer that costs tokens is not asked for twice from here.
        request.Options.Set(new HttpRequestOptionsKey<IRequestOption>(typeof(RetryHandlerOption).FullName!), new RetryHandlerOption { MaxRetry = 0 });
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var problem = text.Length > 0 && response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true
                ? await KiotaJsonSerializer.DeserializeAsync(text, Problem.CreateFromDiscriminatorValue, cancellationToken).ConfigureAwait(false)
                : null;
            problem ??= new Problem { Title = $"The request failed with {(int)response.StatusCode}." };
            problem.ResponseStatusCode = (int)response.StatusCode;
            throw problem;
        }

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            await foreach (var item in new ServerSentEventReader(stream).ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return item;
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _adapter.Dispose();
        _http.Dispose();
    }

    /// <summary>Adds the credential (an API key or an access token) and the workspace to every request.</summary>
    private sealed class CredentialHandler(PrismRagClientOptions options) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (options.ApiKey is { } key && request.Headers.Authorization is null)
            {
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
            }

            if (options.Workspace is { Length: > 0 } workspace && !request.Headers.Contains(WorkspaceHeader))
            {
                request.Headers.Add(WorkspaceHeader, workspace);
            }

            return base.SendAsync(request, cancellationToken);
        }
    }
}

/// <summary>Where an event stream resumes and how often it reconnects.</summary>
public sealed class ServerEventStreamOptions
{
    /// <summary>The id of the last event already seen; the stream resumes after it.</summary>
    public string? LastEventId { get; init; }

    /// <summary>How many times a dropped connection is reopened before the failure surfaces.</summary>
    public int Retries { get; init; } = 3;

    /// <summary>The wait before reopening, unless the server asks for another with <c>retry:</c>.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>Reads event streams over an <see cref="HttpClient"/>.</summary>
public static class StreamExtensions
{
    /// <summary>
    /// Reads the server-sent events at an address, reconnecting with <c>Last-Event-ID</c> when the connection drops.
    /// A stream the server ends is not reopened.
    /// </summary>
    /// <param name="client">The client to read with.</param>
    /// <param name="requestUri">The stream's address.</param>
    /// <param name="options">Where to resume and how often to reconnect.</param>
    /// <param name="cancellationToken">Stops reading.</param>
    /// <returns>The events, until the server ends the stream.</returns>
    public static async IAsyncEnumerable<ServerEvent> StreamEventsAsync(this HttpClient client, Uri requestUri, ServerEventStreamOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(requestUri);
        options ??= new ServerEventStreamOptions();
        var lastEventId = options.LastEventId;
        var retries = options.Retries;
        var delay = options.RetryDelay;
        while (true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            request.Headers.Accept.ParseAdd("text/event-stream");
            if (lastEventId is not null)
            {
                request.Headers.Add("Last-Event-ID", lastEventId);
            }

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"The event stream answered {(int)response.StatusCode}.", null, response.StatusCode);
            }

            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                var reader = new ServerSentEventReader(stream);
                var dropped = false;
                var events = reader.ReadAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
                await using (events.ConfigureAwait(false))
                {
                    while (true)
                    {
                        ServerEvent current;
                        try
                        {
                            if (!await events.MoveNextAsync().ConfigureAwait(false))
                            {
                                break;
                            }

                            current = events.Current;
                        }
                        catch (Exception exception) when (exception is IOException or HttpRequestException && !cancellationToken.IsCancellationRequested && retries > 0)
                        {
                            dropped = true;
                            break;
                        }

                        lastEventId = current.Id ?? lastEventId;
                        yield return current;
                    }
                }

                if (!dropped)
                {
                    yield break;
                }

                lastEventId = reader.LastEventId ?? lastEventId;
                delay = reader.ReconnectionInterval ?? delay;
            }

            retries--;
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }
}
