using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Plugins;

namespace PrismRag.Infrastructure.Plugins;

/// <summary>
/// Which provider serves each infrastructure port, read from <c>Prism:Rag:Plugins:&lt;Port&gt;:Provider</c>.
/// </summary>
public sealed class PortSelectionOptions
{
    /// <summary>The value that means "no provider" for a port that can do without one.</summary>
    public const string None = "none";

    /// <summary>The value of the cache that keeps every host's caches in its own memory: no second level.</summary>
    public const string InProcess = "memory";

    private readonly Dictionary<PortId, string> _providers = [];

    /// <summary>
    /// The ports a host cannot run without. The sandbox and the usage sink are not among them: without a
    /// sandbox the code tools are unavailable, and without a usage sink usage is not exported.
    /// </summary>
    public static IReadOnlyList<PortId> RequiredPorts { get; } =
        [PortId.SearchIndex, PortId.BlobStore, PortId.JobQueue, PortId.EventBus, PortId.Leases, PortId.SecretStore, PortId.WorkflowHost];

    /// <summary>Reads the selection from configuration.</summary>
    public static PortSelectionOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new PortSelectionOptions();
        foreach (var port in PortId.Infrastructure)
        {
            var key = configuration[SettingPath(port)]?.Trim();
            if (!string.IsNullOrEmpty(key) && !string.Equals(key, None, StringComparison.OrdinalIgnoreCase)
                && !(port == PortId.Cache && string.Equals(key, InProcess, StringComparison.OrdinalIgnoreCase)))
            {
                options._providers[port] = key;
            }
        }

        return options;
    }

    /// <summary>The path of the setting that selects the provider of a port.</summary>
    public static string SettingPath(PortId port) => $"{PluginHost.PluginsSection}:{port}:Provider";

    /// <summary>True when a host cannot run without a provider for the port.</summary>
    public static bool IsRequired(PortId port) => RequiredPorts.Contains(port);

    /// <summary>The key of the provider selected for a port, or null when none is selected.</summary>
    public string? ProviderFor(PortId port) => _providers.GetValueOrDefault(port);
}

/// <summary>
/// Resolves the provider that configuration selects for an infrastructure port. When it cannot, the message
/// names the setting and lists the keys that are available.
/// </summary>
/// <typeparam name="TPort">The port interface, for example <c>IBlobStore</c>.</typeparam>
public sealed class PortResolver<TPort> : IPortResolver
    where TPort : class
{
    private readonly IServiceProvider _services;
    private readonly PortSelectionOptions _selection;
    private readonly PluginRegistry _registry;

    /// <summary>Creates the resolver of one port.</summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="TPort"/> is not an infrastructure port.</exception>
    public PortResolver(IServiceProvider services, PortSelectionOptions selection, PluginRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(registry);

        // The ports of the core contracts are known here; one whose interface lives in another contract assembly is
        // known by the interface its providers were registered as.
        if (!InfrastructurePorts.TryGetPort(typeof(TPort), out var port))
        {
            port = registry.PortOf(typeof(TPort))
                ?? throw new InvalidOperationException($"{typeof(TPort).Name} is not an infrastructure port, so no provider is selected for it by configuration.");
        }

        Port = port;
        _services = services;
        _selection = selection;
        _registry = registry;
    }

    /// <summary>The port.</summary>
    public PortId Port { get; }

    /// <summary>The key of the selected provider, or null when none is selected.</summary>
    public string? ProviderKey => _selection.ProviderFor(Port);

    /// <summary>Returns the selected provider.</summary>
    /// <exception cref="PluginLoadException">No provider is selected, or the selected key is not registered.</exception>
    public TPort Resolve() =>
        TryResolve(out var provider)
            ? provider
            : throw PortErrors.NotSelected(Port, _registry);

    /// <inheritdoc />
    object IPortResolver.ResolveProvider() => Resolve();

    /// <summary>Returns the selected provider, or false when none is selected.</summary>
    /// <exception cref="PluginLoadException">A provider is selected, but its key is not registered.</exception>
    public bool TryResolve([NotNullWhen(true)] out TPort? provider)
    {
        provider = null;
        if (ProviderKey is not { } key)
        {
            return false;
        }

        if (_registry.FindProvider(Port, key) is null)
        {
            throw PortErrors.NotRegistered(Port, key, _registry);
        }

        provider = _services.GetRequiredKeyedService<TPort>(key);
        return true;
    }
}

/// <summary>A port resolver whose port type is known only at run time.</summary>
internal interface IPortResolver
{
    /// <summary>Returns the selected provider.</summary>
    object ResolveProvider();
}

/// <summary>The messages for a port without a usable provider.</summary>
internal static class PortErrors
{
    public static PluginLoadException NotSelected(PortId port, PluginRegistry registry)
    {
        var setting = PortSelectionOptions.SettingPath(port);
        return new PluginLoadException($"The setting '{setting}' is not set, and the host needs a {port} provider. {Available(port, registry)}")
        {
            Setting = setting,
        };
    }

    public static PluginLoadException NotRegistered(PortId port, string key, PluginRegistry registry)
    {
        var setting = PortSelectionOptions.SettingPath(port);
        return new PluginLoadException($"The setting '{setting}' is '{key}', but no enabled plugin registers a {port} provider under that key. {Available(port, registry)}")
        {
            Setting = setting,
        };
    }

    private static string Available(PortId port, PluginRegistry registry)
    {
        var keys = registry.ProviderKeys(port);
        return keys.Count == 0
            ? $"No enabled plugin provides one; add a plugin that does to '{PluginLoadOptions.SectionPath}:{nameof(PluginLoadOptions.Enabled)}'."
            : $"The available keys are: {string.Join(", ", keys)}.";
    }
}
