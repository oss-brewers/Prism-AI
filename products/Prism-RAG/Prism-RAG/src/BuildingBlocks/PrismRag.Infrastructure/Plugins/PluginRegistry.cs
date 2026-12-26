using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Plugins;

namespace PrismRag.Infrastructure.Plugins;

/// <summary>Whether a plugin that is present was loaded.</summary>
public enum PluginStatus
{
    /// <summary>Present in the host but not listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    Disabled = 0,

    /// <summary>Loaded: its registrations are in the container.</summary>
    Enabled = 1,
}

/// <summary>What the host knows about one plugin.</summary>
/// <param name="Manifest">What the plugin says about itself.</param>
/// <param name="Origin">Where it came from.</param>
/// <param name="Status">Whether it was loaded.</param>
/// <param name="AssemblyName">The assembly that holds it.</param>
public sealed record PluginEntry(PluginManifest Manifest, PluginOrigin Origin, PluginStatus Status, string AssemblyName)
{
    /// <summary>The last health report of the plugin, or null when it has no health check or none has run yet.</summary>
    public HealthReport? Health { get; init; }

    /// <summary>When that report was made.</summary>
    public DateTimeOffset? HealthCheckedAt { get; init; }
}

/// <summary>One implementation a plugin registered.</summary>
/// <param name="Port">The port it implements.</param>
/// <param name="Key">The provider key of an infrastructure port, or null for a catalogue port.</param>
/// <param name="PluginId">The plugin that registered it.</param>
/// <param name="ImplementationType">The implementing type.</param>
public sealed record PortRegistration(PortId Port, string? Key, string PluginId, Type ImplementationType)
{
    /// <summary>The port interface the provider is registered as, for an infrastructure port; null for a catalogue port.</summary>
    public Type? ServiceType { get; init; }
}

/// <summary>A health check a plugin registered.</summary>
/// <param name="PluginId">The plugin that registered it.</param>
/// <param name="Name">The name the host reports it under.</param>
/// <param name="CheckType">The type that implements the check.</param>
public sealed record PluginHealthCheck(string PluginId, string Name, Type CheckType);

/// <summary>
/// The plugins of this host: their manifests, whether each was loaded, what each registered and how healthy
/// each is. The administration endpoints and the command-line tool read it; it is safe to use from any thread.
/// </summary>
public sealed class PluginRegistry
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, PluginEntry> _plugins = new(StringComparer.Ordinal);
    private readonly List<PortRegistration> _registrations = [];
    private readonly List<PluginHealthCheck> _healthChecks = [];

    /// <summary>The plugins, ordered by id.</summary>
    public IReadOnlyList<PluginEntry> Plugins
    {
        get
        {
            lock (_gate)
            {
                return [.. _plugins.Values.OrderBy(entry => entry.Manifest.Id, StringComparer.Ordinal)];
            }
        }
    }

    /// <summary>Everything the enabled plugins registered, in the order it was registered.</summary>
    public IReadOnlyList<PortRegistration> Registrations
    {
        get
        {
            lock (_gate)
            {
                return [.. _registrations];
            }
        }
    }

    /// <summary>The health checks the enabled plugins registered.</summary>
    public IReadOnlyList<PluginHealthCheck> HealthChecks
    {
        get
        {
            lock (_gate)
            {
                return [.. _healthChecks];
            }
        }
    }

    /// <summary>The plugin with the given id, or null.</summary>
    public PluginEntry? Find(string pluginId)
    {
        lock (_gate)
        {
            return _plugins.GetValueOrDefault(pluginId);
        }
    }

    /// <summary>The provider keys registered for an infrastructure port, in alphabetical order.</summary>
    public IReadOnlyList<string> ProviderKeys(PortId port)
    {
        lock (_gate)
        {
            return [.. _registrations.Where(registration => registration.Port == port && registration.Key is not null)
                .Select(registration => registration.Key!)
                .Order(StringComparer.Ordinal)];
        }
    }

    /// <summary>The registration of the provider with the given key for an infrastructure port, or null.</summary>
    public PortRegistration? FindProvider(PortId port, string key)
    {
        lock (_gate)
        {
            return _registrations.Find(registration => registration.Port == port && registration.Key == key);
        }
    }

    /// <summary>The port whose providers are registered as the given interface, or null when none is.</summary>
    public PortId? PortOf(Type serviceType)
    {
        lock (_gate)
        {
            return _registrations.Find(registration => registration.ServiceType == serviceType)?.Port;
        }
    }

    /// <summary>Records the health of a plugin. A report for a plugin that is not known is ignored.</summary>
    public void ReportHealth(string pluginId, HealthReport report, DateTimeOffset checkedAt)
    {
        ArgumentNullException.ThrowIfNull(report);

        lock (_gate)
        {
            if (_plugins.TryGetValue(pluginId, out var entry))
            {
                _plugins[pluginId] = entry with { Health = report, HealthCheckedAt = checkedAt };
            }
        }
    }

    internal void Add(PluginEntry entry)
    {
        lock (_gate)
        {
            _plugins[entry.Manifest.Id] = entry;
        }
    }

    internal void Add(PortRegistration registration)
    {
        lock (_gate)
        {
            _registrations.Add(registration);
        }
    }

    internal void Add(PluginHealthCheck healthCheck)
    {
        lock (_gate)
        {
            _healthChecks.Add(healthCheck);
        }
    }
}
