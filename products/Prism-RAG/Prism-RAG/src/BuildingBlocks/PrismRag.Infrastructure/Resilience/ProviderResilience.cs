using System.Net;
using System.Net.Sockets;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Infrastructure.Resilience;

/// <summary>The resilience of the model providers' HTTP clients, under <c>Prism:Rag:Models:Http</c> (design document 07, section 9).</summary>
public sealed class ProviderHttpOptions
{
    /// <summary>The section of the options.</summary>
    public const string Section = "Prism:Rag:Models:Http";

    /// <summary>How long a call may take with its retries, until the answer's headers arrive.</summary>
    public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromSeconds(180);

    /// <summary>How long one attempt may take until the answer's headers arrive.</summary>
    public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>How many times a failed attempt is tried again.</summary>
    public int MaxRetries { get; init; } = 3;

    /// <summary>The first wait before a retry; it doubles, with jitter, unless the provider says how long to wait.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The share of failed calls over <see cref="SamplingDuration"/> that opens an instance's circuit.</summary>
    public double FailureRatio { get; init; } = 0.5;

    /// <summary>The calls over <see cref="SamplingDuration"/> below which the circuit stays closed whatever fails.</summary>
    public int MinimumThroughput { get; init; } = 10;

    /// <summary>The window over which failures are counted.</summary>
    public TimeSpan SamplingDuration { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long an open circuit refuses calls before one call probes it.</summary>
    public TimeSpan BreakDuration { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The calls of one instance at once; further calls queue.</summary>
    public int MaxConcurrency { get; init; } = 32;

    /// <summary>The calls of one instance that may queue; further calls are refused at once.</summary>
    public int QueueLimit { get; init; } = 64;

    /// <summary>Whether providers may be reached at private, loopback and link-local addresses at all; off by default.</summary>
    public bool AllowPrivateNetworks { get; init; }

    /// <summary>The hosts that may be reached although they resolve to a private address, such as a model server on the same network.</summary>
    public IList<string> AllowedHosts { get; } = [];
}

/// <summary>
/// The guard against requests to private addresses (design document 07, section 9): it resolves the host itself and
/// connects to the address it checked, so that a name resolving to another address later cannot slip through. It
/// refuses loopback, private, carrier-grade, link-local (with the cloud metadata address) and unique-local addresses,
/// in their IPv4, IPv6 and IPv4-mapped forms, unless private networks are allowed or the host is on the allow-list.
/// A redirect makes a new connection, which the guard checks again.
/// </summary>
public sealed class SsrfGuard(ProviderHttpOptions options, string reaching = "a model provider", string section = ProviderHttpOptions.Section)
{
    /// <summary>The primary handler of a provider's client, with the guard on every connection.</summary>
    public SocketsHttpHandler CreatePrimaryHandler() => new() { ConnectCallback = ConnectAsync, PooledConnectionLifetime = TimeSpan.FromMinutes(5) };

    /// <summary>True for an address a provider may not be reached at unless it is allowed.</summary>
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

        // An IPv6 address that carries an IPv4 one is judged by it (WP-9.10): the deprecated IPv4-compatible form
        // (::a.b.c.d) and the NAT64 prefixes (64:ff9b::/96, 64:ff9b:1::/48), through which a gateway would reach the
        // embedded address, such as the cloud metadata address, on the network behind it.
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

    /// <summary>
    /// Resolves the host once and connects to the addresses the guard allows, in the order they resolved, so that the
    /// connection is made to an address that was checked; refuses the connection when none is allowed.
    /// </summary>
    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var host = context.DnsEndPoint.Host;
        var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        var allowed = addresses.Where(address => Allows(host, address)).ToList();
        if (allowed.Count == 0)
        {
            throw new PermanentPortException($"{host} resolves to a private address, which {reaching} may not be reached at. Add it to {section}:AllowedHosts to allow it.");
        }

        SocketException? last = null;

        // An IPv4 address written in its IPv6 form is reached over IPv4, which a socket of the IPv6 family alone cannot do.
        foreach (var address in allowed.Select(address => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address))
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
