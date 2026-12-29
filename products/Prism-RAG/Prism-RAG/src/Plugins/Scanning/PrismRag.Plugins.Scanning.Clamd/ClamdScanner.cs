using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Security;
using PrismRag.Plugins.Scanning.Clamd;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ClamdPlugin))]

namespace PrismRag.Plugins.Scanning.Clamd;

/// <summary>
/// The settings of <c>scanning.clamd</c>, read from <c>Prism:Rag:Plugins:Catalogue:scanning.clamd</c>: where the scanning
/// daemon listens, and how much of a file it is sent.
/// </summary>
public sealed class ClamdOptions
{
    /// <summary>The daemon's host name or address, for TCP; ignored when <see cref="UnixSocket"/> is set.</summary>
    public string Host { get; set; } = "localhost";

    /// <summary>The daemon's TCP port.</summary>
    public int Port { get; set; } = 3310;

    /// <summary>The path of the daemon's Unix socket, when it is reached by one instead of TCP.</summary>
    public string? UnixSocket { get; set; }

    /// <summary>How long connecting may take.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The most bytes of one file the daemon is sent: its <c>StreamMaxLength</c>, 25 MiB by default, to be set together. A
    /// larger file is not scanned, which counts as a failure of the scanner and follows the deployment's failure mode.
    /// </summary>
    public long MaxStreamBytes { get; set; } = 25L * 1024 * 1024;

    /// <summary>The size of each chunk of the stream.</summary>
    public int ChunkBytes { get; set; } = 64 * 1024;
}

/// <summary>The content scanner over a clamd-protocol daemon (FR-FILE-008).</summary>
public sealed class ClamdPlugin() : PrismRagPluginBase(PluginId, "Content scanning over the clamd protocol", PortId.ContentScanner)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "scanning.clamd";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(ClamdOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddSingleton<IContentScanner, ClamdScanner>();
    }
}

/// <summary>The daemon answered something the protocol does not allow, or reported an error.</summary>
public sealed class ClamdException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ClamdException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public ClamdException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public ClamdException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Scans content with a daemon that speaks the clamd protocol: <c>zINSTREAM</c>, the content in chunks each led by its
/// length as four bytes in network order, a chunk of length zero to end, then one reply ended by a zero byte:
/// <c>stream: OK</c>, <c>stream: &lt;name&gt; FOUND</c>, or an error. One connection per scan.
/// </summary>
/// <param name="options">Where the daemon listens.</param>
public sealed class ClamdScanner(ClamdOptions options) : IContentScanner
{
    /// <summary>The name the verdicts give as their scanner.</summary>
    public const string Name = "clamd";

    private const int MaximumReply = 4096;

    /// <inheritdoc />
    public async Task<ScanVerdict> ScanAsync(Stream content, ScanContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(context);
        using var socket = await ConnectAsync(cancellationToken).ConfigureAwait(false);
        await using var stream = new NetworkStream(socket, ownsSocket: false);
        await stream.WriteAsync("zINSTREAM\0"u8.ToArray(), cancellationToken).ConfigureAwait(false);
        var buffer = new byte[4 + Math.Max(1024, options.ChunkBytes)];
        long sent = 0;
        int read;
        while ((read = await content.ReadAsync(buffer.AsMemory(4, buffer.Length - 4), cancellationToken).ConfigureAwait(false)) > 0)
        {
            sent += read;
            if (sent > options.MaxStreamBytes)
            {
                throw new ClamdException($"{context.FileName} is larger than the {options.MaxStreamBytes} bytes the daemon is sent; raise MaxStreamBytes with the daemon's StreamMaxLength to scan it.");
            }

            BinaryPrimitives.WriteUInt32BigEndian(buffer, (uint)read);
            if (!await TrySendAsync(stream, buffer.AsMemory(0, 4 + read), cancellationToken).ConfigureAwait(false))
            {
                // The daemon closes the connection when the stream passes its own limit; its reply says so, if it arrives.
                return Verdict(await ReadReplyAsync(stream, cancellationToken).ConfigureAwait(false));
            }
        }

        await TrySendAsync(stream, new byte[4], cancellationToken).ConfigureAwait(false);
        return Verdict(await ReadReplyAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Asks the daemon whether it is there: <c>zPING</c>, answered <c>PONG</c>.</summary>
    public async Task<bool> PingAsync(CancellationToken cancellationToken)
    {
        using var socket = await ConnectAsync(cancellationToken).ConfigureAwait(false);
        await using var stream = new NetworkStream(socket, ownsSocket: false);
        await stream.WriteAsync("zPING\0"u8.ToArray(), cancellationToken).ConfigureAwait(false);
        return await ReadReplyAsync(stream, cancellationToken).ConfigureAwait(false) == "PONG";
    }

    /// <summary>The verdict of a reply of the daemon.</summary>
    /// <exception cref="ClamdException">The reply is an error or not one the protocol allows.</exception>
    public static ScanVerdict Verdict(string reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var answer = reply.StartsWith("stream:", StringComparison.Ordinal) ? reply["stream:".Length..].Trim() : reply.Trim();
        if (answer == "OK")
        {
            return ScanVerdict.Clean with { Scanner = Name };
        }

        if (answer.EndsWith(" FOUND", StringComparison.Ordinal) && answer.Length > " FOUND".Length)
        {
            return ScanVerdict.Infected(answer[..^" FOUND".Length].Trim(), Name);
        }

        throw new ClamdException(answer.EndsWith("ERROR", StringComparison.Ordinal)
            ? $"The scanning daemon reported an error: {answer}"
            : $"The scanning daemon answered something the protocol does not allow: {answer}");
    }

    private async Task<Socket> ConnectAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.ConnectTimeout);
        Socket socket;
        EndPoint endpoint;
        if (!string.IsNullOrWhiteSpace(options.UnixSocket))
        {
            socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            endpoint = new UnixDomainSocketEndPoint(options.UnixSocket);
        }
        else
        {
            socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            endpoint = new DnsEndPoint(options.Host, options.Port);
        }

        try
        {
            await socket.ConnectAsync(endpoint, timeout.Token).ConfigureAwait(false);
            return socket;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            socket.Dispose();
            throw new ClamdException($"The scanning daemon at {endpoint} did not accept a connection within {options.ConnectTimeout}.", exception);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<bool> TrySendAsync(Stream stream, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        try
        {
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    // The reply, up to its terminating zero byte or the end of the connection.
    private static async Task<string> ReadReplyAsync(Stream stream, CancellationToken cancellationToken)
    {
        var reply = new List<byte>();
        var one = new byte[256];
        while (reply.Count < MaximumReply)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(one, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException exception) when (reply.Count == 0)
            {
                throw new ClamdException("The scanning daemon closed the connection without an answer, as it does when a stream passes its StreamMaxLength.", exception);
            }

            if (read == 0)
            {
                break;
            }

            var end = Array.IndexOf(one, (byte)0, 0, read);
            reply.AddRange(one.AsSpan(0, end < 0 ? read : end));
            if (end >= 0)
            {
                break;
            }
        }

        return reply.Count == 0 ? throw new ClamdException("The scanning daemon closed the connection without an answer.") : Encoding.UTF8.GetString([.. reply]).Trim('\n', ' ');
    }
}
