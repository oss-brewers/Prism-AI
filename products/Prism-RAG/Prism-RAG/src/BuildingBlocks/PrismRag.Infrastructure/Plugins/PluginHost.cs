using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Plugins;

namespace PrismRag.Infrastructure.Plugins;

/// <summary>
/// Loads the plugins a host is configured with. For every enabled plugin it resolves the plugin, checks
/// the contract version and the plugins it requires, binds and validates its settings, and lets it register.
/// Anything that is wrong stops the host with a message that names the plugin and the setting.
/// </summary>
public static class PluginHost
{
    /// <summary>The section that holds the settings of the plugins.</summary>
    public const string PluginsSection = "Prism:Rag:Plugins";

    private const string EnabledSetting = $"{PluginLoadOptions.SectionPath}:{nameof(PluginLoadOptions.Enabled)}";

    // The ports that mention Agent Framework types are registered through extension methods of the agent
    // contract assembly, which this assembly does not reference. They are recognised by the service type.
    private static readonly Dictionary<string, PortId> _agentPorts = new(StringComparer.Ordinal)
    {
        ["PrismRag.Abstractions.Agents.IAgentToolProvider"] = PortId.AgentTool,

        // A provider of Prism Gateway (C2.3), for a kind of model the gateway does not ship, such as the HTTP reranking client.
        ["Prism.Gateway.Providers.IModelProvider"] = PortId.GatewayProvider,

        // The tools of MCP servers (WP-6.9) are made per server the workspace registered, not by a provider of its own.
        ["PrismRag.AI.Agents.IMcpToolSource"] = PortId.AgentTool,
        ["PrismRag.Abstractions.Agents.IWorkflowNodeFactory"] = PortId.WorkflowNode,
        ["PrismRag.Abstractions.Agents.IContextProviderFactory"] = PortId.ContextProvider,

        // A content scanner (FR-FILE-008, WP-9.10) is a service of the plugin's; every one enabled scans each upload.
        ["PrismRag.Abstractions.Security.IContentScanner"] = PortId.ContentScanner,

        // A protocol adapter (WP-10.6) maps the routes of its surface through an endpoint module of its own.
        ["PrismRag.Infrastructure.Api.IEndpointModule"] = PortId.ProtocolAdapter,
    };

    /// <summary>Loads the enabled plugins into the service collection and returns the registry that describes them.</summary>
    /// <param name="services">The service collection of the host.</param>
    /// <param name="configuration">The configuration of the host.</param>
    /// <param name="environment">The environment of the host.</param>
    /// <param name="catalog">The plugins compiled into the host.</param>
    /// <param name="options">Which plugins to load.</param>
    /// <param name="hostContractVersion">The contract version the host implements.</param>
    /// <exception cref="PluginLoadException">A plugin cannot be loaded as configured.</exception>
    public static PluginRegistry Load(
        IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        PluginCatalog catalog,
        PluginLoadOptions options,
        string hostContractVersion = ContractVersion.Current)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(options);

        var outcome = options.Validate();
        if (!outcome.IsValid)
        {
            var first = outcome.Issues[0];
            throw new PluginLoadException($"The setting '{first.Field}' is not valid. {string.Join(" ", outcome.Issues.Select(issue => issue.Message))}")
            {
                Setting = first.Field,
            };
        }

        var registry = new PluginRegistry();
        var enabled = Resolve(catalog, options, environment);

        foreach (var candidate in catalog.Plugins.Where(candidate => !options.Enabled.Contains(candidate.Manifest.Id)))
        {
            registry.Add(new PluginEntry(candidate.Manifest, candidate.Origin, PluginStatus.Disabled, candidate.AssemblyName));
        }

        foreach (var candidate in enabled)
        {
            CheckContractVersion(candidate.Manifest, hostContractVersion);
            CheckRequiredPlugins(candidate.Manifest, options);
        }

