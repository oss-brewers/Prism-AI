using System.Reflection;
using PrismRag.Abstractions.Plugins;

namespace PrismRag.Infrastructure.Plugins;

/// <summary>Where a plugin came from.</summary>
public enum PluginOrigin
{
    /// <summary>Referenced by the host at build time.</summary>
    CompiledIn = 0,

    /// <summary>Loaded from the dynamic plugin folder at start-up.</summary>
    Dynamic = 1,
}

/// <summary>A plugin that was found and could be enabled.</summary>
/// <param name="Plugin">The entry point.</param>
/// <param name="Manifest">What the plugin says about itself, read once.</param>
/// <param name="Origin">Where it came from.</param>
/// <param name="AssemblyName">The assembly that holds it.</param>
public sealed record PluginCandidate(IPrismRagPlugin Plugin, PluginManifest Manifest, PluginOrigin Origin, string AssemblyName);

/// <summary>
/// The plugins compiled into a host. An assembly declares its entry points with
/// <see cref="PrismRagPluginAttribute"/>, so nothing is found by looking at every type.
/// </summary>
public sealed class PluginCatalog
{
    /// <summary>
    /// The key of the assembly metadata by which a host names its plugin assemblies. The build writes one
    /// entry for every plugin in <c>build/Plugins.props</c>, so the host finds a plugin it references even
    /// when no code of the host mentions a type of it.
    /// </summary>
    public const string HostMetadataKey = "PrismRag.Plugin";

    private readonly Dictionary<string, PluginCandidate> _byId;

    private PluginCatalog(IEnumerable<PluginCandidate> candidates)
    {
        _byId = new Dictionary<string, PluginCandidate>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            if (_byId.TryGetValue(candidate.Manifest.Id, out var existing))
            {
                throw new PluginLoadException(
                    $"Two plugins have the id '{candidate.Manifest.Id}': one in {existing.AssemblyName} and one in {candidate.AssemblyName}. A plugin id must be unique.")
                {
                    PluginId = candidate.Manifest.Id,
                };
            }

            _byId.Add(candidate.Manifest.Id, candidate);
        }
    }

    /// <summary>A catalogue without plugins.</summary>
    public static PluginCatalog Empty { get; } = new([]);

    /// <summary>The plugins, ordered by id.</summary>
    public IReadOnlyList<PluginCandidate> Plugins => [.. _byId.Values.OrderBy(candidate => candidate.Manifest.Id, StringComparer.Ordinal)];

    /// <summary>The plugin with the given id, or null.</summary>
    public PluginCandidate? Find(string id) => _byId.GetValueOrDefault(id);

    /// <summary>Reads the plugins the given assemblies declare. An assembly that declares none is ignored.</summary>
    /// <exception cref="PluginLoadException">An entry point cannot be created, its manifest is not valid, or two plugins share an id.</exception>
    public static PluginCatalog FromAssemblies(params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        return FromTypes(assemblies.Distinct().SelectMany(EntryPoints), PluginOrigin.CompiledIn);
    }

    /// <summary>
    /// Reads the plugins of a host: those the host assembly declares itself, and those of every assembly it
    /// names in its metadata under <see cref="HostMetadataKey"/>.
    /// </summary>
    /// <exception cref="PluginLoadException">A named assembly cannot be loaded, or a plugin in it is not valid.</exception>
    public static PluginCatalog FromHost(Assembly host)
    {
        ArgumentNullException.ThrowIfNull(host);

        var assemblies = new List<Assembly> { host };
        foreach (var name in host.GetCustomAttributes<AssemblyMetadataAttribute>()
                     .Where(metadata => metadata.Key == HostMetadataKey && !string.IsNullOrWhiteSpace(metadata.Value))
                     .Select(metadata => metadata.Value!))
        {
            try
            {
                assemblies.Add(Assembly.Load(new AssemblyName(name)));
            }
            catch (Exception exception) when (exception is IOException or BadImageFormatException)
            {
                throw new PluginLoadException(
                    $"The host {host.GetName().Name} names the plugin assembly '{name}', which could not be loaded: {exception.Message}", exception);
            }
        }

        return FromAssemblies([.. assemblies]);
    }

    internal static PluginCatalog FromCandidates(IEnumerable<PluginCandidate> candidates) => new(candidates);

    internal static PluginCatalog FromTypes(IEnumerable<Type> entryPoints, PluginOrigin origin) =>
        new(entryPoints.Select(type => Instantiate(type, origin)));

    internal static IEnumerable<Type> EntryPoints(Assembly assembly) =>
        assembly.GetCustomAttributes<PrismRagPluginAttribute>().Select(attribute => attribute.PluginType);

    internal static PluginCandidate Instantiate(Type type, PluginOrigin origin)
    {
        var assemblyName = type.Assembly.GetName().Name ?? type.Assembly.ToString();

        if (!typeof(IPrismRagPlugin).IsAssignableFrom(type) || type.IsAbstract)
        {
            throw new PluginLoadException($"{type.FullName} in {assemblyName} is named as a plugin entry point but is not a concrete {nameof(IPrismRagPlugin)}.");
        }

        if (type.GetConstructor(Type.EmptyTypes) is null)
        {
            throw new PluginLoadException($"The plugin entry point {type.FullName} in {assemblyName} needs a public constructor without parameters.");
        }

        IPrismRagPlugin plugin;
        PluginManifest? manifest;
        try
        {
            plugin = (IPrismRagPlugin)Activator.CreateInstance(type)!;
            manifest = plugin.Manifest;
        }
        catch (Exception exception) when (exception is TargetInvocationException or MemberAccessException or InvalidOperationException)
        {
            var cause = exception.InnerException ?? exception;
            throw new PluginLoadException($"The plugin entry point {type.FullName} in {assemblyName} could not be created: {cause.Message}", cause);
        }

        if (manifest is null)
        {
            throw new PluginLoadException($"The plugin entry point {type.FullName} in {assemblyName} has no manifest.");
        }

        var outcome = manifest.Validate();
        if (!outcome.IsValid)
        {
            throw new PluginLoadException(
                $"The manifest of the plugin in {assemblyName} is not valid. {string.Join(" ", outcome.Issues.Select(issue => issue.Message))}")
            {
                PluginId = manifest.Id,
            };
        }

        return new PluginCandidate(plugin, manifest, origin, assemblyName);
    }
}
