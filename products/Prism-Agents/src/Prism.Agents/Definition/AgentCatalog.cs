using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Tenancy;
using Prism.Gateway;

namespace Prism.Agents.Definition;

/// <summary>The catalogue of agents (design 04, section 2.2): the definitions registered with <c>AddAgent</c>, validated, hashed and versioned
/// when the host starts, then the definition sources in the order they were added. Several versions of one agent are held; the current version
/// of a registered agent is the one registered last. It is the only way the runtime reaches a definition.</summary>
internal sealed class AgentCatalog : IAgentCatalog, IDisposable
{
    private readonly IServiceProvider _services;
    private readonly IReadOnlyList<IAgentDefinitionSource> _sources;
    private readonly PrismAgentsOptions _options;
    private readonly AgentVersionRegistrar _registrar;
    private readonly Lazy<Built> _built;
    private readonly SemaphoreSlim _initializing = new(1, 1);
    private readonly ConcurrentDictionary<(TenantId Tenant, string Name, string Version), AgentDescriptor> _sourced = new();
    private volatile bool _initialized;

    public AgentCatalog(IEnumerable<AgentRegistration> registrations, IEnumerable<IAgentDefinitionSource> sources, IOptions<PrismAgentsOptions> options,
        IAgentVersionStore versions, TimeProvider time, IServiceProvider services)
    {
        _services = services;
        _sources = [.. sources];
        _options = options.Value;
        _registrar = new AgentVersionRegistrar(versions, time);
        var list = registrations.ToList();
        _built = new Lazy<Built>(() => Build(list), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public IReadOnlyList<AgentDescriptor> Registered => _built.Value.All;

    public void Dispose() => _initializing.Dispose();

    private RunLimits Ceiling => RunLimits.FromOptions(_options.Limits.Ceiling);

    // The tenant the catalogue of Prism Gateway is asked for when an agent registered in code is built (design 05, section 3).
    private string StartupTenant => _options.Tenancy.Mode == TenancyMode.SingleTenant ? _options.Tenancy.DefaultTenant : GatewayTenants.System;

    // The tenant Prism Gateway's catalogue is asked for: the tenant's own or, for the system scope of a check at start-up in a multi-tenant host,
    // the default tenant, whose connections are the deployment's. Prism Gateway refuses its reserved tenant $system (GW-TEN-1), which would stop
    // every multi-tenant host with an agent at start-up (found by WP-8.12's reference host).
    private static string GatewayTenant(string tenant) => GatewayTenants.Check(tenant) is null ? tenant : GatewayTenants.Default;

    public async ValueTask<AgentDescriptor?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(name);
        await InitializeAsync(ct);
        var built = _built.Value;
        if (version is null ? built.Current.TryGetValue(name, out var current) : built.ByVersion.TryGetValue((name, version), out current))
        {
            return current;
        }

        if (version is not null && _sourced.TryGetValue((tenant, name, version), out var cached))
        {
            return cached;
        }

        foreach (var source in _sources)
        {
            var definition = await source.FindAsync(name, version, tenant, ct);
            if (definition is null || !string.Equals(definition.Name, name, StringComparison.Ordinal))
            {
                continue;
            }

            definition = Orchestration.OrchestrationCatalog.Resolve(definition, built.Current.Values.ToDictionary(d => d.Name, d => d.Definition, StringComparer.Ordinal));
            var descriptor = AgentConfigurationHasher.Describe(definition);
            if (version is not null && !string.Equals(descriptor.Version, version, StringComparison.Ordinal))
            {
                continue;
            }

            var errors = new List<ConfigurationError>(AgentDefinitionValidator.Check(definition, Ceiling));
            errors.AddRange(Configuration.ApprovalsOptionsValidator.CheckAgent(definition, _options.Approvals));
            if (errors.Count == 0)
            {
                errors.AddRange(await PolicyServices.Of(_services).Sandbox.CheckAgentAsync(definition, ct));
            }

            if (errors.Count == 0 && _services.GetService<IModelCatalogue>() is { } models)
            {
                errors.AddRange(await AgentDefinitionValidator.CheckModelsAsync(definition, models, GatewayTenant(tenant.Value), ct, _services.GetService<Tools.IHostedToolSupport>()));
            }

            if (errors.Count == 0 && await _registrar.RegisterAsync(descriptor, ct) is { } conflict)
            {
                errors.Add(conflict);
            }

            if (errors.Count > 0)
            {
                throw new AgentConfigurationException(errors, name);
            }

            _sourced[(tenant, name, descriptor.Version)] = descriptor;
            return descriptor;
        }

        return null;
    }

    /// <summary>Builds the catalogue, checks every registered definition against Prism Gateway's catalogue where one is registered, and
    /// records every version. Runs once; the host's start-up calls it, and so does the first lookup when there is no host.</summary>
    public async ValueTask InitializeAsync(CancellationToken ct)
    {
        if (_initialized)
        {
            return;
        }

        await _initializing.WaitAsync(ct);
        try
        {
            if (_initialized)
            {
                return;
            }

            var built = _built.Value;
            var errors = new List<(string Agent, ConfigurationError Error)>();
            var models = _services.GetService<IModelCatalogue>();
            var sandbox = PolicyServices.Of(_services).Sandbox;
            foreach (var agent in built.All)
            {
                // A code tool needs a provider that reaches the minimum isolation level (design 10, section 2; SBX-2, SBX-11).
                errors.AddRange((await sandbox.CheckAgentAsync(agent.Definition, ct)).Select(e => (agent.Name, e)));
                if (models is not null)
                {
                    errors.AddRange((await AgentDefinitionValidator.CheckModelsAsync(agent.Definition, models, GatewayTenant(StartupTenant), ct, _services.GetService<Tools.IHostedToolSupport>()))
                        .Select(e => (agent.Name, e)));
                }

                if (await _registrar.RegisterAsync(agent, ct) is { } conflict)
                {
                    errors.Add((agent.Name, conflict));
                }

                // A handoff or a delegate names an agent that the catalogue holds (design 04, section 2.4; WP-7.2, WP-7.3).
                errors.AddRange((await UnknownTargetsAsync(agent.Definition, built, ct)).Select(e => (agent.Name, e)));
            }

            Throw(errors);
            _initialized = true;
        }
        finally
        {
            _initializing.Release();
        }
    }

    private Built Build(IReadOnlyList<AgentRegistration> registrations)
    {
        var defaults = RunLimits.FromOptions(_options.Limits);
        var ceiling = Ceiling;
        var errors = new List<(string Agent, ConfigurationError Error)>();
        var all = new List<AgentDescriptor>();
        var current = new Dictionary<string, AgentDescriptor>(StringComparer.Ordinal);
        var byVersion = new Dictionary<(string, string), AgentDescriptor>();
        var made = new List<AgentDefinition>();
        foreach (var registration in registrations)
        {
            var (definition, created) = registration.Create(_services, defaults, ceiling);
            IReadOnlyList<ConfigurationError> problems = definition is null
                ? created
                : [.. created, .. Configuration.ApprovalsOptionsValidator.CheckAgent(definition, _options.Approvals)];
            var agent = definition?.Name ?? registration.Name ?? "?";
            errors.AddRange(problems.Select(p => (agent, p)));
            if (definition is null || problems.Count > 0)
            {
                continue;
            }

            made.Add(definition);
        }

        // The risk class of each delegate whose class is not set, and the description of each handoff target, from the registered definitions,
        // before any is hashed (WP-7.2, WP-7.3).
        var registered = made.GroupBy(d => d.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        foreach (var item in made)
        {
            var definition = Orchestration.OrchestrationCatalog.Resolve(item, registered);
            var agent = definition.Name;
            var descriptor = AgentConfigurationHasher.Describe(definition);
            if (byVersion.TryGetValue((descriptor.Name, descriptor.Version), out var other))
            {
                if (!string.Equals(other.ConfigHash, descriptor.ConfigHash, StringComparison.Ordinal))
                {
                    errors.Add((agent, new ConfigurationError(AgentErrorCodes.AgentVersionConflict, "Version",
                        $"The version '{descriptor.Version}' of the agent '{agent}' is registered twice, with the configuration hashes {other.ConfigHash[..12]} and {descriptor.ConfigHash[..12]}.",
                        "Give each definition a version of its own, or leave the versions unset so that they are derived from the configuration hash.")));
                }

                current[descriptor.Name] = other;
                continue;
            }

            all.Add(descriptor);
            byVersion[(descriptor.Name, descriptor.Version)] = descriptor;
            current[descriptor.Name] = descriptor;
        }

        Throw(errors);
        return new Built(all, current, byVersion);
    }

    // The targets of an agent's handoffs and delegates that neither the registered definitions nor a source hold.
    private async ValueTask<IReadOnlyList<ConfigurationError>> UnknownTargetsAsync(AgentDefinition definition, Built built, CancellationToken ct)
    {
        var errors = new List<ConfigurationError>();
        var targets = definition.Handoffs.Select((t, i) => (Target: t, Setting: $"Handoffs[{i}]"))
            .Concat(definition.Delegates.Select((d, i) => (Target: d.Agent, Setting: $"Delegates[{i}]")));
        foreach (var (target, setting) in targets)
        {
            if (built.Current.ContainsKey(target) || await SourcedAsync(target, ct))
            {
                continue;
            }

            errors.Add(new ConfigurationError(AgentErrorCodes.AgentTargetUnknown, setting, $"The agent '{definition.Name}' names the agent '{target}', which is not registered.",
                $"Register '{target}' with AddAgent, or remove it from the agent's {(setting.StartsWith("Handoffs", StringComparison.Ordinal) ? "handoffs" : "delegates")}."));
        }

        return errors;
    }

    // Whether a source holds an agent, as the start-up tenant sees it; a source that fails holds nothing.
    private async ValueTask<bool> SourcedAsync(string name, CancellationToken ct)
    {
        foreach (var source in _sources)
        {
            try
            {
                if (await source.FindAsync(name, null, new TenantId(StartupTenant), ct) is not null)
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Not held.
            }
        }

        return false;
    }

    // One agent: its errors with their members. Several: each error prefixed with its agent, in one exception.
    private static void Throw(List<(string Agent, ConfigurationError Error)> errors)
    {
        if (errors.Count == 0)
        {
            return;
        }

        var agents = errors.Select(e => e.Agent).Distinct(StringComparer.Ordinal).ToList();
        throw agents.Count == 1
            ? new AgentConfigurationException([.. errors.Select(e => e.Error)], agents[0])
            : new AgentConfigurationException([.. errors.Select(e => e.Error with { Setting = $"Agents:{e.Agent}:{e.Error.Setting}" })]);
    }

    private sealed record Built(IReadOnlyList<AgentDescriptor> All, IReadOnlyDictionary<string, AgentDescriptor> Current,
        IReadOnlyDictionary<(string, string), AgentDescriptor> ByVersion);
}