        foreach (var candidate in enabled)
        {
            Register(candidate, services, configuration, environment, registry);
            registry.Add(new PluginEntry(candidate.Manifest, candidate.Origin, PluginStatus.Enabled, candidate.AssemblyName));
        }

        return registry;
    }

    /// <summary>
    /// The settings of a plugin: its section under <c>Prism:Rag:Plugins:Catalogue</c>, overlaid by the
    /// <c>Options</c> of every infrastructure port it implements. A plugin sees nothing else.
    /// </summary>
    internal static IConfiguration SettingsOf(PluginManifest manifest, IConfiguration configuration)
    {
        var builder = new ConfigurationBuilder().AddConfiguration(configuration.GetSection($"{PluginsSection}:Catalogue:{manifest.Id}"));
        foreach (var port in manifest.Implements.Where(port => port.IsInfrastructure))
        {
            builder.AddConfiguration(configuration.GetSection($"{PluginsSection}:{port}:Options"));
        }

        return builder.Build();
    }

    /// <summary>The path an operator is pointed to for the settings of a plugin.</summary>
    internal static string SettingsPathOf(PluginManifest manifest)
    {
        var infrastructure = manifest.Implements.Where(port => port.IsInfrastructure).ToArray();
        return infrastructure.Length > 0
            ? $"{PluginsSection}:{infrastructure[0]}:Options"
            : $"{PluginsSection}:Catalogue:{manifest.Id}";
    }

    private static List<PluginCandidate> Resolve(PluginCatalog catalog, PluginLoadOptions options, IHostEnvironment environment)
    {
        var directory = options.DynamicDirectory is null ? null : Path.Combine(environment.ContentRootPath, options.DynamicDirectory);
        var loader = new DynamicPluginLoader(directory, options.AllowList);
        var enabled = new List<PluginCandidate>();

        foreach (var id in options.Enabled)
        {
            var candidate = catalog.Find(id);
            if (candidate is null && !loader.IsEnabled)
            {
                var known = catalog.Plugins.Select(plugin => plugin.Manifest.Id).ToArray();
                throw new PluginLoadException(
                    $"The setting '{EnabledSetting}' names the plugin '{id}', which is not compiled into this host, and dynamic loading is switched off. " +
                    (known.Length == 0 ? "This host has no plugins compiled in." : $"The plugins compiled in are: {string.Join(", ", known)}."))
                {
                    PluginId = id,
                    Setting = EnabledSetting,
                };
            }

            enabled.Add(candidate ?? loader.Load(id));
        }

        return enabled;
    }

    private static void CheckContractVersion(PluginManifest manifest, string hostContractVersion)
    {
        if (!ContractVersion.IsCompatible(manifest.ContractVersion, hostContractVersion))
        {
            throw new PluginLoadException(
                $"The plugin '{manifest.Id}' was built against contract version {manifest.ContractVersion}, and this host implements {hostContractVersion}. " +
                "A plugin loads when it has the same major version and a minor version the host already has.")
            {
                PluginId = manifest.Id,
            };
        }
    }

    private static void CheckRequiredPlugins(PluginManifest manifest, PluginLoadOptions options)
    {
        var missing = manifest.RequiresPlugins.Where(required => !options.Enabled.Contains(required)).ToArray();
        if (missing.Length > 0)
        {
            throw new PluginLoadException(
                $"The plugin '{manifest.Id}' requires the plugin{(missing.Length > 1 ? "s" : string.Empty)} {string.Join(", ", missing.Select(id => $"'{id}'"))}; add {(missing.Length > 1 ? "them" : "it")} to '{EnabledSetting}'.")
            {
                PluginId = manifest.Id,
                Setting = EnabledSetting,
            };
        }
    }

    private static void Register(
        PluginCandidate candidate,
        IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        PluginRegistry registry)
    {
        var manifest = candidate.Manifest;
        var settings = SettingsOf(manifest, configuration);

        if (manifest.OptionsType is { } optionsType)
        {
            services.AddSingleton(optionsType, BindOptions(manifest, optionsType, settings));
        }

        var before = services.ToArray();
        var registrationsBefore = registry.Registrations.Count;
        var builder = new PluginBuilder(manifest, services, settings, environment, registry);

        try
        {
            candidate.Plugin.Register(builder);
        }
        catch (PluginLoadException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new PluginLoadException($"The plugin '{manifest.Id}' failed while registering: {exception.Message}", exception) { PluginId = manifest.Id };
        }

        if (services.Count < before.Length || !services.Take(before.Length).SequenceEqual(before))
        {
            throw new PluginLoadException($"The plugin '{manifest.Id}' removed or replaced a service that was registered before it. A plugin may only add services.")
            {
                PluginId = manifest.Id,
            };
        }

        foreach (var descriptor in services.Skip(before.Length))
        {
            if (descriptor.ServiceType.FullName is { } name && _agentPorts.TryGetValue(name, out var port))
            {
                builder.RequireDeclared(port);
                registry.Add(new PortRegistration(port, null, manifest.Id, descriptor.ImplementationType ?? descriptor.ServiceType));
            }
        }

        var registered = registry.Registrations.Skip(registrationsBefore).Select(registration => registration.Port).ToHashSet();
        var unused = manifest.Implements.Where(port => !registered.Contains(port)).ToArray();
        if (unused.Length > 0)
        {
            throw new PluginLoadException(
                $"The manifest of the plugin '{manifest.Id}' declares the port{(unused.Length > 1 ? "s" : string.Empty)} {string.Join(", ", unused)}, but the plugin registered nothing for {(unused.Length > 1 ? "them" : "it")}.")
            {
                PluginId = manifest.Id,
            };
        }
    }

    /// <summary>
    /// What is wrong with a plugin's settings as the configuration gives them now (FR-ADM-005), each problem naming
    /// the setting it concerns, as the host's start would report it; none when they are valid or the plugin has none.
    /// The plugin inventory shows them, so that a plugin that is present but misconfigured says why.
    /// </summary>
    public static IReadOnlyList<string> SettingsProblems(PluginManifest manifest, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        if (manifest.OptionsType is not { } optionsType)
        {
            return [];
        }

        try
        {
            BindOptions(manifest, optionsType, SettingsOf(manifest, configuration));
            return [];
        }
        catch (PluginLoadException exception)
        {
            return [exception.Message];
        }
    }

    private static object BindOptions(PluginManifest manifest, Type optionsType, IConfiguration settings)
    {
        var path = SettingsPathOf(manifest);
        object instance;

        try
        {
            instance = Activator.CreateInstance(optionsType)
                ?? throw new InvalidOperationException("The type has no value.");
            settings.Bind(instance);
        }
        catch (Exception exception) when (exception is InvalidOperationException or MissingMethodException or FormatException)
        {
            throw new PluginLoadException($"The settings of the plugin '{manifest.Id}' under '{path}' could not be read: {exception.Message}", exception)
            {
                PluginId = manifest.Id,
                Setting = path,
            };
        }

        var results = new List<ValidationResult>();
        if (Validator.TryValidateObject(instance, new ValidationContext(instance), results, validateAllProperties: true))
        {
            return instance;
        }

        var failures = results
            .SelectMany(result => result.MemberNames.DefaultIfEmpty(string.Empty), (result, member) => (Member: member, result.ErrorMessage))
            .Select(failure => (Setting: failure.Member.Length == 0 ? path : $"{path}:{failure.Member}", failure.ErrorMessage))
            .ToArray();

        throw new PluginLoadException(
            $"The settings of the plugin '{manifest.Id}' are not valid. {string.Join(" ", failures.Select(failure => $"{failure.Setting}: {failure.ErrorMessage}"))}")
        {
            PluginId = manifest.Id,
            Setting = failures[0].Setting,
        };
    }
}
