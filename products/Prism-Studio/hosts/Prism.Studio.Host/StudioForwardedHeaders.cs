using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using IPNetwork = System.Net.IPNetwork;

namespace Prism.Studio.Host;

/// <summary>The proxies in front of the host whose forwarded headers it believes: <c>Prism:Studio:Http:ForwardedHeaders</c> (L11, section 1;
/// design 07, section 2). Off unless a proxy or a network is named. A proxy that ends TLS passes the request on over plain HTTP and says in
/// <c>X-Forwarded-Proto</c>, <c>X-Forwarded-Host</c> and <c>X-Forwarded-For</c> what the caller used; from an address named here the host takes
/// the scheme, the host and the caller's address from those headers, before anything else reads them, so that credentials are accepted as over
/// HTTPS, cookies take their names and attributes of HTTPS, and limits and session records name the caller and not the proxy. The headers of
/// any other address are ignored.</summary>
public sealed class ForwardedHeaderSettings
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Studio:Http:ForwardedHeaders";

    /// <summary>The addresses of the proxies whose forwarded headers are believed, such as <c>10.0.0.5</c> or <c>::1</c>.</summary>
    public IList<string> KnownProxies { get; } = [];

    /// <summary>The networks of the proxies whose forwarded headers are believed, each an address and a prefix length, such as
    /// <c>10.0.0.0/24</c>: for a proxy whose address is not fixed, as a container network's.</summary>
    public IList<string> KnownNetworks { get; } = [];

    /// <summary>How many proxies in a row are believed, counted from the host outwards: 1 for one proxy in front of the host. Each of them is
    /// named in <see cref="KnownProxies"/> or <see cref="KnownNetworks"/>.</summary>
    public int ForwardLimit { get; set; } = 1;

    /// <summary>Whether a proxy or a network is named: otherwise the host reads no forwarded header.</summary>
    public bool Enabled => Proxies.Count + Networks.Count > 0;

    /// <summary>The proxies' addresses, read.</summary>
    internal List<IPAddress> Proxies { get; } = [];

    /// <summary>The proxies' networks, read.</summary>
    internal List<IPNetwork> Networks { get; } = [];

    /// <summary>Reads the section; each value that is not an address, a network or a count is a problem that names its key.</summary>
    public static ForwardedHeaderSettings Read(IConfiguration configuration, ICollection<string> problems)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(problems);
        var section = configuration.GetSection(Section);
        var settings = new ForwardedHeaderSettings();
        foreach (var value in List(section, nameof(KnownProxies)))
        {
            if (IPAddress.TryParse(value, out var address))
            {
                settings.KnownProxies.Add(value);
                settings.Proxies.Add(address);
            }
            else
            {
                problems.Add($"'{Section}:{nameof(KnownProxies)}' holds '{value}', which is not an IP address such as 10.0.0.5; a range of addresses belongs in '{Section}:{nameof(KnownNetworks)}'.");
            }
        }

        foreach (var value in List(section, nameof(KnownNetworks)))
        {
            if (IPNetwork.TryParse(value, out var network))
            {
                settings.KnownNetworks.Add(value);
                settings.Networks.Add(network);
            }
            else
            {
                problems.Add($"'{Section}:{nameof(KnownNetworks)}' holds '{value}', which is not a network such as 10.0.0.0/24: an address whose bits after the prefix are zero, and the prefix's length.");
            }
        }

        if (section[nameof(ForwardLimit)] is { Length: > 0 } limit)
        {
            if (int.TryParse(limit, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var count) && count >= 1)
            {
                settings.ForwardLimit = count;
            }
            else
            {
                problems.Add($"'{Section}:{nameof(ForwardLimit)}' is '{limit}', which is not a whole number of at least 1.");
            }
        }

        return settings;
    }

    /// <summary>The options of the middleware: the scheme, the host and the caller's address, from the named proxies and networks alone. The
    /// framework's own defaults (the loopback addresses) are taken out, so that only what the operator names is believed.</summary>
    public ForwardedHeadersOptions ToOptions()
    {
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost,
            ForwardLimit = ForwardLimit,
        };
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var proxy in Proxies)
        {
            options.KnownProxies.Add(proxy);
        }

        foreach (var network in Networks)
        {
            options.KnownIPNetworks.Add(network);
        }

        return options;
    }

    // A list as configuration gives it: one value for each index (KnownProxies:0, KnownProxies:1), or one text with commas or semicolons, as an
    // environment variable carries it.
    private static IEnumerable<string> List(IConfigurationSection section, string name) =>
        section.GetSection(name).GetChildren().Select(child => child.Value).OfType<string>()
            .Concat([section[name] ?? string.Empty])
            .SelectMany(text => text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Applies <see cref="ForwardedHeaderSettings"/> to the host's requests.</summary>
public static class StudioForwardedHeaders
{
    /// <summary>Takes the scheme, the host and the caller's address of each request from the forwarded headers of the proxies the deployment
    /// names; nothing when it names none. First in the pipeline: request protection, the cookies' names, rate limits and session records read
    /// what it sets.</summary>
    public static IApplicationBuilder UsePrismStudioForwardedHeaders(this IApplicationBuilder app, ForwardedHeaderSettings? settings)
    {
        ArgumentNullException.ThrowIfNull(app);
        return settings is { Enabled: true } ? app.UseForwardedHeaders(settings.ToOptions()) : app;
    }
}
