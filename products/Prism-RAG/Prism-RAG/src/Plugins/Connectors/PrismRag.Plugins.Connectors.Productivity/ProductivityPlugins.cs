using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Connectors.Productivity;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(SharePointPlugin))]
[assembly: PrismRagPlugin(typeof(OneDrivePlugin))]
[assembly: PrismRagPlugin(typeof(GoogleDrivePlugin))]
[assembly: PrismRagPlugin(typeof(ConfluencePlugin))]
[assembly: PrismRagPlugin(typeof(NotionPlugin))]
[assembly: PrismRagPlugin(typeof(GitHubPlugin))]

namespace PrismRag.Plugins.Connectors.Productivity;

/// <summary>The SharePoint connector (WP-8.4).</summary>
public sealed class SharePointPlugin() : PrismRagPluginBase(PluginId, "SharePoint connector", PortId.Connector)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "connector.sharepoint";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddConnector<SharePointConnector>();
    }
}

/// <summary>The OneDrive connector (WP-8.4).</summary>
public sealed class OneDrivePlugin() : PrismRagPluginBase(PluginId, "OneDrive connector", PortId.Connector)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "connector.onedrive";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddConnector<OneDriveConnector>();
    }
}

/// <summary>The Google Drive connector (WP-8.4).</summary>
public sealed class GoogleDrivePlugin() : PrismRagPluginBase(PluginId, "Google Drive connector", PortId.Connector)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "connector.google-drive";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddConnector<GoogleDriveConnector>();
    }
}

/// <summary>The Confluence connector (WP-8.4).</summary>
public sealed class ConfluencePlugin() : PrismRagPluginBase(PluginId, "Confluence connector", PortId.Connector)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "connector.confluence";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddConnector<ConfluenceConnector>();
    }
}

/// <summary>The Notion connector (WP-8.4).</summary>
public sealed class NotionPlugin() : PrismRagPluginBase(PluginId, "Notion connector", PortId.Connector)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "connector.notion";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddConnector<NotionConnector>();
    }
}

/// <summary>The GitHub connector (WP-8.4).</summary>
public sealed class GitHubPlugin() : PrismRagPluginBase(PluginId, "GitHub connector", PortId.Connector)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "connector.github";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddConnector<GitHubConnector>();
    }
}
