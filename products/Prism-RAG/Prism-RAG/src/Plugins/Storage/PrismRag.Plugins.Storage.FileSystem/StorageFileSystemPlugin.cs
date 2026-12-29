using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Storage.FileSystem;

[assembly: PrismRagPlugin(typeof(StorageFileSystemPlugin))]

namespace PrismRag.Plugins.Storage.FileSystem;

/// <summary>The blob store on a directory, under the provider key <c>filesystem</c>.</summary>
public sealed class StorageFileSystemPlugin() : PrismRagPluginBase(PluginId, "File-system blob store", PortId.BlobStore)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "storage.filesystem";

    /// <summary>The provider key, as it is set in <c>Prism:Rag:Plugins:BlobStore:Provider</c>.</summary>
    public const string ProviderKey = "filesystem";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(FileSystemBlobOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.AddBlobStore<FileSystemBlobStore>(ProviderKey);
    }
}
