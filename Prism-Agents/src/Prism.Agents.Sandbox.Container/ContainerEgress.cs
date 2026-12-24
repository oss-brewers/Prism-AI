using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Docker.DotNet.Models;
using Prism.Agents.Security;

namespace Prism.Agents.Sandbox.Container;

/// <summary>A route of a sandbox's egress proxy: a destination on the network list and the addresses the proxy may connect to for it, each
/// checked by the outbound guard's rule; none when every address was refused, and then the proxy refuses the destination.</summary>
/// <param name="Host">The host, in lower case, as the program names it.</param>
/// <param name="Port">The port.</param>
/// <param name="Addresses">The addresses, as text.</param>
internal sealed record EgressRoute(string Host, int Port, IReadOnlyList<string> Addresses);

/// <summary>What a sandbox with a network list has beside its container: its internal network and its proxy.</summary>
/// <param name="Network">The name of the sandbox's internal network.</param>
/// <param name="ProxyId">The id of the proxy's container.</param>
/// <param name="ProxyAddress">The proxy's address on the internal network.</param>
internal sealed record SandboxEgress(string Network, string ProxyId, string ProxyAddress);

/// <summary>The network of a sandbox with a list of destinations (design 10, section 5; SBX-5). The sandbox joins an internal network of its
/// own, which routes nowhere and gives the engine's host no address on it, with no resolver it can use; its one neighbour is an egress proxy
/// the provider starts for it, which is also on the provider's egress network. The proxy accepts a connection, by <c>CONNECT</c> or an
/// absolute <c>http</c> request, only to a listed host and port, and connects only to the addresses the provider resolved for it on the host
/// and checked with the outbound guard's rule (<see cref="PublicAddress.IsPublic"/>), less every address of the deployment's own endpoints:
/// it resolves nothing itself, so no answer can rebind a name. Everything else is refused, the host machine, the engine and metadata
/// addresses among them.</summary>
internal static class ContainerEgress
{
    /// <summary>The provider's egress network, which the proxies share and the sandboxes never join; its containers cannot reach each other.</summary>
    public const string EgressNetwork = "prism-agents-sandbox-egress";

    /// <summary>The proxy's port.</summary>
    public const int ProxyPort = 3128;

    /// <summary>The label with the name of a sandbox's internal network.</summary>
    public const string NetworkLabel = ContainerHardening.Label + ".network";

    /// <summary>The label with the id of a sandbox's proxy.</summary>
    public const string ProxyLabel = ContainerHardening.Label + ".proxy";

    /// <summary>The label of the egress network, which no sweep removes.</summary>
    public const string EgressLabel = ContainerHardening.Label + ".egress";

    /// <summary>The resolver a sandbox with a network list is given: an address of the documentation range (TEST-NET-1), which answers nothing,
    /// so that a name is resolved only by the proxy's routes, whatever the engine does with the queries of an internal network.</summary>
    public const string NoResolver = "192.0.2.1";

