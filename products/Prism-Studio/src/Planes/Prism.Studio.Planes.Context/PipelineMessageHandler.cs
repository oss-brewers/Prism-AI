using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace Prism.Studio.Planes.Context;

/// <summary>The in-process binding's way to Prism-RAG (L06, sections 1 and 7.2): an HTTP message handler that runs a request through an embedded request
/// pipeline, in a scope of its services, with no socket. The response is returned as soon as its headers are sent, and its body is read as the pipeline
/// writes it, so that a server-sent stream arrives event by event as it would over HTTP.</summary>
public sealed class PipelineMessageHandler(IEmbeddedContextHost host) : HttpMessageHandler
{
    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var uri = request.RequestUri ?? throw new InvalidOperationException("The request has no address.");
        var body = request.Content is null ? Stream.Null : await request.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

        var features = new FeatureCollection();
        var requestFeature = new HttpRequestFeature
        {
            Protocol = "HTTP/1.1",
            Method = request.Method.Method,
            Scheme = uri.Scheme,
            Path = Uri.UnescapeDataString(uri.AbsolutePath),
            RawTarget = uri.PathAndQuery,
            QueryString = uri.Query,
            Body = body,
        };
        requestFeature.Headers.Host = uri.Authority;
        foreach (var header in request.Headers)
        {
            requestFeature.Headers.Append(header.Key, new StringValues([.. header.Value]));
        }

        if (request.Content is not null)
        {
            foreach (var header in request.Content.Headers)
            {
                requestFeature.Headers.Append(header.Key, new StringValues([.. header.Value]));
            }
        }

