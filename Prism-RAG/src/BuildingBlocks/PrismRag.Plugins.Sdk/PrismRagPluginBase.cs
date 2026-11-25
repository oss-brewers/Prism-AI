using PrismRag.Abstractions.Plugins;

namespace PrismRag.Plugins.Sdk;

/// <summary>
/// A base for a plugin entry point. It builds the manifest from the id, the name and the ports given to the
/// constructor, the version of the plugin's assembly and the contract version the plugin was compiled
/// against; a plugin overrides a property to say more.
/// </summary>
/// <example>
/// <code>
/// [assembly: PrismRagPlugin(typeof(AcmeBlobPlugin))]
///
/// public sealed class AcmeBlobPlugin() : PrismRagPluginBase("storage.acme", "Acme blob store", PortId.BlobStore)
/// {
///     public override void Register(IPluginBuilder builder) => builder.AddBlobStore&lt;AcmeBlobStore&gt;("acme");
/// }
/// </code>
/// </example>
public abstract class PrismRagPluginBase : IPrismRagPlugin
{
    private readonly Lazy<PluginManifest> _manifest;

    /// <summary>Creates the plugin.</summary>
    /// <param name="id">The id of the plugin: lower-case words with at least one dot, for example <c>storage.acme</c>.</param>
    /// <param name="displayName">The name shown to administrators.</param>
    /// <param name="implements">The ports the plugin implements. At least one.</param>
    protected PrismRagPluginBase(string id, string displayName, params PortId[] implements)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(implements);

        // Built on first use, because the properties a plugin overrides must not be read from this constructor.
        _manifest = new Lazy<PluginManifest>(() => new PluginManifest
        {
            Id = id,
            DisplayName = displayName,
            Version = Version,
            ContractVersion = ContractVersion.Current,
            Implements = [.. implements],
            Stability = Stability,
            License = License,
            RequiresPlugins = RequiresPlugins,
            HasNativeDependencies = HasNativeDependencies,
            OptionsType = OptionsType,
        });
    }

    /// <inheritdoc />
    public PluginManifest Manifest => _manifest.Value;

    /// <summary>The version of the plugin. By default the version of the assembly that holds it.</summary>
    protected virtual Version Version
    {
        get
        {
            // A compiled assembly always has a version of four parts.
            var version = GetType().Assembly.GetName().Version!;
            return new Version(version.Major, version.Minor, version.Build);
        }
    }

    /// <summary>How settled the plugin is. Stable by default.</summary>
    protected virtual PluginStability Stability => PluginStability.Stable;

    /// <summary>The SPDX identifier of the licence of the plugin and its mandatory dependencies.</summary>
    protected virtual string? License => null;

    /// <summary>The ids of the plugins that must be enabled for this one to work. None by default.</summary>
    protected virtual IReadOnlyList<string> RequiresPlugins => [];

    /// <summary>True when the plugin loads native code. False by default.</summary>
    protected virtual bool HasNativeDependencies => false;

    /// <summary>
    /// The type the settings of the plugin are bound to. The host binds it from configuration, validates
    /// its data annotations and puts the instance in the container. Null, the default, for no settings.
    /// </summary>
    protected virtual Type? OptionsType => null;

    /// <inheritdoc />
    public abstract void Register(IPluginBuilder builder);
}
