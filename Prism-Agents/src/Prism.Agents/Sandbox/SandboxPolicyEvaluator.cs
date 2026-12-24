using Microsoft.Extensions.Options;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Sandbox;

/// <summary>Applies the sandbox policy (design 10, sections 1 and 2; SBX-1, SBX-2, SBX-3, SBX-11). The minimum isolation level is the highest
/// of the deployment's, the tenant's and the agent's; the limits the lowest; the destinations those all three allow. When an agent with a code
/// tool is built it refuses when no registered provider reaches the minimum, and before every sandbox it refuses again, then checks the level
/// the sandbox was established at. Each refusal names the level wanted and the level available. There is no fallback: not to a weaker level,
/// not to another provider than the one configured, and never to execution in the host's process.</summary>
internal sealed class SandboxPolicyEvaluator(IEnumerable<ISandboxProvider> providers, SandboxIsolationProbe probe, TenantSettingsProvider tenants,
    IOptions<PrismAgentsOptions> options, Diagnostics.AgentMetrics? metrics = null, TimeProvider? time = null)
{
    private const string MinimumKey = PrismAgentsOptions.SectionName + ":Sandbox:MinimumIsolation";
    private readonly IReadOnlyList<ISandboxProvider> _providers = [.. providers];

    /// <summary>Whether any provider is registered.</summary>
    public bool HasProviders => _providers.Count > 0;

    /// <summary>The policy in effect for a tenant's settings in effect and an agent's own policy: neither can loosen what is above it.</summary>
    public static SandboxPolicy Combine(SandboxPolicy tenant, SandboxPolicy? agent)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        var minimum = tenant.MinimumIsolation ?? SandboxIsolation.SharedKernel;
        var limits = tenant.Limits ?? SandboxLimits.Default;
        var destinations = tenant.NetworkDestinations ?? [];
        if (agent is null)
        {
            return new SandboxPolicy { MinimumIsolation = minimum, Limits = limits, NetworkDestinations = destinations };
        }

        return new SandboxPolicy
        {
            MinimumIsolation = agent.MinimumIsolation is { } own && Enum.IsDefined(own) ? SandboxIsolationLevels.Max(minimum, own) : minimum,
            Limits = agent.Limits is { } ownLimits ? ownLimits.NarrowTo(limits) : limits,
            NetworkDestinations = agent.NetworkDestinations is { } ownDestinations ? [.. ownDestinations.Where(destinations.Contains).Distinct()] : destinations,
        };
    }

    /// <summary>The checks of an agent when it is built (design 04, section 2.4): a code tool needs a provider that reaches the deployment's
    /// minimum, raised by the agent's own. A tenant's minimum, which may be higher still, is checked when its sandbox is acquired.</summary>
    public async ValueTask<IReadOnlyList<ConfigurationError>> CheckAgentAsync(AgentDefinition definition, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var tools = definition.Tools.Where(t => t.Descriptor.RequiresSandbox || t.Function is ExecuteCodeFunction).Select(t => t.Name).ToList();
        if (tools.Count == 0)
        {
            return [];
        }

        var candidates = Candidates();
        if (candidates.Count == 0)
        {
            return [.. tools.Select(tool => new ConfigurationError(AgentErrorCodes.SandboxUnavailable, $"Tools[{tool}]", NoProvider($"The tool '{tool}' executes code"),
                "Register a sandbox provider, such as AddContainerSandbox(), or remove the tool."))];
        }

        var minimum = options.Value.Sandbox.EffectiveMinimum(options.Value.Tenancy);
        var setting = MinimumKey;
        if (definition.Sandbox?.MinimumIsolation is { } own && Enum.IsDefined(own) && !minimum.Satisfies(own))
        {
            (minimum, setting) = (own, "Sandbox.MinimumIsolation");
        }

        var (chosen, best, failure) = await ChooseAsync(candidates, minimum, ct);
        if (chosen is not null)
        {
            return [];
        }

        return failure is not null && best is null
            ? [new(AgentErrorCodes.SandboxUnavailable, setting, $"The isolation level of the sandbox providers could not be established ({failure.Message}); code does not run without it.",
                "Make the provider's container engine or executor reachable, then start the host again.")]
            : [new(AgentErrorCodes.SandboxIsolationTooLow, setting,
                $"The agent's code tools need the isolation level {minimum}, and the best registered provider gives {best!.Value.Level} ({best.Value.Provider.Descriptor.Id}).",
                $"Use a provider or a runtime that gives {minimum}, such as gVisor (Prism:Agents:Sandbox:Container:Runtime set to runsc), or lower {setting} on purpose.")];
    }

    /// <summary>Which provider would serve a request, at which level and with which spec, before any code runs; refuses when none would.</summary>
    public async ValueTask<SandboxPlan> PlanAsync(SandboxAcquireRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var candidates = Candidates();
        if (candidates.Count == 0)
        {
            throw Refuse(AgentErrorCodes.SandboxUnavailable, NoProvider("Code was to run") + " Add a sandbox provider, such as AddContainerSandbox().");
        }

        candidates = [.. candidates.Where(p => p.Descriptor.Runs(request.Language))];
        if (candidates.Count == 0)
        {
            throw Refuse(AgentErrorCodes.SandboxUnavailable, $"No registered sandbox provider runs the language '{request.Language}'.");
        }

        var settings = await tenants.GetAsync(request.Tenant, request.SettingsVersion, ct);
        var policy = Combine(settings.Settings.Sandbox, request.Agent);
        var network = new SandboxNetwork { Destinations = policy.NetworkDestinations! };
        if (!network.IsClosed)
        {
            candidates = [.. candidates.Where(p => p.Descriptor.Capabilities.HasFlag(SandboxCapabilities.NetworkAllowList))];
            if (candidates.Count == 0)
            {
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.SandboxControlUnavailable,
                    $"The tenant '{request.Tenant}' allows network destinations, and no provider that runs '{request.Language}' can enforce a list of them.",
                    metadata: new Dictionary<string, object?> { ["capability"] = nameof(SandboxCapabilities.NetworkAllowList) }));
            }
        }

        var minimum = policy.MinimumIsolation!.Value;
        var (chosen, best, failure) = await ChooseAsync(candidates, minimum, ct);
        if (chosen is { } found)
        {
            var spec = new SandboxSpec(request.Tenant, request.Session, request.Language.ToLowerInvariant(), minimum, policy.Limits!, network, options.Value.Sandbox.IdleLimit);
            return new SandboxPlan(found.Provider, found.Level, spec);
        }

        if (best is null)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.SandboxUnavailable,
                $"The isolation level of the sandbox providers could not be established; code does not run without it. A retry can succeed."), failure);
        }

        throw TooLow(minimum, best.Value.Level, best.Value.Provider.Descriptor.Id, request.Tenant);
    }

    /// <summary>Acquires a sandbox under the policy, and refuses one that was established below the minimum, which it disposes of.</summary>
    public async ValueTask<SandboxAcquisition> AcquireAsync(SandboxAcquireRequest request, CancellationToken ct)
    {
        var plan = await PlanAsync(request, ct);
        var sandbox = await plan.Provider.AcquireAsync(plan.Spec, ct);
        if (!Enum.IsDefined(sandbox.Isolation) || !sandbox.Isolation.Satisfies(plan.Spec.MinimumIsolation))
        {
            var level = Enum.IsDefined(sandbox.Isolation) ? sandbox.Isolation : SandboxIsolation.None;
            await sandbox.DisposeAsync();
            throw TooLow(plan.Spec.MinimumIsolation, level, plan.Provider.Descriptor.Id, request.Tenant);
        }

        // Each execution has its span and is counted (design 11, sections 2 and 3; WP-8.1).
        var instrumented = new Diagnostics.InstrumentedSandbox(sandbox, plan.Provider.Descriptor.Id, request.Tenant, metrics ?? Diagnostics.AgentMetrics.Shared, time ?? TimeProvider.System);
        return new SandboxAcquisition(instrumented, plan.Provider.Descriptor.Id, sandbox.Isolation, plan.Spec);
    }

    private List<ISandboxProvider> Candidates() =>
        options.Value.Sandbox.Provider is { Length: > 0 } id
            ? [.. _providers.Where(p => string.Equals(p.Descriptor.Id, id, StringComparison.Ordinal))]
            : [.. _providers];

    // The first candidate, in the order of registration, whose probed level reaches the minimum; else the best level found, or the failure.
    private async ValueTask<((ISandboxProvider Provider, SandboxIsolation Level)? Chosen, (ISandboxProvider Provider, SandboxIsolation Level)? Best, Exception? Failure)>
        ChooseAsync(IReadOnlyList<ISandboxProvider> candidates, SandboxIsolation minimum, CancellationToken ct)
    {
        (ISandboxProvider Provider, SandboxIsolation Level)? best = null;
        Exception? failure = null;
        foreach (var provider in candidates)
        {
            SandboxIsolation level;
            try
            {
                level = await probe.GetAsync(provider, ct);
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                failure ??= exception;
                continue;
            }

            if (level.Satisfies(minimum))
            {
                return ((provider, level), null, null);
            }

            if (best is null || level > best.Value.Level)
            {
                best = (provider, level);
            }
        }

        return (null, best, failure);
    }

    private string NoProvider(string what) => options.Value.Sandbox.Provider is { Length: > 0 } id
        ? $"{what}, and no sandbox provider with the id '{id}' ({PrismAgentsOptions.SectionName}:Sandbox:Provider) is registered (SBX-11)."
        : $"{what}, and no sandbox provider is registered (SBX-11).";

    private static AgentException Refuse(string code, string message) => new(AgentErrorCatalogue.Create(code, message));

    private static AgentException TooLow(SandboxIsolation required, SandboxIsolation available, string provider, TenantId tenant) =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.SandboxIsolationTooLow,
            $"The sandbox of the tenant '{tenant}' needs the isolation level {required}, and the provider '{provider}' gives {available}.",
            metadata: new Dictionary<string, object?> { ["required"] = required.ToString(), ["available"] = available.ToString(), ["provider"] = provider }));
}
