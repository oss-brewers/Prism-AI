using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Plugins;

namespace PrismRag.Infrastructure.ParserHosting;

/// <summary>Registers the parser host pool and the choice of where a parser runs.</summary>
public static class ParserHostingServiceCollectionExtensions
{
    /// <summary>
    /// Registers the options (<c>Prism:Rag:ParserHost</c>), the pool, which starts no process before a parser that runs
    /// in the parser host is used, the tracker of inputs that made a process fail, <see cref="ParserExecution"/>, and the
    /// health check <c>parser-host</c>, which is degraded while no process can be started.
    /// </summary>
    public static IServiceCollection AddParserHosting(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(ParserExecution)))
        {
            return services;
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(configuration.GetSection(ParserHostOptions.Section).Get<ParserHostOptions>() ?? new ParserHostOptions());
        services.TryAddSingleton<PoisonInputTracker>();
        services.TryAddSingleton<IParserHostChildFactory>(provider => new ParserHostProcessFactory(
            () => ParserHostLaunchSettings.Create(
                provider.GetRequiredService<ParserHostOptions>(),
                provider.GetRequiredService<IConfiguration>(),
                provider.GetRequiredService<IHostEnvironment>(),
                provider.GetService<PluginRegistry>(),
                provider.GetServices<IDocumentParser>(),
                new ParserHostLocation(AppContext.BaseDirectory, Environment.ProcessPath, Environment.GetEnvironmentVariable("DOTNET_HOST_PATH"))),
            provider.GetRequiredService<ParserHostOptions>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<ParserHostProcess>>()));
        services.TryAddSingleton<ParserHostPool>();
        services.AddSingleton<ParserExecution>();
        services.AddHealthChecks().AddCheck<ParserHostHealthCheck>(ParserHostHealthCheck.Name, HealthStatus.Degraded, tags: ["parser-host"]);
        return services;
    }
}

/// <summary>Where the parser host is looked for: this host's folder, its own process, and the .NET host that runs it.</summary>
/// <param name="BaseDirectory">The folder of this host.</param>
/// <param name="ProcessPath">The program of this process.</param>
/// <param name="DotnetHostPath">The .NET host, when the environment names it.</param>
public sealed record ParserHostLocation(string BaseDirectory, string? ProcessPath, string? DotnetHostPath);

/// <summary>The launch of the parser host: which program, and the settings it is given in its environment.</summary>
public static class ParserHostLaunchSettings
{
    /// <summary>
    /// The launch. The child is given the runtime's hard heap limit, the environment name, the limits it enforces, the
    /// plugins to load with their settings and the dynamic plugin folder and allow-list, and the log levels; nothing else
    /// of the worker's settings reaches it.
    /// </summary>
    public static ParserHostLaunch Create(
        ParserHostOptions options,
        IConfiguration configuration,
        IHostEnvironment environment,
        PluginRegistry? registry,
        IEnumerable<IDocumentParser> parsers,
        ParserHostLocation location)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(parsers);
        ArgumentNullException.ThrowIfNull(location);

        var (fileName, arguments) = ParserHostLaunch.Locate(options.ExecutablePath, location.BaseDirectory, location.ProcessPath, location.DotnetHostPath);
        IReadOnlyList<string> plugins = options.Plugins.Count > 0 ? [.. options.Plugins] : ChildPlugins(registry, parsers);
        var load = PluginLoadOptions.FromConfiguration(configuration);
        var heapLimit = (long)options.MemoryLimitMegabytes * 1024 * 1024 * 3 / 4;
        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DOTNET_GCHeapHardLimit"] = "0x" + heapLimit.ToString("X", CultureInfo.InvariantCulture),
            ["DOTNET_gcServer"] = "0",
            ["DOTNET_ENVIRONMENT"] = environment.EnvironmentName,
            [Variable($"{ParserHostOptions.Section}:{nameof(ParserHostOptions.MaximumPages)}")] = options.MaximumPages.ToString(CultureInfo.InvariantCulture),
            [Variable($"{ParserHostOptions.Section}:{nameof(ParserHostOptions.MaximumPixelsPerPage)}")] = options.MaximumPixelsPerPage.ToString(CultureInfo.InvariantCulture),
        };

        for (var index = 0; index < plugins.Count; index++)
        {
            variables[Variable($"{PluginLoadOptions.SectionPath}:{nameof(PluginLoadOptions.Enabled)}:{index}")] = plugins[index];
        }

        if (load.DynamicDirectory is { } dynamic)
        {
            variables[Variable($"{PluginLoadOptions.SectionPath}:{nameof(PluginLoadOptions.DynamicDirectory)}")] = Path.GetFullPath(dynamic, environment.ContentRootPath);
        }

        for (var index = 0; index < load.AllowList.Count; index++)
        {
            variables[Variable($"{PluginLoadOptions.SectionPath}:{nameof(PluginLoadOptions.AllowList)}:{index}")] = load.AllowList[index];
        }

        foreach (var section in plugins.Select(plugin => $"{PluginHost.PluginsSection}:Catalogue:{plugin}").Append("Logging:LogLevel"))
        {
            foreach (var (key, value) in configuration.GetSection(section).AsEnumerable())
            {
                if (value is not null)
                {
                    variables[Variable(key)] = value;
                }
            }
        }

        return new ParserHostLaunch(fileName, arguments, variables) { WorkingDirectory = location.BaseDirectory };
    }

    /// <summary>
    /// The plugins the child loads: those that registered a parser that runs in the parser host or a layout analyser, and
    /// every plugin they require, in the order they were registered.
    /// </summary>
    public static IReadOnlyList<string> ChildPlugins(PluginRegistry? registry, IEnumerable<IDocumentParser> parsers)
    {
        ArgumentNullException.ThrowIfNull(parsers);
        if (registry is null)
        {
            return [];
        }

        var isolated = parsers.Where(parser => parser.Descriptor.Isolation == IsolationMode.ParserHost).Select(parser => parser.GetType()).ToHashSet();
        var wanted = new List<string>();
        var pending = new Queue<string>(registry.Registrations
            .Where(registration => (registration.Port == PortId.DocumentParser && isolated.Contains(registration.ImplementationType)) || registration.Port == PortId.LayoutAnalyzer)
            .Select(registration => registration.PluginId));
        while (pending.TryDequeue(out var plugin))
        {
            if (wanted.Contains(plugin, StringComparer.Ordinal))
            {
                continue;
            }

            wanted.Add(plugin);
            foreach (var required in registry.Find(plugin)?.Manifest.RequiresPlugins ?? [])
            {
                pending.Enqueue(required);
            }
        }

        return wanted;
    }

    private static string Variable(string key) => key.Replace(":", "__", StringComparison.Ordinal);
}

