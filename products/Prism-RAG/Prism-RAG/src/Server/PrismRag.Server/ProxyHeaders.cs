using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace PrismRag.Server;

/// <summary>
/// The API behind a reverse proxy (WP-8.11, implementation document 13, section 4.3): the client's address and the
/// scheme it used are read from the <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto</c> headers of a request that comes
/// from a known proxy or network, <c>Prism:Rag:ForwardedHeaders:KnownProxies</c> (addresses) and <c>KnownNetworks</c>
/// (CIDR ranges), and from nowhere else. Without either setting the headers are not read at all.
/// </summary>
internal static class ProxyHeaders
{
    /// <summary>The section the settings are read from.</summary>
    public const string Section = "Prism:Rag:ForwardedHeaders";

    /// <summary>True when a proxy or network is configured.</summary>
    public static bool IsConfigured(IConfiguration configuration) => Values(configuration, "KnownNetworks").Count + Values(configuration, "KnownProxies").Count > 0;

    /// <summary>Configures the forwarded headers from the settings.</summary>
    /// <exception cref="InvalidOperationException">A network or an address is not one.</exception>
    public static void Configure(IServiceCollection services, IConfiguration configuration)
    {
        var networks = Values(configuration, "KnownNetworks").Select(value => System.Net.IPNetwork.TryParse(value, out var network)
            ? network
            : throw new InvalidOperationException($"The setting {Section}:KnownNetworks has '{value}', which is not a network in CIDR form such as 172.31.250.0/24.")).ToList();
        var proxies = Values(configuration, "KnownProxies").Select(value => IPAddress.TryParse(value, out var address)
            ? address
            : throw new InvalidOperationException($"The setting {Section}:KnownProxies has '{value}', which is not an IP address.")).ToList();
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            foreach (var network in networks)
            {
                options.KnownIPNetworks.Add(network);
            }

            foreach (var proxy in proxies)
            {
                options.KnownProxies.Add(proxy);
            }
        });
    }

    private static List<string> Values(IConfiguration configuration, string name) =>
        [.. configuration.GetSection($"{Section}:{name}").GetChildren().Select(child => child.Value?.Trim()).Where(value => !string.IsNullOrEmpty(value)).Select(value => value!)];
}