    // The proxy, in the sandbox image's Python with its standard library: a table of routes, no resolver, no rule of its own. A request may name
    // only the site it was routed for (WP-9.4, R-14): the Host header of an absolute request, and of the first request of a plain tunnel, must
    // name the listed host (one is added when none is given, and the connection is closed after the request, so that a second request on it
    // cannot name another site); the ClientHello of a TLS tunnel must name it as its server name, and one with no name, or another, is closed
    // before a byte reaches the destination. A destination listed by address takes any server name.
    private const string ProxyScript = """
        import asyncio, ipaddress, json, sys
        routes = {}
        for route in json.loads(sys.argv[1]):
            routes[(route['host'], route['port'])] = route['addresses']
        subnet = ipaddress.ip_network(sys.argv[2])
        active = 0
        methods = (b'GET ', b'HEAD ', b'POST ', b'PUT ', b'DELETE ', b'OPTIONS ', b'PATCH ', b'TRACE ', b'CONNECT ', b'PROPFIND ')
        hop = (b'connection', b'proxy-connection', b'keep-alive', b'proxy-authorization')
        class Refused(Exception):
            pass
        def literal(host):
            try:
                ipaddress.ip_address(host)
                return True
            except ValueError:
                return False
        def authority(value):
            value = value.strip().lower()
            if value.startswith('['):
                host, _, rest = value[1:].partition(']')
                port = rest[1:] if rest.startswith(':') else ''
            else:
                host, colon, port = value.rpartition(':')
                if not colon or not port.isdigit():
                    host, port = value, ''
            return host.rstrip('.'), port
        def checked_head(head, host, port):
            lines = head.split(b'\r\n')
            kept = [lines[0]]
            named = []
            for line in lines[1:]:
                if not line:
                    continue
                name, colon, value = line.partition(b':')
                if not colon:
                    raise Refused(400, 'A header line has no colon.')
                name = name.strip().lower()
                if name == b'host':
                    named.append(value.decode('latin-1'))
                if name in hop:
                    continue
                kept.append(line)
            if len(named) > 1:
                raise Refused(400, 'The request names more than one Host.')
            if named:
                asked, asked_port = authority(named[0])
                if asked != host or (asked_port and asked_port != str(port)):
                    raise Refused(403, 'The Host header names another site than the listed destination.')
            else:
                kept.append(('Host: %s:%d' % ('[' + host + ']' if ':' in host else host, port)).encode('latin-1'))
            kept.append(b'Connection: close')
            return b'\r\n'.join(kept) + b'\r\n\r\n'
        def server_name(hello):
            if len(hello) < 4 or hello[0] != 1:
                return None
            p = 4 + 2 + 32
            p += 1 + hello[p]
            p += 2 + int.from_bytes(hello[p:p + 2], 'big')
            p += 1 + hello[p]
            end = min(len(hello), p + 2 + int.from_bytes(hello[p:p + 2], 'big'))
            p += 2
            while p + 4 <= end:
                kind = int.from_bytes(hello[p:p + 2], 'big')
                size = int.from_bytes(hello[p + 2:p + 4], 'big')
                p += 4
                if kind == 0:
                    if size < 5 or hello[p + 2] != 0:
                        return None
                    length = int.from_bytes(hello[p + 3:p + 5], 'big')
                    return hello[p + 5:p + 5 + length].decode('ascii').lower().rstrip('.')
                p += size
            return ''
        async def client_hello(reader, data):
            while len(data) < 5:
                data += await reader.readexactly(5 - len(data))
            handshake = b''
            offset = 0
            while True:
                while len(data) < offset + 5:
                    data += await reader.readexactly(offset + 5 - len(data))
                if data[offset] != 22:
                    raise Refused(0, 'not a handshake')
                length = int.from_bytes(data[offset + 3:offset + 5], 'big')
                if length > 16640:
                    raise Refused(0, 'record too long')
                while len(data) < offset + 5 + length:
                    data += await reader.readexactly(offset + 5 + length - len(data))
                handshake += data[offset + 5:offset + 5 + length]
                offset += 5 + length
                if len(handshake) >= 4:
                    need = 4 + int.from_bytes(handshake[1:4], 'big')
                    if need > 65536:
                        raise Refused(0, 'hello too long')
                    if len(handshake) >= need:
                        return data, handshake[:need]
        async def first_request(reader, data):
            while b'\r\n\r\n' not in data:
                more = await reader.read(16384)
                if not more:
                    raise Refused(0, 'closed')
                data += more
                if len(data) > 65536:
                    raise Refused(400, 'The request head is too long.')
            return data
        async def pipe(reader, writer):
            try:
                while True:
                    data = await reader.read(65536)
                    if not data:
                        break
                    writer.write(data)
                    await writer.drain()
            except (OSError, asyncio.CancelledError):
                pass
            finally:
                try:
                    writer.close()
                except OSError:
                    pass
        async def answer(writer, status, reason):
            writer.write(('HTTP/1.1 %d %s\r\nContent-Length: %d\r\nConnection: close\r\n\r\n%s' % (status, reason, len(reason), reason)).encode('latin-1'))
            try:
                await writer.drain()
            finally:
                writer.close()
        async def tunnel(reader, writer, target_reader, target_writer, host, port):
            back = asyncio.ensure_future(pipe(target_reader, writer))
            try:
                data = await asyncio.wait_for(reader.read(65536), 300)
                if data[:1] == b'\x16':
                    data, hello = await asyncio.wait_for(client_hello(reader, data), 15)
                    name = server_name(hello)
                    if name is None or (not literal(host) and name != host):
                        raise Refused(0, 'server name')
                elif data.startswith(methods):
                    data = await asyncio.wait_for(first_request(reader, data), 15)
                    head, _, body = data.partition(b'\r\n\r\n')
                    data = checked_head(head, host, port) + body
                if data:
                    target_writer.write(data)
                    await target_writer.drain()
                    await pipe(reader, target_writer)
                else:
                    target_writer.close()
            except (Refused, OSError, ValueError, IndexError, UnicodeDecodeError, asyncio.IncompleteReadError, asyncio.TimeoutError):
                back.cancel()
                target_writer.close()
                writer.close()
            await asyncio.gather(back, return_exceptions=True)
        async def handle(reader, writer):
            global active
            peer = writer.get_extra_info('peername')
            if not peer or ipaddress.ip_address(peer[0]) not in subnet or active >= 64:
                writer.close()
                return
            active += 1
            try:
                head = await asyncio.wait_for(reader.readuntil(b'\r\n\r\n'), 15)
                line, _, rest = head.partition(b'\r\n')
                method, target, version = line.decode('latin-1').split(' ', 2)
                if method == 'CONNECT':
                    host, _, port = target.rpartition(':')
                    forward = None
                elif target.startswith('http://'):
                    where, slash, path = target[7:].partition('/')
                    host, colon, port = where.rpartition(':')
                    if not colon or not port.isdigit() or (':' in host and not host.endswith(']')):
                        host, port = where, '80'
                    forward = ('%s /%s %s\r\n' % (method, path, version)).encode('latin-1') + rest
                else:
                    await answer(writer, 400, 'The proxy takes CONNECT and absolute http requests.')
                    return
                host = host.strip('[]').lower()
                addresses = routes.get((host, int(port))) if port.isdigit() else None
                if not addresses:
                    await answer(writer, 403, 'The destination is not on the sandbox network list, or its address is refused.')
                    return
                if forward is not None:
                    try:
                        forward = checked_head(forward[:-4], host, int(port))
                    except Refused as refused:
                        await answer(writer, refused.args[0], refused.args[1])
                        return
                upstream = None
                for address in addresses:
                    try:
                        upstream = await asyncio.wait_for(asyncio.open_connection(address, int(port)), 10)
                        break
                    except (OSError, asyncio.TimeoutError):
                        continue
                if upstream is None:
                    await answer(writer, 502, 'The destination did not answer.')
                    return
                target_reader, target_writer = upstream
                if forward is not None:
                    target_writer.write(forward)
                    await asyncio.gather(pipe(reader, target_writer), pipe(target_reader, writer))
                else:
                    writer.write(b'HTTP/1.1 200 Connection established\r\n\r\n')
                    await writer.drain()
                    await tunnel(reader, writer, target_reader, target_writer, host, int(port))
            except (OSError, ValueError, asyncio.IncompleteReadError, asyncio.LimitOverrunError, asyncio.TimeoutError):
                writer.close()
            finally:
                active -= 1
        async def main():
            server = await asyncio.start_server(handle, '0.0.0.0', 3128, limit=16384)
            async with server:
                await server.serve_forever()
        asyncio.run(main())
        """;

