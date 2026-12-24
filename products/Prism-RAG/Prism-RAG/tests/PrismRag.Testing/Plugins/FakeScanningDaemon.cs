using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PrismRag.Testing.Plugins;

/// <summary>How a <see cref="FakeScanningDaemon"/> behaves.</summary>
public enum FakeScanningDaemonMode
{
    /// <summary>It answers as a daemon does: <c>PONG</c>, <c>stream: OK</c> or <c>stream: &lt;name&gt; FOUND</c>.</summary>
    Normal,

    /// <summary>It accepts connections and never answers, as a daemon that hangs.</summary>
    Silent,

    /// <summary>It answers every scan with an error, as a daemon whose database failed to load.</summary>
    Failing,
}

/// <summary>
/// A scanning daemon of the tests' own that speaks the clamd protocol on a loopback port (WP-9.10): <c>zPING</c>,
/// <c>zINSTREAM</c> with its chunks, and one reply ended by a zero byte. It flags content that holds
/// <see cref="Marker"/>, as <see cref="Signature"/>, and nothing else; it runs no scanning engine. Stop it with
/// <see cref="DisposeAsync"/>, after which connections to its port are refused.
/// </summary>
public sealed class FakeScanningDaemon : IAsyncDisposable
{
    /// <summary>The text whose presence makes the daemon flag the content.</summary>
    public const string Marker = "PRISMRAG-SCANNER-TEST-MARKER";

    /// <summary>The name of what the daemon reports finding.</summary>
    public const string Signature = "PrismRag.Test.Marker";

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _accepting;
    private readonly byte[] _marker = Encoding.ASCII.GetBytes(Marker);
    private int _scans;

    /// <summary>Starts the daemon on a free loopback port.</summary>
    /// <param name="maxStreamBytes">The most bytes it takes in one stream, as the daemon's <c>StreamMaxLength</c>.</param>
    public FakeScanningDaemon(long maxStreamBytes = 25L * 1024 * 1024)
    {
        MaxStreamBytes = maxStreamBytes;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = AcceptAsync(_stopping.Token);
    }

    /// <summary>The port it listens on.</summary>
    public int Port { get; }

    /// <summary>The most bytes it takes in one stream.</summary>
    public long MaxStreamBytes { get; }

    /// <summary>How it behaves; it may be changed while it runs.</summary>
    public FakeScanningDaemonMode Mode { get; set; } = FakeScanningDaemonMode.Normal;

    /// <summary>The streams it has scanned to their end.</summary>
    public int Scans => Volatile.Read(ref _scans);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        try
        {
            await _accepting.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        _listener.Dispose();
        _stopping.Dispose();
    }

    private async Task AcceptAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _listener.AcceptSocketAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            _ = ServeAsync(client, cancellationToken);
        }
    }

    private async Task ServeAsync(Socket client, CancellationToken cancellationToken)
    {
        using (client)
        {
            await using var stream = new NetworkStream(client, ownsSocket: false);
            try
            {
                var command = await ReadCommandAsync(stream, cancellationToken).ConfigureAwait(false);
                if (Mode == FakeScanningDaemonMode.Silent)
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                    return;
                }

                switch (command)
                {
                    case "zPING":
                        await ReplyAsync(stream, "PONG", cancellationToken).ConfigureAwait(false);
                        break;
                    case "zINSTREAM":
                        await ReplyAsync(stream, await ScanAsync(stream, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
                        break;
                    default:
                        await ReplyAsync(stream, "UNKNOWN COMMAND", cancellationToken).ConfigureAwait(false);
                        break;
                }
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or SocketException)
            {
                // The client went away, or the daemon is stopping.
            }
        }
    }

    private async Task<string> ScanAsync(Stream stream, CancellationToken cancellationToken)
    {
        var length = new byte[4];
        var content = new MemoryStream();
        while (true)
        {
            await stream.ReadExactlyAsync(length, cancellationToken).ConfigureAwait(false);
            var size = BinaryPrimitives.ReadUInt32BigEndian(length);
            if (size == 0)
            {
                break;
            }

            if (content.Length + size > MaxStreamBytes)
            {
                return "INSTREAM size limit exceeded. ERROR";
            }

            var chunk = new byte[size];
            await stream.ReadExactlyAsync(chunk, cancellationToken).ConfigureAwait(false);
            content.Write(chunk);
        }

        Interlocked.Increment(ref _scans);
        if (Mode == FakeScanningDaemonMode.Failing)
        {
            return "Can't open file or directory ERROR";
        }

        return content.ToArray().AsSpan().IndexOf(_marker) >= 0 ? $"stream: {Signature} FOUND" : "stream: OK";
    }

    private static async Task<string> ReadCommandAsync(Stream stream, CancellationToken cancellationToken)
    {
        var command = new StringBuilder();
        var one = new byte[1];
        while (command.Length < 64 && await stream.ReadAsync(one, cancellationToken).ConfigureAwait(false) == 1 && one[0] is not (0 or (byte)'\n'))
        {
            command.Append((char)one[0]);
        }

        return command.ToString();
    }

    private static Task ReplyAsync(Stream stream, string reply, CancellationToken cancellationToken) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes(reply + "\0"), cancellationToken).AsTask();
}
