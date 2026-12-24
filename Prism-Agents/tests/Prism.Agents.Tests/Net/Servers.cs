using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Prism.Agents.Tests.Net;

/// <summary>A loopback server that answers each connection with one status, and counts the connections (Prism-RAG's <c>OneShotServer</c>).</summary>
internal sealed class OneShotServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private int _accepted;

    public OneShotServer(HttpStatusCode status, string? location = null, string body = "")
    {
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    using var connection = await _listener.AcceptTcpClientAsync(_stop.Token);
                    Interlocked.Increment(ref _accepted);
                    var stream = connection.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync(_stop.Token)))
                    {
                    }

                    var head = $"HTTP/1.1 {(int)status} Scripted\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n{(location is null ? string.Empty : $"Location: {location}\r\n")}\r\n";
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(head + body), _stop.Token);
                }
                catch (Exception exception) when (exception is OperationCanceledException or SocketException or IOException or ObjectDisposedException)
                {
                    return;
                }
            }
        });
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public int Accepted => Volatile.Read(ref _accepted);

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        _listener.Dispose();
        _stop.Dispose();
    }
}

/// <summary>An inner handler that answers each request with the next scripted response and keeps what it was sent.</summary>
internal sealed class ScriptedHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] answers) : HttpMessageHandler
{
    private int _next;

    public List<(HttpMethod Method, Uri Uri, string? Authorization, string? Content)> Sent { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var content = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Sent.Add((request.Method, request.RequestUri!, request.Headers.Authorization?.ToString(), content));
        var answer = answers[Math.Min(_next++, answers.Length - 1)](request);
        answer.RequestMessage = request;
        return answer;
    }

    public static Func<HttpRequestMessage, HttpResponseMessage> Redirect(HttpStatusCode status, string location) =>
        _ => new HttpResponseMessage(status) { Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) } };

    public static Func<HttpRequestMessage, HttpResponseMessage> Ok(string body = "ok") => _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
}
