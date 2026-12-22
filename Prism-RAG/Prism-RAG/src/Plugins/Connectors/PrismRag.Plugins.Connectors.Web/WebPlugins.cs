using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Connectors.Web;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(SitemapPlugin))]
[assembly: PrismRagPlugin(typeof(RssPlugin))]
[assembly: PrismRagPlugin(typeof(RestApiPlugin))]

namespace PrismRag.Plugins.Connectors.Web;

/// <summary>The website connector, by sitemap (WP-8.3).</summary>
public sealed class SitemapPlugin() : PrismRagPluginBase(PluginId, "Website (sitemap) connector", PortId.Connector)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "connector.sitemap";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddConnector<SitemapConnector>();
    }
}

/// <summary>The RSS and Atom feed connector (WP-8.3).</summary>
public sealed class RssPlugin() : PrismRagPluginBase(PluginId, "RSS and Atom feed connector", PortId.Connector)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "connector.rss";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddConnector<RssConnector>();
    }
}

/// <summary>The REST API connector, by a declarative mapping (WP-8.3).</summary>
public sealed class RestApiPlugin() : PrismRagPluginBase(PluginId, "REST API connector", PortId.Connector)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "connector.rest";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddConnector<RestApiConnector>();
    }
}
