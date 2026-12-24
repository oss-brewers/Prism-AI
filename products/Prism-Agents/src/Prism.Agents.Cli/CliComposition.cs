using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Prism.Agents.Stores.PostgreSql;

namespace Prism.Agents.Cli;

/// <summary>Finds a host's composition (WP-8.5): the one public type of the host's assembly that implements <see cref="IPrismAgentsComposition"/>.</summary>
internal interface ICompositionLoader
{
    /// <summary>Loads the composition.</summary>
    /// <param name="path">The host's built assembly.</param>
    /// <param name="typeName">The type, by its full or short name, where the assembly has several; null otherwise.</param>
    /// <returns>A new instance of it.</returns>
    /// <exception cref="CliUsageException">No such assembly, no such type, or several types and no name.</exception>
    IPrismAgentsComposition Load(string path, string? typeName);
}

/// <summary>Loads a host's assembly as a plug-in: in a load context of its own that resolves the host's dependencies from its own output folder
/// (its <c>.deps.json</c>), and shares with the tool every assembly the tool carries, Prism-Agents' among them, so that the host's composition and
/// the tool agree on every type. Design 01, section 3, rule 9, bans loading code outside the places that own it: the tool owns this one, and loads
/// only the assembly that the operator names.</summary>
internal sealed class AssemblyCompositionLoader : ICompositionLoader
{
    public IPrismAgentsComposition Load(string path, string? typeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            throw new CliUsageException($"The host's assembly '{path}' does not exist. '--host' names the built assembly of the host, such as bin/Release/net11.0/MyHost.dll.");
        }

        var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => !a.IsDynamic && string.Equals(a.Location, full, StringComparison.OrdinalIgnoreCase))
            ?? LoadHost(full);
        return Create(assembly, typeName);
    }

    /// <summary>The composition of an assembly already loaded.</summary>
    internal static IPrismAgentsComposition Create(Assembly assembly, string? typeName)
    {
        var types = assembly.GetExportedTypes()
            .Where(t => typeof(IPrismAgentsComposition).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false } && t.GetConstructor(Type.EmptyTypes) is not null)
            .Where(t => typeName is null || string.Equals(t.FullName, typeName, StringComparison.Ordinal) || string.Equals(t.Name, typeName, StringComparison.Ordinal))
            .ToList();
        var name = assembly.GetName().Name;
        return types.Count switch
        {
            1 => (IPrismAgentsComposition)Activator.CreateInstance(types[0])!,
            0 => throw new CliUsageException(typeName is null
                ? $"The assembly '{name}' has no public type that implements IPrismAgentsComposition with a parameterless constructor. The host puts its composition of Prism-Agents in one, and calls it from its own start."
                : $"The assembly '{name}' has no public composition named '{typeName}'."),
            _ => throw new CliUsageException($"The assembly '{name}' has {types.Count} compositions: {string.Join(", ", types.Select(t => t.FullName))}. Name one with --host-type."),
        };
    }

#pragma warning disable RS0030 // The tool loads the host's assembly that the operator names (design 01, section 3, rule 9: the place that owns it).
    private static Assembly LoadHost(string path) => new HostLoadContext(path).LoadFromAssemblyPath(path);
#pragma warning restore RS0030

    private sealed class HostLoadContext(string path) : AssemblyLoadContext("prism-agents-host")
    {
        private readonly AssemblyDependencyResolver _resolver = new(path);

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // What the tool carries is shared: the host's composition then registers the very types that the tool resolves.
            try
            {
                return Default.LoadFromAssemblyName(assemblyName);
            }
            catch (FileNotFoundException)
            {
            }

#pragma warning disable RS0030 // A dependency of the host's assembly, from the host's own output folder.
            return _resolver.ResolveAssemblyToPath(assemblyName) is { } dependency ? LoadFromAssemblyPath(dependency) : null;
#pragma warning restore RS0030
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName) =>
            _resolver.ResolveUnmanagedDllToPath(unmanagedDllName) is { } library ? LoadUnmanagedDllFromPath(library) : IntPtr.Zero;
    }
}

/// <summary>A container composed as a host composes its own, for the commands that need what only the host knows (WP-8.5): the configuration
/// from JSON files and the environment, as <c>config explain</c> reads it; <c>AddPrismAgents</c>; the host's composition, named by <c>--host</c>
/// or <c>PRISM_AGENTS_HOST</c>; and the PostgreSQL stores, where the configuration or <c>--connection</c> names a database and the composition
/// did not register them. Nothing in it is started: no run host, no hosted service, no schema check.</summary>
internal sealed class ComposedServices : IAsyncDisposable
{
    /// <summary>The environment variable that names the host's assembly when <c>--host</c> is not given.</summary>
    public const string HostVariable = "PRISM_AGENTS_HOST";

    private readonly ServiceProvider _provider;

    private ComposedServices(ServiceProvider provider, string? hostName)
    {
        _provider = provider;
        HostName = hostName;
    }

