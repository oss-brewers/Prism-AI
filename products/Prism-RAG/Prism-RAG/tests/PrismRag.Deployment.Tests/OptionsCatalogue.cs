using PrismRag.Server;
using System.Collections;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using PrismRag.Abstractions.Plugins;

namespace PrismRag.Deployment.Tests;

/// <summary>One configuration key a host reads: its path, a <c>*</c> for each segment a deployment names (a list's index,
/// a dictionary's key), and where in the code it is read.</summary>
/// <param name="Key">The path, segments separated by colons, such as <c>Prism:Rag:Jobs:Queues:*:Concurrency</c>.</param>
/// <param name="Source">The options type, plugin or class that reads it.</param>
public sealed record CatalogueEntry(string Key, string Source)
{
    /// <summary>The options type the key is bound from, when a property sets it (WP-9.12): the type <see cref="Path"/> starts at.</summary>
    public Type? Root { get; init; }

    /// <summary>The properties from <see cref="Root"/> to the key's own; empty for a key that no property sets.</summary>
    public IReadOnlyList<PropertyInfo> Path { get; init; } = [];

    /// <summary>The constant that names the key whole, such as the one of <c>Prism:Rag:Host:Roles</c>; null for any other key.</summary>
    public FieldInfo? Constant { get; init; }
}

/// <summary>
/// The options catalogue (WP-9.7, NFR-PORT-005): every configuration key the hosts read, built from their assemblies, so
/// that it cannot fall behind the code. It holds the properties of each options type bound from a section (a type with a
/// <c>Section</c> constant), the settings of each plugin under <c>Prism:Rag:Plugins:Catalogue:&lt;id&gt;</c> and under the
/// <c>Options</c> of each infrastructure port it implements (its manifest's <c>OptionsType</c>), each port's
/// <c>Provider</c>, each key a constant names whole (such as <c>Prism:Rag:Host:Roles</c>), and the few keys read by name
/// without a type, listed below with the class that reads them.
/// </summary>
public sealed class OptionsCatalogue
{
    // Keys read by name, without an options type to find them by, and the keys of the framework the deployments set.
    private static readonly CatalogueEntry[] _readByName =
    [
        .. new[] { "Host", "Port", "Name", "OwnerUser", "User", "PasswordFile", "Password" }
            .Select(part => new CatalogueEntry($"Prism:Rag:Database:{part}", "PrismRag.Infrastructure.Hosting.DeploymentSettings")),
        new("Prism:Rag:ForwardedHeaders:KnownNetworks:*", "PrismRag.Api.ProxyHeaders"),
        new("Prism:Rag:ForwardedHeaders:KnownProxies:*", "PrismRag.Api.ProxyHeaders"),
        new("Prism:Rag:Host:Roles:*", "PrismRag.Infrastructure.Hosting.HostRoleOptions"),
        new("ConnectionStrings:prismrag", "PrismRag.Infrastructure.Persistence.PersistenceOptions"),
        new("ASPNETCORE_HTTP_PORTS", "ASP.NET Core"),
        new("ASPNETCORE_URLS", "ASP.NET Core"),
        new("ASPNETCORE_ENVIRONMENT", "ASP.NET Core"),
        new("DOTNET_ENVIRONMENT", ".NET hosting"),
        new("Logging:LogLevel:*", ".NET logging"),
        new("OTEL_EXPORTER_OTLP_ENDPOINT", "OpenTelemetry"),
        new("OTEL_SERVICE_NAME", "OpenTelemetry"),
        new("OTEL_RESOURCE_ATTRIBUTES", "OpenTelemetry"),
    ];

    private static readonly string[] _sectionFields = ["Section", "SectionName", "SectionPath"];

    private static readonly JsonSerializerOptions _json = new() { WriteIndented = true };

    private OptionsCatalogue(IReadOnlyList<CatalogueEntry> entries) => Entries = entries;

    /// <summary>The entries, ordered by key.</summary>
    public IReadOnlyList<CatalogueEntry> Entries { get; }

    /// <summary>The catalogue of the hosts whose assemblies sit beside the tests.</summary>
    public static OptionsCatalogue Current { get; } = Build(LoadAssemblies());

    /// <summary>Builds the catalogue of the given assemblies.</summary>
    public static OptionsCatalogue Build(IEnumerable<Assembly> assemblies)
    {
        var entries = new Dictionary<string, CatalogueEntry>(StringComparer.OrdinalIgnoreCase);
        void Add(string key, string source, Type? root = null, IReadOnlyList<PropertyInfo>? path = null, FieldInfo? constant = null)
        {
            // A key both a constant names and a property sets is described by the property.
            if (!entries.TryGetValue(key, out var known) || (known.Path.Count == 0 && path is { Count: > 0 }))
            {
                entries[key] = new CatalogueEntry(key, known?.Source ?? source) { Root = root, Path = path ?? [], Constant = constant };
            }
        }

        foreach (var entry in _readByName)
        {
            Add(entry.Key, entry.Source);
        }

        foreach (var port in PortId.Infrastructure)
        {
            Add($"Prism:Rag:Plugins:{port}:Provider", "PrismRag.Infrastructure.Plugins.PluginHost");
        }

        foreach (var assembly in assemblies)
        {
            foreach (var attribute in assembly.GetCustomAttributes<PrismRagPluginAttribute>())
            {
                var manifest = ((IPrismRagPlugin)Activator.CreateInstance(attribute.PluginType)!).Manifest;
                if (manifest.OptionsType is not { } options)
                {
                    continue;
                }

                foreach (var (key, path) in Keys(options, depth: 0))
                {
                    Add($"Prism:Rag:Plugins:Catalogue:{manifest.Id}:{key}", manifest.Id, options, path);
                    foreach (var port in manifest.Implements.Where(port => port.IsInfrastructure))
                    {
                        Add($"Prism:Rag:Plugins:{port}:Options:{key}", manifest.Id, options, path);
                    }
                }
            }

            foreach (var type in Types(assembly))
            {
                foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
                    .Where(field => field.IsLiteral && field.FieldType == typeof(string)))
                {
                    var value = (string)field.GetRawConstantValue()!;
                    var isSection = _sectionFields.Contains(field.Name, StringComparer.Ordinal) && !(type.IsAbstract && type.IsSealed);
                    if (isSection && (value.StartsWith("Prism:Rag:", StringComparison.Ordinal) || type.Name.EndsWith("Options", StringComparison.Ordinal)))
                    {
                        foreach (var (key, path) in Keys(type, depth: 0))
                        {
                            Add($"{value}:{key}", type.FullName!, type, path);
                        }
                    }
                    else if (value.StartsWith("Prism:Rag:", StringComparison.Ordinal) && !value.Contains(' ', StringComparison.Ordinal))
                    {
                        Add(value, type.FullName!, constant: field);
                    }
                }
            }
        }

