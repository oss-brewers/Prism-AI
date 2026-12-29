using System.Reflection;
using System.Runtime.Loader;
using Prism.Studio.Extensions;

namespace Prism.Studio.Host;

/// <summary>The extension packages a deployment loads (T12.2; STU-EXT-1 to STU-EXT-4; L01, section 8): each assembly that <c>Prism:Studio:Plugins</c>
/// names, by its name when it is among the host's dependencies or by the path of its file (relative to the host's folder), and every
/// <see cref="IStudioPlugin"/> in it, made with its parameterless constructor and registered once, in every role: its node types join the catalogue
/// where designs are drawn and the runtime where flows run, its tool sources and guardrails the catalogue and the runtime, its chat platforms the
/// channels, its templates the gallery.</summary>
internal static class StudioPlugins
{
    /// <summary>The configuration's section: a list of assembly names or paths.</summary>
    public const string Section = "Prism:Studio:Plugins";

    /// <summary>The plugins configuration names. Throws <see cref="StudioConfigurationException"/>, naming each key, when one cannot be loaded.</summary>
    public static IReadOnlyList<IStudioPlugin> Load(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var plugins = new List<IStudioPlugin>();
        var problems = new List<string>();
        foreach (var entry in configuration.GetSection(Section).GetChildren().Where(c => !string.IsNullOrWhiteSpace(c.Value)))
        {
            var key = $"{Section}:{entry.Key}";
            Assembly assembly;
            try
            {
                assembly = entry.Value!.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                    ? AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(entry.Value, AppContext.BaseDirectory))
                    : Assembly.Load(new AssemblyName(entry.Value));
            }
            catch (Exception exception) when (exception is FileNotFoundException or FileLoadException or BadImageFormatException or ArgumentException)
            {
                problems.Add($"'{key}' names '{entry.Value}', which the host cannot load: {exception.Message}");
                continue;
            }

            var found = assembly.GetExportedTypes()
                .Where(t => typeof(IStudioPlugin).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false } && t.GetConstructor(Type.EmptyTypes) is not null)
                .OrderBy(t => t.FullName, StringComparer.Ordinal)
                .Select(t => (IStudioPlugin)Activator.CreateInstance(t)!)
                .ToList();
            if (found.Count == 0)
            {
                problems.Add($"'{key}' names '{entry.Value}', which has no public IStudioPlugin with a parameterless constructor.");
            }

            plugins.AddRange(found.Where(p => plugins.All(q => q.Id != p.Id)));
        }

        return problems.Count > 0 ? throw new StudioConfigurationException(problems) : plugins;
    }

    /// <summary>Registers the plugins.</summary>
    public static void Add(IServiceCollection services, IReadOnlyList<IStudioPlugin> plugins)
    {
        var builder = new StudioPluginBuilder(services);
        foreach (var plugin in plugins)
        {
            plugin.Register(builder);
        }
    }
}