    /// <summary>The addresses of the deployment's own endpoints, each a host, an address, <c>host:port</c> or a URI; a name that cannot be
    /// resolved adds nothing.</summary>
    /// <param name="endpoints">The endpoints.</param>
    /// <param name="resolve">The resolver.</param>
    /// <param name="ct">Cancels the resolution.</param>
    /// <returns>The addresses.</returns>
    public static async Task<IReadOnlySet<IPAddress>> DeniedAsync(IEnumerable<string> endpoints, Func<string, CancellationToken, Task<IPAddress[]>> resolve, CancellationToken ct)
    {
        var denied = new HashSet<IPAddress>();
        foreach (var host in endpoints.Select(HostOf).Where(h => h is not null).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var address in await ResolveAsync(host!, resolve, ct).ConfigureAwait(false))
            {
                denied.Add(Canonical(address));
            }
        }

        return denied;
    }

    /// <summary>The routes of a network list: each destination with the addresses its host resolves to that the rule allows and that are not
    /// denied. A destination that resolves to no allowed address has a route with none.</summary>
    /// <param name="network">The network list.</param>
    /// <param name="allowed">The address rule: the outbound guard's, <see cref="PublicAddress.IsPublic"/>.</param>
    /// <param name="denied">The addresses of the deployment's own endpoints.</param>
    /// <param name="resolve">The resolver.</param>
    /// <param name="ct">Cancels the resolution.</param>
    /// <returns>The routes.</returns>
    public static async Task<IReadOnlyList<EgressRoute>> RoutesAsync(SandboxNetwork network, Func<IPAddress, bool> allowed, IReadOnlySet<IPAddress> denied,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve, CancellationToken ct)
    {
        var routes = new List<EgressRoute>();
        foreach (var destination in network.Destinations.Distinct())
        {
            var addresses = await ResolveAsync(destination.Host, resolve, ct).ConfigureAwait(false);
            routes.Add(new EgressRoute(destination.Host, destination.Port,
                [.. addresses.Select(Canonical).Where(a => allowed(a) && !denied.Contains(a)).Distinct().Select(a => a.ToString())]));
        }

        return routes;
    }

    /// <summary>The routes as the proxy reads them.</summary>
    /// <param name="routes">The routes.</param>
    /// <returns>The JSON.</returns>
    public static string RoutesJson(IReadOnlyList<EgressRoute> routes) =>
        JsonSerializer.Serialize(routes.Select(r => new Dictionary<string, object> { ["host"] = r.Host, ["port"] = r.Port, ["addresses"] = r.Addresses }));

    /// <summary>The host of an endpoint written as a host, an address, <c>host:port</c>, <c>[v6]:port</c> or a URI; null when it names none.</summary>
    /// <param name="endpoint">The endpoint.</param>
    /// <returns>The host.</returns>
    public static string? HostOf(string? endpoint)
    {
        var text = endpoint?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Contains("://", StringComparison.Ordinal))
        {
            return Uri.TryCreate(text, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host) ? uri.Host.Trim('[', ']') : null;
        }

        if (IPAddress.TryParse(text.Trim('[', ']'), out var address))
        {
            return address.ToString();
        }

        return SandboxDestination.TryParse(text, out var destination) ? destination.Host : text.ToLowerInvariant();
    }

    /// <summary>The variables that send a program's HTTP and HTTPS traffic through the proxy, as the usual libraries read them.</summary>
    /// <param name="proxyAddress">The proxy's address on the internal network.</param>
    /// <returns>The variables.</returns>
    public static IReadOnlyList<string> Environment(string proxyAddress)
    {
        var url = $"http://{proxyAddress}:{ProxyPort.ToString(CultureInfo.InvariantCulture)}";
        return [$"HTTP_PROXY={url}", $"HTTPS_PROXY={url}", $"ALL_PROXY={url}", $"http_proxy={url}", $"https_proxy={url}", $"all_proxy={url}"];
    }

    /// <summary>The parameters of a sandbox's proxy: hardened as a sandbox is, smaller, on the egress network; the internal network is joined
    /// after it is created.</summary>
    /// <param name="image">The image, with Python; the provider's Python image.</param>
    /// <param name="routes">The routes, as JSON.</param>
    /// <param name="subnet">The internal network's subnet, the only peers the proxy answers.</param>
    /// <param name="labels">The labels.</param>
    /// <param name="seccompProfile">A stricter system-call filter, as JSON; the engine's default when null.</param>
    /// <param name="egressNetwork">The egress network.</param>
    /// <returns>The parameters.</returns>
    public static CreateContainerParameters ProxyParameters(string image, string routes, string subnet, IDictionary<string, string> labels, string? seccompProfile,
        string egressNetwork = EgressNetwork)
    {
        var security = new List<string> { "no-new-privileges" };
        if (!string.IsNullOrWhiteSpace(seccompProfile))
        {
            security.Add("seccomp=" + seccompProfile);
        }

        return new CreateContainerParameters
        {
            Image = image,
            Cmd = ["python", "-I", "-c", ProxyScript, routes, subnet],
            User = $"{ContainerHardening.Keeper}:{ContainerHardening.Keeper}",
            WorkingDir = "/",
            Env = ["LANG=C.UTF-8", "PYTHONDONTWRITEBYTECODE=1"],
            Labels = labels,
            HostConfig = new HostConfig
            {
                NetworkMode = egressNetwork,
                ReadonlyRootfs = true,
                Privileged = false,
                CapDrop = ["ALL"],
                SecurityOpt = security,
                IpcMode = "private",
                Memory = 64L * 1024 * 1024,
                MemorySwap = 64L * 1024 * 1024,
                NanoCPUs = 500_000_000,
                PidsLimit = 16,
                Ulimits = [new Ulimit { Name = "nofile", Soft = 1024, Hard = 1024 }],
                LogConfig = new LogConfig { Type = "none" },
                Init = true,
            },
        };
    }

    // An address literal is its own answer; a name is resolved, and a failure is no address.
    private static async Task<IPAddress[]> ResolveAsync(string host, Func<string, CancellationToken, Task<IPAddress[]>> resolve, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var literal))
        {
            return [literal];
        }

        try
        {
            return await resolve(host, ct).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is SocketException or ArgumentException)
        {
            return [];
        }
    }

    // An IPv6 address without its scope; an IPv4 address carried in IPv6 is judged by PublicAddress as a carrier form and refused.
    private static IPAddress Canonical(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0 ? new IPAddress(address.GetAddressBytes()) : address;
}
