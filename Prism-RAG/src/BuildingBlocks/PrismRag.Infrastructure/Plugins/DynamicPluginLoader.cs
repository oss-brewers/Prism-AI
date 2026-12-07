using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

namespace PrismRag.Infrastructure.Plugins;

/// <summary>
/// Loads a plugin from the dynamic plugin folder. The folder holds one sub-folder per plugin id, with a
/// <c>plugin.json</c> that names the entry assembly. The assembly is loaded only when its SHA-256 is on the
/// allow-list, because a plugin runs with the full trust of the host; so is every other file the plugin loads from its
/// folder, a dependency's assembly or a native library (WP-9.10, NFR-SEC-014). An assembly the host has is taken from the
/// host and needs no hash.
/// </summary>
public sealed class DynamicPluginLoader
{
    /// <summary>The name of the file that describes a dynamically loaded plugin.</summary>
    public const string ManifestFileName = "plugin.json";

    private const string AllowListSetting = $"{PluginLoadOptions.SectionPath}:{nameof(PluginLoadOptions.AllowList)}";
    private const string DirectorySetting = $"{PluginLoadOptions.SectionPath}:{nameof(PluginLoadOptions.DynamicDirectory)}";

    private readonly string? _directory;
    private readonly HashSet<string> _allowList;

    /// <summary>Creates a loader.</summary>
    /// <param name="directory">The dynamic plugin folder, or null when dynamic loading is switched off.</param>
    /// <param name="allowList">The SHA-256 hashes, in hexadecimal, of the assemblies that may be loaded.</param>
    public DynamicPluginLoader(string? directory, IEnumerable<string> allowList)
    {
        ArgumentNullException.ThrowIfNull(allowList);
        _directory = string.IsNullOrWhiteSpace(directory) ? null : Path.GetFullPath(directory);
        _allowList = new HashSet<string>(allowList, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>True when a dynamic plugin folder is configured.</summary>
    public bool IsEnabled => _directory is not null;

    /// <summary>Loads the plugin with the given id.</summary>
    /// <exception cref="PluginLoadException">
    /// Dynamic loading is off, the plugin folder or its description is missing or malformed, the assembly is
    /// not on the allow-list, or the assembly does not hold the plugin it claims to.
    /// </exception>
    public PluginCandidate Load(string pluginId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);

        if (_directory is null)
        {
            throw new PluginLoadException(
                $"The plugin '{pluginId}' is not compiled into this host, and dynamic loading is switched off. Set '{DirectorySetting}' to load plugins from disk.")
            {
                PluginId = pluginId,
                Setting = DirectorySetting,
            };
        }

        var folder = Path.Combine(_directory, pluginId);
        var assemblyPath = ReadEntryAssemblyPath(pluginId, folder);
        var bytes = File.ReadAllBytes(assemblyPath);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));

        if (!_allowList.Contains(hash))
        {
            throw new PluginLoadException(
                $"The assembly of the plugin '{pluginId}' ({Path.GetFileName(assemblyPath)}) is not on the allow-list, so it was not loaded. " +
                $"Its SHA-256 is {hash}; add that to '{AllowListSetting}' only if you trust the plugin.")
            {
                PluginId = pluginId,
                Setting = AllowListSetting,
            };
        }

