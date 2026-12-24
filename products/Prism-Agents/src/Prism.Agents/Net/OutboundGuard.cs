using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using Prism.Agents.Security;

namespace Prism.Agents.Net;

/// <summary>The outbound guard (design 06, section 8; SEC-11), extracted from Prism-RAG's <c>SsrfGuard</c>: it checks an address's scheme and
/// credentials, resolves the host once inside <see cref="SocketsHttpHandler.ConnectCallback"/>, keeps the addresses the suite's rule
/// (<see cref="PublicAddress"/>) or the allow-list permits, and opens the socket itself to one of them, so that no second resolution can change
/// the address that was checked. A redirect is a new connection, checked again. A refusal is an <see cref="OutboundBlockedException"/>.</summary>
/// <param name="options">The limits.</param>
/// <param name="resolve">Resolves a host name; the system's resolver when null. A seam for <c>TCK-GUARD</c>'s fixture.</param>
/// <param name="allowedHosts">The hosts allowed although not public, for the purpose of the clients over this guard
/// (<see cref="OutboundHttpOptions.AllowedHostsFor"/>); <see cref="OutboundHttpOptions.AllowedHosts"/> when null.</param>
/// <param name="plainHttpHosts">The hosts these clients may reach over plain http although TLS is required: a connection's own opt-in
/// (<see cref="OutboundClientOptions.PlainHttpHosts"/>).</param>
internal sealed class OutboundGuard(OutboundHttpOptions options, Func<string, CancellationToken, ValueTask<IPAddress[]>>? resolve = null, IEnumerable<string>? allowedHosts = null,
    IEnumerable<string>? plainHttpHosts = null)
{
    private readonly Func<string, CancellationToken, ValueTask<IPAddress[]>> _resolve = resolve ?? (async (host, ct) => await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false));
    private readonly HashSet<string> _allowedHosts = Hosts(allowedHosts ?? options.AllowedHosts);
    private readonly HashSet<string> _plainHttpHosts = Hosts(plainHttpHosts ?? []);

    /// <summary>The limits.</summary>
    public OutboundHttpOptions Options { get; } = options;

    /// <summary>Refuses an address whose scheme, TLS or credentials the guard does not accept; the host's addresses are checked at connection.</summary>
    /// <param name="address">The address of a request or of a redirect's target.</param>
    public void CheckUri(Uri? address)
    {
        if (address is null || !address.IsAbsoluteUri)
        {
            throw new OutboundBlockedException(OutboundBlockReason.NotAbsolute, string.Empty, "The outbound guard refused an address that is not absolute.");
        }

        var host = address.IdnHost;
        if (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp)
        {
            throw new OutboundBlockedException(OutboundBlockReason.Scheme, host, $"The outbound guard refused the scheme '{address.Scheme}' for {host}: only http and https are allowed.");
        }

        if (Options.RequireTls && address.Scheme != Uri.UriSchemeHttps && !_plainHttpHosts.Contains(host.TrimEnd('.')))
        {
            throw new OutboundBlockedException(OutboundBlockReason.TlsRequired, host,
                $"The outbound guard refused plain http to {host}: TLS is required ({OutboundHttpOptions.Section}:RequireTls), and the connection allows no plain http to it.");
        }

        if (address.UserInfo.Length > 0)
        {
            throw new OutboundBlockedException(OutboundBlockReason.Credentials, host, $"The outbound guard refused an address of {host} that carries a user name or a password.");
        }
    }

    /// <summary>Whether a host may be reached at an address: a public address, or any address of an allowed host or where private networks are allowed.</summary>
    /// <param name="host">The host as the request names it.</param>
    /// <param name="address">One address it resolved to.</param>
    /// <returns>Whether the address may be connected to.</returns>
    public bool Allows(string host, IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(address);
        return PublicAddress.IsPublic(address) || Options.AllowPrivateNetworks || IsAllowedHost(host);
    }

    /// <summary>Whether a host is on the allow-list.</summary>
    /// <param name="host">The host.</param>
    /// <returns>Whether it is listed.</returns>
    public bool IsAllowedHost(string host) => _allowedHosts.Contains(host.TrimEnd('.'));

    private static HashSet<string> Hosts(IEnumerable<string> names) =>
        new(names.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim().TrimEnd('.')), StringComparer.OrdinalIgnoreCase);

    /// <summary>The handler under the guard: every connection through <see cref="ConnectAsync"/>, no proxy (a proxy would resolve the name
    /// itself), no automatic redirect (each is checked by <see cref="OutboundRequestHandler"/>), TLS 1.2 or later with the system's certificate
    /// validation, which no setting turns off, and no cookies.</summary>
    /// <returns>The handler.</returns>
    public SocketsHttpHandler CreateHandler()
    {
#pragma warning disable RS0030 // The outbound guard is the one place a handler is made (design 06, section 8).
        return new SocketsHttpHandler
        {
            ConnectCallback = ConnectAsync,
            ConnectTimeout = Options.ConnectTimeout,
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            SslOptions = new SslClientAuthenticationOptions { EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 },
        };
#pragma warning restore RS0030
    }

    /// <summary>Resolves the host once and connects to the first address the guard allows that answers, in the order they resolved; refuses the
    /// connection when none is allowed.</summary>
    /// <param name="context">The connection's endpoint.</param>
    /// <param name="cancellationToken">Cancels the connection.</param>
    /// <returns>The connected stream.</returns>
    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var host = context.DnsEndPoint.Host;
        var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await _resolve(host, cancellationToken).ConfigureAwait(false);
        var allowed = addresses.Where(address => Allows(host, address)).ToList();
        if (allowed.Count == 0)
        {
            throw new OutboundBlockedException(OutboundBlockReason.Address, host,
                $"The outbound guard refused {host}: it resolves to no public address. Add it to {OutboundHttpOptions.Section}:AllowedHostsByPurpose for the purpose that needs it, or to AllowedHosts for every purpose, to allow it.");
        }

        SocketException? last = null;

        // An IPv4 address in its IPv6 form, which only an allowed host can reach, is reached over IPv4.
        foreach (var address in allowed.Select(address => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address))
        {
#pragma warning disable RS0030 // The outbound guard opens the socket itself, to the address it checked (design 06, section 8).
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
#pragma warning restore RS0030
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
