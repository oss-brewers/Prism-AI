using System.Net;
using System.Net.Sockets;

namespace Prism.Studio.Infrastructure.Http;

/// <summary>The limits of the outbound calls of tools and nodes (STU-SEC-3): the hosts allowed on private networks, the time a call may take, the
/// redirects it may follow and the most bytes of an answer it reads.</summary>
public sealed class OutboundHttpOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Studio:Http:Outbound";

    /// <summary>True to let calls reach private, loopback and link-local addresses; for a closed deployment only.</summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Hosts that may be reached although they resolve to a private address.</summary>
    public IList<string> AllowedHosts { get; } = [];

    /// <summary>How long a call may take, its redirects included.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The most redirects a call follows.</summary>
    public int MaxRedirects { get; set; } = 5;

    /// <summary>The most bytes of an answer read.</summary>
    public long MaxResponseBytes { get; set; } = 10 * 1024 * 1024;
}

/// <summary>A connection the outbound guard refused: the host resolves only to addresses a tool may not reach.</summary>
public sealed class OutboundBlockedException(string host, string message) : HttpRequestException(message)
{
    /// <summary>The host.</summary>
    public string Host { get; } = host;
}

/// <summary>The outbound guard: every connection, those of redirects included, is made to an address resolved at connection time and refused when it
/// is private, loopback, link-local or a cloud metadata address, unless the host is allowed.</summary>
public sealed class OutboundGuard(OutboundHttpOptions options, Func<string, CancellationToken, ValueTask<IPAddress[]>>? resolve = null)
{
    private readonly Func<string, CancellationToken, ValueTask<IPAddress[]>> _resolve = resolve ?? (async (host, ct) => await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false));

    /// <summary>True for an address a tool may not reach unless its host is allowed.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.None))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return bytes[0] switch
            {
                0 or 10 or 127 => true,
                100 => bytes[1] is >= 64 and <= 127,
                169 => bytes[1] == 254,
                172 => bytes[1] is >= 16 and <= 31,
                192 => bytes[1] == 168 || (bytes[1] == 0 && bytes[2] is 0 or 2),
                198 => bytes[1] is 18 or 19,
                >= 224 => true,
                _ => false,
            };
        }

        // An IPv6 address that carries an IPv4 one is judged by it: the deprecated IPv4-compatible form and the NAT64 prefixes.
        var v6 = address.GetAddressBytes();
        if (v6.AsSpan(0, 12).IndexOfAnyExcept((byte)0) < 0 || (v6[0] == 0x00 && v6[1] == 0x64 && v6[2] == 0xFF && v6[3] == 0x9B && (v6.AsSpan(4, 8).IndexOfAnyExcept((byte)0) < 0 || (v6[4] == 0x00 && v6[5] == 0x01))))
        {
            return IsPrivate(new IPAddress(v6.AsSpan(12, 4)));
        }

        // The discard-only prefix (100::/64) reaches nothing on purpose.
        return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal || address.IsIPv6Multicast
            || (v6[0] == 0x01 && v6.AsSpan(1, 7).IndexOfAnyExcept((byte)0) < 0);
    }

    /// <summary>Whether the guard lets a host be reached at an address.</summary>
    public bool Allows(string host, IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(host);
        return !IsPrivate(address) || options.AllowPrivateNetworks || options.AllowedHosts.Any(allowed => string.Equals(allowed, host, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The addresses of a host the guard allows, in the order they resolved; refuses when none is.</summary>
    /// <exception cref="OutboundBlockedException">Every address of the host is refused.</exception>
    public async ValueTask<IReadOnlyList<IPAddress>> CheckAsync(string host, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await _resolve(host, ct).ConfigureAwait(false);
        var allowed = addresses.Where(address => Allows(host, address)).ToList();
        return allowed.Count > 0
            ? allowed
            : throw new OutboundBlockedException(host, $"{host} resolves to a private address, which a tool may not reach. Add it to {OutboundHttpOptions.Section}:AllowedHosts to allow it.");
    }

    /// <summary>Resolves the host once and connects to an address it allows, so that the connection is made to an address that was checked.</summary>
    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        SocketException? last = null;
        foreach (var address in (await CheckAsync(context.DnsEndPoint.Host, cancellationToken).ConfigureAwait(false)).Select(a => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            var connected = false;
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken).ConfigureAwait(false);
                connected = true;
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException failure)
            {
                last = failure;
            }
            finally
            {
                if (!connected)
                {
                    socket.Dispose();
                }
            }
        }

        throw last!;
    }
}

/// <summary>Makes the HTTP clients of tools and nodes: one guarded handler shared by every client, its connections checked by the outbound guard and
/// its redirects followed within the limit, each hop's connection checked again. A tool never makes its own client.</summary>
public sealed class GuardedHttpClientFactory : IDisposable
{
    private readonly SocketsHttpHandler _handler;

    /// <summary>Creates the factory.</summary>
    public GuardedHttpClientFactory(OutboundHttpOptions options, Func<string, CancellationToken, ValueTask<IPAddress[]>>? resolve = null)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        var guard = new OutboundGuard(options, resolve);
        _handler = new SocketsHttpHandler
        {
            ConnectCallback = guard.ConnectAsync,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AllowAutoRedirect = options.MaxRedirects > 0,
            MaxAutomaticRedirections = Math.Max(1, options.MaxRedirects),
            AutomaticDecompression = DecompressionMethods.All,
        };
    }

    /// <summary>The limits the clients apply.</summary>
    public OutboundHttpOptions Options { get; }

    /// <summary>A client, which may be disposed when done; the handler stays.</summary>
    public HttpClient CreateClient() => new(_handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    /// <inheritdoc />
    public void Dispose() => _handler.Dispose();
}

/// <summary>Reads answers within a limit.</summary>
public static class CappedContent
{
    /// <summary>The body of an answer as text, at most <paramref name="maxBytes"/> of it, and whether it was cut.</summary>
    public static async Task<(string Text, bool Truncated)> ReadAsStringAsync(HttpResponseMessage response, long maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var buffer = new byte[maxBytes + 1];
            var read = 0;
            while (read < buffer.Length)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(read), cancellationToken).ConfigureAwait(false);
                if (count == 0)
                {
                    break;
                }

                read += count;
            }

            var encoding = response.Content.Headers.ContentType?.CharSet is { Length: > 0 } charset && TryEncoding(charset) is { } named ? named : System.Text.Encoding.UTF8;
            return (encoding.GetString(buffer, 0, (int)Math.Min(read, maxBytes)), read > maxBytes);
        }
    }

    private static System.Text.Encoding? TryEncoding(string name)
    {
        try
        {
            return System.Text.Encoding.GetEncoding(name.Trim('"'));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