    /// <summary>The options of every command that composes a container.</summary>
    public static IReadOnlyList<CliOption> Options { get; } =
    [
        new("host", $"The host's built assembly, whose IPrismAgentsComposition the tool runs; the environment variable {HostVariable} when not given."),
        new("host-type", "The composition's type, where the host's assembly has several."),
        new("config", "A JSON configuration file, such as appsettings.json; may be repeated, the later file winning.", Repeatable: true),
        new("environment", "The host's environment, which some rules depend on; Production when not given."),
        new("no-environment-variables", "Leaves the environment variables out of the configuration.", TakesValue: false),
        new("connection", "The application role's connection string, in place of Prism:Agents:Stores:PostgreSql:ConnectionString."),
        new("allow-insecure-transport", "Connects without TLS, for a database on the same host only.", TakesValue: false),
    ];

    /// <summary>The services.</summary>
    public IServiceProvider Services => _provider;

    /// <summary>The host's assembly, by name, where a composition was loaded; null otherwise.</summary>
    public string? HostName { get; }

    /// <summary>Composes the container.</summary>
    /// <param name="host">The tool.</param>
    /// <param name="arguments">The command's options.</param>
    /// <param name="requireHost">Why the command needs the host's composition; null when it can go without.</param>
    /// <param name="configure">What the command adds after the host's composition, such as the tenant it acts in.</param>
    /// <exception cref="CliUsageException">The host is needed and not named, or a file is missing.</exception>
    public static ComposedServices Create(CliHost host, CliArguments arguments, string? requireHost = null, Action<PrismAgentsBuilder>? configure = null)
    {
        var composition = Composition(host, arguments, requireHost);
        var configuration = Configuration(host, arguments);
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IHostEnvironment>(Environment(arguments));
        services.AddSingleton(host.Time);
        // A host has logging, and its composition's services may ask for a logger (Prism Gateway's start-up check does): the tool gives them
        // one that writes nothing, so that its own output stays the command's (WP-9.7, found by running eval on the reference host).
        services.AddLogging();
        var agents = services.AddPrismAgents(configuration);
        composition?.Compose(agents, configuration);
        if (configuration.GetSection(PostgreSqlStoreOptions.SectionName).Exists() && !services.Any(d => d.ServiceType == typeof(PostgreSqlStores)))
        {
            agents.AddPostgreSqlStores(configuration);
        }

        configure?.Invoke(agents);

        return new ComposedServices(services.BuildServiceProvider(), composition?.GetType().Assembly.GetName().Name);
    }

    /// <summary>The host's composition, named by <c>--host</c> or <see cref="HostVariable"/>; null when neither names one and the command can go
    /// without (WP-8.7 shares it with <c>eval</c>, which composes a test host).</summary>
    /// <exception cref="CliUsageException">The host is needed and not named, or cannot be loaded.</exception>
    public static IPrismAgentsComposition? Composition(CliHost host, CliArguments arguments, string? requireHost)
    {
        var path = arguments.Value("host") ?? (host.Environment.TryGetValue(HostVariable, out var variable) && !string.IsNullOrWhiteSpace(variable) ? variable : null);
        if (path is null && requireHost is not null)
        {
            throw new CliUsageException($"'--host' is required: {requireHost}. It may also be given in the environment variable {HostVariable}.");
        }

        return path is null ? null : host.Loader.Load(path, arguments.Value("host-type"));
    }

    /// <summary>The configuration a host's composition reads: the <c>--config</c> files, the environment, and <c>--connection</c>.</summary>
    /// <exception cref="CliUsageException">A file is missing.</exception>
    public static IConfiguration Configuration(CliHost host, CliArguments arguments)
    {
        var values = new List<Dictionary<string, string?>>();
        values.AddRange(arguments.Values("config").Select(ConfigExplainCommand.ReadJson));
        if (!arguments.Has("no-environment-variables"))
        {
            values.Add(host.Environment.Where(e => e.Key.Contains("__", StringComparison.Ordinal))
                .ToDictionary(e => e.Key.Replace("__", ":", StringComparison.Ordinal), e => e.Value, StringComparer.OrdinalIgnoreCase));
        }

        var overrides = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (arguments.Value("connection") is { } connection)
        {
            overrides[PostgreSqlStoreOptions.SectionName + ":ConnectionString"] = connection;
        }

        if (arguments.Has("allow-insecure-transport"))
        {
            overrides[PostgreSqlStoreOptions.SectionName + ":AllowInsecureTransport"] = "true";
        }

        values.Add(overrides);
        var builder = new ConfigurationBuilder();
        foreach (var set in values)
        {
            builder.AddInMemoryCollection(set);
        }

        return builder.Build();
    }

    /// <summary>The host's environment, named by <c>--environment</c>; Production when not given.</summary>
    public static IHostEnvironment Environment(CliArguments arguments) => new ToolEnvironment(arguments.Value("environment") ?? Environments.Production);

    public ValueTask DisposeAsync() => _provider.DisposeAsync();

    private sealed class ToolEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "prism-agents";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
