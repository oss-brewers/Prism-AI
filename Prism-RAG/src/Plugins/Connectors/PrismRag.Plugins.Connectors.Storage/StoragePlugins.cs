using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Connectors.Storage;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(S3CompatiblePlugin))]
[assembly: PrismRagPlugin(typeof(AzureBlobPlugin))]
[assembly: PrismRagPlugin(typeof(GoogleCloudStoragePlugin))]
[assembly: PrismRagPlugin(typeof(WebDavPlugin))]

namespace PrismRag.Plugins.Connectors.Storage;

/// <summary>The S3-compatible object store connector (WP-8.3).</summary>
public sealed class S3CompatiblePlugin() : PrismRagPluginBase(PluginId, "S3-compatible object storage connector", PortId.Connector)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "connector.s3";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddConnector<S3CompatibleConnector>();
    }
}

/// <summary>The Azure Blob Storage connector (WP-8.3).</summary>
public sealed class AzureBlobPlugin() : PrismRagPluginBase(PluginId, "Azure Blob Storage connector", PortId.Connector)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "connector.azure-blob";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddConnector<AzureBlobConnector>();
    }
}

/// <summary>The Google Cloud Storage connector (WP-8.3).</summary>
public sealed class GoogleCloudStoragePlugin() : PrismRagPluginBase(PluginId, "Google Cloud Storage connector", PortId.Connector)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "connector.gcs";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddConnector<GoogleCloudStorageConnector>();
    }
}

/// <summary>The WebDAV connector (WP-8.3).</summary>
public sealed class WebDavPlugin() : PrismRagPluginBase(PluginId, "WebDAV connector", PortId.Connector)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "connector.webdav";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddConnector<WebDavConnector>();
    }
}
