using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Prism.Agents.Conformance.Net;

/// <summary>An HTTP server on a loopback port, IPv4 and IPv6, that answers every request with what a function of the request's path gives, and
/// counts the connections it accepted, so that a case can show a connection was never made.</summary>
internal sealed class LoopbackHttpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.IPv6Any, 0);
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _serving;
    private int _accepted;

    public LoopbackHttpServer(Func<string, string> answer)
    {
        _listener.Server.DualMode = true;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _serving = ServeAsync(answer);
    }

    /// <summary>The port.</summary>
    public int Port { get; }

    /// <summary>The connections accepted.</summary>
    public int Accepted => Volatile.Read(ref _accepted);

    /// <summary>A 200 answer with a body.</summary>
    public static string Ok(string body) => $"HTTP/1.1 200 OK\r\nContent-Length: {Encoding.ASCII.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";

    /// <summary>A redirect answer.</summary>
    public static string Redirect(string location) => $"HTTP/1.1 302 Found\r\nLocation: {location}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _listener.Stop();
        try
        {
            await _serving;
        }
        catch (OperationCanceledException)
        {
        }

        _listener.Dispose();
        _stopping.Dispose();
    }

    private async Task ServeAsync(Func<string, string> answer)
    {
        while (!_stopping.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _listener.AcceptSocketAsync(_stopping.Token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            using (client)
            {
                Interlocked.Increment(ref _accepted);
                try
                {
                    var buffer = new byte[8192];
                    var read = await client.ReceiveAsync(buffer, _stopping.Token);
                    var request = Encoding.ASCII.GetString(buffer, 0, read);
                    var path = request.Split(' ') is { Length: > 1 } parts ? parts[1] : "/";
                    await client.SendAsync(Encoding.ASCII.GetBytes(answer(path)), _stopping.Token);
                    client.Shutdown(SocketShutdown.Both);
                }
                catch (Exception exception) when (exception is OperationCanceledException or SocketException)
                {
                }
            }
        }
    }
}