/// <summary>
/// Where a parser runs (design document 05, section 5.2): one that asks for the parser host is given as an
/// <see cref="OutOfProcessParser"/>, one per parser; any other runs as it is, a remote one making its own calls.
/// </summary>
/// <param name="services">Where the pool, the blob store and the tracker come from, when a parser first needs them.</param>
public sealed class ParserExecution(IServiceProvider services)
{
    private readonly ConcurrentDictionary<string, IDocumentParser> _isolated = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IThumbnailRenderer> _isolatedRenderers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IPageRenderer> _isolatedPageRenderers = new(StringComparer.Ordinal);

    /// <summary>The page renderer to call for this one: one that asks for the parser host runs there.</summary>
    public IPageRenderer For(IPageRenderer renderer)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        return renderer.Descriptor.Isolation == IsolationMode.ParserHost
            ? _isolatedPageRenderers.GetOrAdd(renderer.Descriptor.Id, _ => new OutOfProcessPageRenderer(
                renderer,
                services.GetRequiredService<ParserHostPool>(),
                services.GetRequiredService<PoisonInputTracker>(),
                services.GetRequiredService<ParserHostOptions>()))
            : renderer;
    }

    /// <summary>The renderer to call for this one: one that asks for the parser host runs there.</summary>
    public IThumbnailRenderer For(IThumbnailRenderer renderer)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        return renderer.Descriptor.Isolation == IsolationMode.ParserHost
            ? _isolatedRenderers.GetOrAdd(renderer.Descriptor.Id, _ => new OutOfProcessThumbnailRenderer(
                renderer,
                services.GetRequiredService<ParserHostPool>(),
                services.GetRequiredService<PoisonInputTracker>(),
                services.GetRequiredService<ParserHostOptions>()))
            : renderer;
    }

    /// <summary>The parser to call for this one.</summary>
    public IDocumentParser For(IDocumentParser parser)
    {
        ArgumentNullException.ThrowIfNull(parser);
        return parser.Descriptor.Isolation == IsolationMode.ParserHost
            ? _isolated.GetOrAdd(parser.Descriptor.Id, _ => new OutOfProcessParser(
                parser,
                services.GetRequiredService<ParserHostPool>(),
                services.GetRequiredService<IBlobStore>(),
                services.GetRequiredService<PoisonInputTracker>(),
                services.GetRequiredService<ParserHostOptions>()))
            : parser;
    }
}

/// <summary>Degraded while no parser host process can be started; healthy otherwise, including before the first is needed.</summary>
/// <param name="pool">The pool.</param>
internal sealed class ParserHostHealthCheck(ParserHostPool pool) : IHealthCheck
{
    public const string Name = "parser-host";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var health = pool.Health;
        return Task.FromResult(health.LastStartFailure is { } failure
            ? new HealthCheckResult(context.Registration.FailureStatus, $"No parser host process can be started: {failure}")
            : HealthCheckResult.Healthy(string.Create(CultureInfo.InvariantCulture, $"{health.Running} of at most {health.Size} parser host processes are running.")));
    }
}