        // A constant that names a section (Prism:Rag:Database) is not a key of its own, unless it is a list as well as a value.
        var sections = entries.Keys
            .Where(key => entries.Keys.Any(other => other.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase) && !string.Equals(other, key + ":*", StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        foreach (var section in sections)
        {
            entries.Remove(section);
        }

        return new OptionsCatalogue([.. entries.Values.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>The entry an environment variable sets, such as <c>Prism__Rag__Jobs__Queues__ingestion__Concurrency</c>; null when none does.</summary>
    public CatalogueEntry? Find(string variable)
    {
        var segments = variable.Replace("__", ":", StringComparison.Ordinal).Split(':');
        return Entries.FirstOrDefault(entry => Matches(entry.Key.Split(':'), segments));
    }

    /// <summary>The catalogue as the JSON document <c>./build.ps1 deploy-assets</c> writes for operators.</summary>
    public string ToJson() => JsonSerializer.Serialize(new { keys = Entries.Select(entry => new { key = entry.Key, source = entry.Source }) }, _json);

    private static bool Matches(string[] pattern, string[] segments) =>
        pattern.Length == segments.Length
        && pattern.Zip(segments).All(pair => pair.First == "*" ? pair.Second.Length > 0 : string.Equals(pair.First, pair.Second, StringComparison.OrdinalIgnoreCase));

    // The keys under a section bound to the type, each with the properties that lead to it: a property of a simple type is
    // a key; a list or a dictionary adds a segment for its index or key; any other type adds its own properties.
    private static IEnumerable<(string Key, PropertyInfo[] Path)> Keys(Type type, int depth)
    {
        if (depth > 6)
        {
            yield break;
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.GetIndexParameters().Length == 0 && property.CanRead))
        {
            var name = property.GetCustomAttribute<ConfigurationKeyNameAttribute>()?.Name ?? property.Name;
            var propertyType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (IsSimple(propertyType))
            {
                if (property.CanWrite)
                {
                    yield return (name, [property]);
                }

                continue;
            }

            if (ElementType(propertyType) is { } element)
            {
                var inner = Nullable.GetUnderlyingType(element) ?? element;
                if (IsSimple(inner))
                {
                    yield return ($"{name}:*", [property]);
                }
                else
                {
                    foreach (var (key, path) in Keys(inner, depth + 1))
                    {
                        yield return ($"{name}:*:{key}", [property, .. path]);
                    }
                }

                continue;
            }

            if (propertyType.IsClass && propertyType != type && propertyType.Namespace?.StartsWith("PrismRag", StringComparison.Ordinal) == true)
            {
                foreach (var (key, path) in Keys(propertyType, depth + 1))
                {
                    yield return ($"{name}:{key}", [property, .. path]);
                }
            }
        }
    }

    /// <summary>Whether the configuration binder sets a value of the type from one string.</summary>
    public static bool IsSimple(Type type) =>
        type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(TimeSpan)
        || type == typeof(Uri) || type == typeof(Guid) || type == typeof(DateTimeOffset) || type == typeof(DateTime) || type == typeof(Version);

    /// <summary>The type of a list's items or a dictionary's values; null for anything else.</summary>
    public static Type? ElementType(Type type)
    {
        if (type.IsArray)
        {
            return type.GetElementType();
        }

        if (!typeof(IEnumerable).IsAssignableFrom(type) || type == typeof(string))
        {
            return null;
        }

        var candidates = type.GetInterfaces().Prepend(type).Where(candidate => candidate.IsGenericType).ToArray();
        var dictionary = candidates.FirstOrDefault(candidate => candidate.GetGenericTypeDefinition() is var definition && (definition == typeof(IDictionary<,>) || definition == typeof(IReadOnlyDictionary<,>)));
        var sequence = candidates.FirstOrDefault(candidate => candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        return (dictionary ?? sequence)?.GetGenericArguments()[^1];
    }

    private static IEnumerable<Type> Types(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.OfType<Type>();
        }
    }

    /// <summary>Every PrismRag assembly beside the tests: the hosts', their modules' and their plugins'.</summary>
    internal static IEnumerable<Assembly> LoadAssemblies() =>
        Directory.EnumerateFiles(AppContext.BaseDirectory, "PrismRag.*.dll")
            .Where(path => !Path.GetFileName(path).StartsWith("PrismRag.Deployment.Tests", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(path => Assembly.Load(AssemblyName.GetAssemblyName(path)))
            .ToArray();
}