        // Owned by the response's body, which cancels it when the caller lets go of the body early.
        var aborted = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var response = new ResponseFeature();
        var pipe = new Pipe();
        var bodyFeature = new PipeBodyFeature(pipe.Writer, response);
        features.Set<IHttpRequestFeature>(requestFeature);
        features.Set<IHttpResponseFeature>(response);
        features.Set<IHttpResponseBodyFeature>(bodyFeature);
        features.Set<IHttpRequestLifetimeFeature>(new HttpRequestLifetimeFeature { RequestAborted = aborted.Token });
        features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetection(request.Content is not null));

        var run = Task.Run(async () =>
        {
            var scope = host.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var context = new DefaultHttpContext(features) { RequestServices = scope.ServiceProvider };
                try
                {
                    await host.Pipeline(context).ConfigureAwait(false);
                    await bodyFeature.StartAsync(CancellationToken.None).ConfigureAwait(false);
                    await pipe.Writer.CompleteAsync().ConfigureAwait(false);
                }
#pragma warning disable CA1031 // A failure of the embedded pipeline becomes its response, as a server's would.
                catch (Exception exception)
#pragma warning restore CA1031
                {
                    if (!response.HasStarted)
                    {
                        response.StatusCode = StatusCodes.Status500InternalServerError;
                        response.Headers.Clear();
                        await bodyFeature.StartAsync(CancellationToken.None).ConfigureAwait(false);
                        await pipe.Writer.CompleteAsync().ConfigureAwait(false);
                    }
                    else
                    {
                        await pipe.Writer.CompleteAsync(exception).ConfigureAwait(false);
                    }
                }
            }
        }, CancellationToken.None);

        // The headers are sent when the pipeline starts its response, or when it ends without writing.
        await Task.WhenAny(bodyFeature.Started, run).ConfigureAwait(false);
        if (!bodyFeature.Started.IsCompleted)
        {
            await run.ConfigureAwait(false);
        }

        var message = new HttpResponseMessage((HttpStatusCode)response.StatusCode)
        {
            RequestMessage = request,
            Content = new StreamContent(new AbortingStream(pipe.Reader.AsStream(), aborted)),
        };
        foreach (var header in response.Headers)
        {
            if (!message.Headers.TryAddWithoutValidation(header.Key, (IEnumerable<string>)header.Value))
            {
                message.Content.Headers.TryAddWithoutValidation(header.Key, (IEnumerable<string>)header.Value);
            }
        }

        return message;
    }

    private sealed class BodyDetection(bool canHaveBody) : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => canHaveBody;
    }

    /// <summary>The response's status and headers, with the callbacks the pipeline registers to run when it starts.</summary>
    private sealed class ResponseFeature : IHttpResponseFeature
    {
        private readonly List<(Func<object, Task> Callback, object State)> _starting = [];
        private readonly List<(Func<object, Task> Callback, object State)> _completed = [];

        public int StatusCode { get; set; } = StatusCodes.Status200OK;

        public string? ReasonPhrase { get; set; }

        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();

        public Stream Body { get; set; } = Stream.Null;

        public bool HasStarted { get; private set; }

        public void OnStarting(Func<object, Task> callback, object state) => _starting.Add((callback, state));

        public void OnCompleted(Func<object, Task> callback, object state) => _completed.Add((callback, state));

        public async Task StartAsync()
        {
            if (HasStarted)
            {
                return;
            }

            for (var i = _starting.Count - 1; i >= 0; i--)
            {
                await _starting[i].Callback(_starting[i].State).ConfigureAwait(false);
            }

            HasStarted = true;
        }
    }

    /// <summary>The response body as a pipe that the caller reads while the pipeline writes; the first write or flush sends the headers.</summary>
    private sealed class PipeBodyFeature(PipeWriter writer, ResponseFeature response) : IHttpResponseBodyFeature
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public Stream Stream => field ??= new StartingStream(this, writer.AsStream(leaveOpen: true));

        public PipeWriter Writer => writer;

        public void DisableBuffering()
        {
        }

        public async Task StartAsync(CancellationToken cancellationToken = default)
        {
            if (!response.HasStarted)
            {
                await response.StartAsync().ConfigureAwait(false);
            }

            _started.TrySetResult();
        }

        public async Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default)
        {
            await StartAsync(cancellationToken).ConfigureAwait(false);
            var file = File.OpenRead(path);
            await using (file.ConfigureAwait(false))
            {
                file.Seek(offset, SeekOrigin.Begin);
                var remaining = count ?? (file.Length - offset);
                var buffer = new byte[81920];
                while (remaining > 0)
                {
                    var read = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    await writer.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    remaining -= read;
                }
            }
        }

        public async Task CompleteAsync()
        {
            await StartAsync().ConfigureAwait(false);
            await writer.FlushAsync().ConfigureAwait(false);
        }
    }

    /// <summary>A write stream that sends the headers before its first byte.</summary>
    private sealed class StartingStream(PipeBodyFeature feature, Stream inner) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() => FlushAsync().GetAwaiter().GetResult();

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            await feature.StartAsync(cancellationToken).ConfigureAwait(false);
            await inner.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await feature.StartAsync(cancellationToken).ConfigureAwait(false);
            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            await inner.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <summary>The response body the caller reads: disposing it before the end aborts the pipeline's request, as closing a connection would.</summary>
    private sealed class AbortingStream(Stream inner, CancellationTokenSource aborted) : Stream
    {
        private bool _disposed;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                aborted.Cancel();
                aborted.Dispose();
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

/// <summary>The headers a forwarded request and response may carry (L06, section 7.2, steps 4 and 5).</summary>
public static class ForwardedHeaders
{
    /// <summary>The request headers passed on; <c>Authorization</c> is replaced by a token for <c>prism-rag</c>, and <c>traceparent</c> is added.</summary>
    public static IReadOnlySet<string> Request { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Accept", "Content-Type", "If-Match", "If-None-Match", "Idempotency-Key", "Last-Event-ID", "Range",
    };

    /// <summary>The response headers passed back: content, caching, range and entity-tag headers.</summary>
    public static IReadOnlySet<string> Response { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Type", "Content-Length", "Content-Disposition", "Content-Encoding", "Content-Language", "Content-Range", "Accept-Ranges",
        "Cache-Control", "Expires", "Last-Modified", "ETag", "Vary", "Location",
    };

    /// <summary>The content headers of a request.</summary>
    internal static bool IsContentHeader(string name) => name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase);

    /// <summary>Adds a header to a request, to its content when it is a content header.</summary>
    internal static void Add(HttpRequestMessage request, string name, string value)
    {
        if (IsContentHeader(name))
        {
            if (request.Content is not null)
            {
                request.Content.Headers.Remove(name);
                request.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }
        else
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }
    }

    /// <summary>Every header of a response, its content's included.</summary>
    internal static IEnumerable<KeyValuePair<string, string>> All(HttpResponseMessage response)
    {
        static IEnumerable<KeyValuePair<string, string>> Of(HttpHeaders headers) =>
            headers.SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v)));

        return Of(response.Headers).Concat(Of(response.Content.Headers));
    }
}