        // The bytes that were hashed are the bytes that are loaded, so the file cannot be swapped in between.
        Assembly assembly;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            assembly = new PluginLoadContext(pluginId, assemblyPath, _allowList).LoadFromStream(stream);
        }
        catch (BadImageFormatException exception)
        {
            throw new PluginLoadException($"The assembly of the plugin '{pluginId}' is not a .NET assembly: {exception.Message}", exception) { PluginId = pluginId };
        }

        var entryPoints = PluginCatalog.EntryPoints(assembly).ToArray();
        if (entryPoints.Length == 0)
        {
            throw new PluginLoadException($"The assembly of the plugin '{pluginId}' declares no plugin entry point.") { PluginId = pluginId };
        }

        var candidates = entryPoints.Select(type => PluginCatalog.Instantiate(type, PluginOrigin.Dynamic)).ToArray();
        return Array.Find(candidates, candidate => candidate.Manifest.Id == pluginId)
            ?? throw new PluginLoadException(
                $"The folder '{pluginId}' holds the plugin '{candidates[0].Manifest.Id}'. The folder name, the id in {ManifestFileName} and the id of the plugin must agree.")
            {
                PluginId = pluginId,
            };
    }

    private static string ReadEntryAssemblyPath(string pluginId, string folder)
    {
        var manifestPath = Path.Combine(folder, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            throw new PluginLoadException(
                $"The plugin '{pluginId}' is not compiled into this host and was not found on disk: there is no {ManifestFileName} in '{folder}'.")
            {
                PluginId = pluginId,
            };
        }

        string? id;
        string? assemblyFile;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = document.RootElement;
            id = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String
                ? idElement.GetString()
                : null;
            assemblyFile = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("assembly", out var assemblyElement) && assemblyElement.ValueKind == JsonValueKind.String
                ? assemblyElement.GetString()
                : null;
        }
        catch (JsonException exception)
        {
            throw new PluginLoadException($"The file '{manifestPath}' is not valid JSON: {exception.Message}", exception) { PluginId = pluginId };
        }

        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(assemblyFile))
        {
            throw new PluginLoadException(
                $"The file '{manifestPath}' must be a JSON object with the text properties 'id' and 'assembly', for example {{\"id\":\"{pluginId}\",\"assembly\":\"My.Plugin.dll\"}}.")
            {
                PluginId = pluginId,
            };
        }

        if (id != pluginId)
        {
            throw new PluginLoadException($"The file '{manifestPath}' is for the plugin '{id}', but it lies in the folder of '{pluginId}'.") { PluginId = pluginId };
        }

        if (assemblyFile != Path.GetFileName(assemblyFile))
        {
            throw new PluginLoadException($"The file '{manifestPath}' must name its assembly by file name alone, without a path.") { PluginId = pluginId };
        }

        var assemblyPath = Path.Combine(folder, assemblyFile);
        return File.Exists(assemblyPath)
            ? assemblyPath
            : throw new PluginLoadException($"The file '{manifestPath}' names the assembly '{assemblyFile}', which is not in that folder.") { PluginId = pluginId };
    }

    /// <summary>Refuses a file of a plugin's folder whose SHA-256 is not on the allow-list, naming the file and its hash.</summary>
    /// <exception cref="PluginLoadException">The file is not on the allow-list.</exception>
    public static void EnsureAllowed(string pluginId, string path, byte[] bytes, IReadOnlySet<string> allowList)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(allowList);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!allowList.Contains(hash))
        {
            throw new PluginLoadException(
                $"The plugin '{pluginId}' loads {Path.GetFileName(path)} from its folder, which is not on the allow-list, so it was not loaded. " +
                $"Its SHA-256 is {hash}; add that to '{AllowListSetting}' only if you trust the file.")
            {
                PluginId = pluginId,
                Setting = AllowListSetting,
            };
        }
    }

    /// <summary>
    /// The load context of one dynamically loaded plugin. An assembly the host has is taken from the host, so
    /// that the contract types are the same types on both sides; anything else comes from the plugin's folder, and only
    /// when its hash is on the allow-list.
    /// </summary>
    private sealed class PluginLoadContext(string pluginId, string entryAssemblyPath, HashSet<string> allowList)
        : AssemblyLoadContext($"PrismRag.Plugin.{pluginId}", isCollectible: false)
    {
        private readonly AssemblyDependencyResolver _resolver = new(entryAssemblyPath);

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            try
            {
                return Default.LoadFromAssemblyName(assemblyName);
            }
            catch (Exception exception) when (exception is FileNotFoundException or FileLoadException)
            {
                var path = _resolver.ResolveAssemblyToPath(assemblyName);
                if (path is null)
                {
                    return null;
                }

                // Read into memory, like the entry assembly, so that the bytes hashed are the bytes loaded and the files of
                // a plugin are never held open.
                var bytes = File.ReadAllBytes(path);
                EnsureAllowed(pluginId, path, bytes, allowList);
                using var stream = new MemoryStream(bytes, writable: false);
                return LoadFromStream(stream);
            }
        }

        protected override nint LoadUnmanagedDll(string unmanagedDllName)
        {
            var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            if (path is null)
            {
                return nint.Zero;
            }

            // A native library is loaded from its file, which the operator keeps read-only to the host (see the hardening
            // guide), so that the file hashed is the file loaded.
            EnsureAllowed(pluginId, path, File.ReadAllBytes(path), allowList);
            return LoadUnmanagedDllFromPath(path);
        }
    }
}
