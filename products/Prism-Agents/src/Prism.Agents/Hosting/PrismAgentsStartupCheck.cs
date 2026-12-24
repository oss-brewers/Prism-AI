using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Prism.Agents.Configuration;
using Prism.Agents.Definition;
using Prism.Agents.Models;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Gateway;

namespace Prism.Agents.Hosting;

/// <summary>Checks the host when it starts, before any hosted service starts, and stops the start with an <see cref="AgentConfigurationException"/>
/// that lists every error (design 01, section 7; EXT-3). In order: the options; the stores, which may not be in memory in production unless
/// <c>Prism:Agents:Stores:InMemory:AllowInProduction</c> says so; Prism Gateway's <see cref="IModelGateway"/>, where the host has agents; the tenant of a single-tenant host, which is created; and the catalogue of
/// agents, whose definitions are validated, checked against Prism Gateway's catalogue and recorded. A setting or a definition that is wrong is
/// found before a run starts, never during one.</summary>
internal sealed class PrismAgentsStartupCheck(
    IEnumerable<IConfigureOptions<PrismAgentsOptions>> setups,
    IEnumerable<IPostConfigureOptions<PrismAgentsOptions>> postConfigures,
    IServiceProvider services) : IHostedLifecycleService
{
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        var errors = Collect(out var options);
        if (errors.Count > 0)
        {
            throw new AgentConfigurationException(errors);
        }

        WarnOfSandboxMinimum(options);
        WarnOfPlainText(options);
        ReportRedaction();
        if (options.Tenancy.Mode == TenancyMode.SingleTenant)
        {
            await services.GetRequiredService<ITenantStore>().CreateAsync(TenantId.Parse(options.Tenancy.DefaultTenant),
                new NewTenant { CreatedAt = services.GetRequiredService<TimeProvider>().GetUtcNow() }, cancellationToken);
        }

        if (services.GetService<IAgentCatalog>() is AgentCatalog catalog)
        {
            await catalog.InitializeAsync(cancellationToken);
        }
    }

    /// <summary>The errors that the start would stop on, found without acting on anything (<c>prism-agents config explain</c>, WP-3.11).</summary>
    /// <param name="options">The options as configured.</param>
    /// <returns>Every error; empty when the host would start.</returns>
    internal List<ConfigurationError> Collect(out PrismAgentsOptions options)
    {
        // The options as configured, without the validators of IOptions, so that the errors keep their structure.
        options = new OptionsFactory<PrismAgentsOptions>(setups, postConfigures).Create(Options.DefaultName);
        var errors = new List<ConfigurationError>(PrismAgentsOptionsValidator.Collect(options));
        if (errors.Count == 0)
        {
            errors.AddRange(CheckStores(options));
            errors.AddRange(CheckGateway());
            errors.AddRange(CheckResolver());
            errors.AddRange(CheckContentProtection(options));
            errors.AddRange(CheckAuthorizer());
        }

        return errors;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    // A resolver that reads a header nothing checks against the caller is for development only (design 09, section 1).
    private IEnumerable<ConfigurationError> CheckResolver()
    {
        var development = services.GetService<IHostEnvironment>()?.IsDevelopment() == true;
        if (services.GetService<ITenantResolver>() is TenantResolvers.HeaderTenantResolver && !development)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, $"{PrismAgentsOptions.SectionName}:Tenancy",
                "The tenant resolver reads a request header, which nothing checks against the caller, and the environment is not development.",
                "Resolve the tenant from the authenticated caller, with TenantResolvers.FromClaim(\"tenant_id\"), or a resolver of the host's own.");
        }
    }

    // The authorizer that grants everything is for development only (design 09, section 6).
    private IEnumerable<ConfigurationError> CheckAuthorizer()
    {
        if (services.GetService<Security.IPermissionAuthorizer>() is Security.AllowAllForDevelopmentAuthorizer && services.GetService<IHostEnvironment>()?.IsDevelopment() != true)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, nameof(Security.IPermissionAuthorizer),
                "The authorizer is AuthorizeAllForDevelopment(), which grants every caller every permission, and the environment is not development.",
                "Register an IPermissionAuthorizer over the deployment's own access rules, or start in the development environment.");
        }
    }

    // Redaction and encryption of content (design 02, section 9; ADR-017): the development key provider is not for production, and a redactor
    // with no key provider under a durable run host, or over a durable journal, would redact what a resumed step needs exactly or keep it in clear
    // at rest, unless the operator accepts that.
    private IEnumerable<ConfigurationError> CheckContentProtection(PrismAgentsOptions options)
    {
        var keys = services.GetService<Security.IKeyProvider>();
        if (keys is Security.DevelopmentKeyProvider && services.GetService<IHostEnvironment>()?.IsProduction() == true)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, nameof(Security.IKeyProvider),
                "The key provider is the DevelopmentKeyProvider, whose keys are derived from one master key held by the process, and the environment is production.",
                "Register a key provider over the deployment's key service with UseKeyProvider, or start in the development environment.");
        }

        // The refusal holds wherever the journal persists, whatever the run host (WP-9.4, R-21): an in-process host over durable stores would keep
        // the exact arguments of a waiting call in clear at rest, which only encryption may do.
        // The run host and the journal are resolved only when the rest holds, so that a host without a redactor makes neither here.
        if (services.GetService<Security.IRedactor>() is not null && keys is null && !options.Redaction.AllowLossyResume
            && (services.GetService<IRunHost>()?.Descriptor.Durable == true || services.GetService<Storage.IStepJournal>()?.Descriptor?.Durable == true))
        {
            var durableHost = services.GetService<IRunHost>()?.Descriptor.Durable == true;
            yield return new(AgentErrorCodes.ConfigurationInvalid, $"{PrismAgentsOptions.SectionName}:Redaction:AllowLossyResume",
                $"A redactor is registered and no key provider, and the {(durableHost ? "run host" : "step journal")} is durable: the arguments of a call that has not run "
                + "must survive a restart exactly, which needs them encrypted at rest until the call has run (design 02, section 9; ADR-017).",
                "Register a key provider with UseKeyProvider, or set Prism:Agents:Redaction:AllowLossyResume to true to accept that a call the redactor changed is not "
                + "executed after a restart.");
        }
    }

    // The default redacts nothing, and says so (design 09, section 9; SEC-8).
    private void ReportRedaction()
    {
        if (services.GetService<Security.IRedactor>() is null)
        {
            var logger = (ILogger?)services.GetService<ILoggerFactory>()?.CreateLogger<PrismAgentsStartupCheck>() ?? NullLogger.Instance;
            logger.LogInformation("No redactor is registered: content is stored as the model, the tools and the callers gave it (SEC-8). Register one with UseRedactor.");
        }
    }

    // Shared kernel in a multi-tenant deployment is allowed on purpose, and said at every start (design 10, section 2).
    private void WarnOfSandboxMinimum(PrismAgentsOptions options)
    {
        if (options.Tenancy.Mode != TenancyMode.SingleTenant && options.Sandbox.MinimumIsolation == Sandbox.SandboxIsolation.SharedKernel)
        {
            var logger = (ILogger?)services.GetService<ILoggerFactory>()?.CreateLogger<PrismAgentsStartupCheck>() ?? NullLogger.Instance;
            logger.LogWarning(
                "{Setting} is SharedKernel in a multi-tenant deployment: code of one tenant runs in sandboxes that share the host's kernel.",
                $"{PrismAgentsOptions.SectionName}:Sandbox:MinimumIsolation");
        }
    }

    // A plain-text connection needs an explicit setting, and the start-up log names it (design 09, section 11, NFR-SEC-1; WP-9.4, finding R-16).
    // The outbound guard's switch turns plain http on for every connection made through the guarded client; a connection's own setting, which a
    // package reports through IPlainTextConnectionSource, turns it on for that connection alone, and each is named.
    private void WarnOfPlainText(PrismAgentsOptions options)
    {
        var logger = (ILogger?)services.GetService<ILoggerFactory>()?.CreateLogger<PrismAgentsStartupCheck>() ?? NullLogger.Instance;
        if (!options.Http.Outbound.RequireTls)
        {
            logger.LogWarning(
                "{Setting} is false: connections through the outbound guard (http_fetch, MCP servers over HTTP, a remote sandbox executor) may use plain http, without TLS.",
                $"{Security.OutboundHttpOptions.Section}:RequireTls");
        }

        foreach (var connection in services.GetServices<Security.IPlainTextConnectionSource>().SelectMany(s => s.PlainTextConnections()))
        {
            logger.LogWarning("{Connection} at {Address} uses plain text, without TLS, as {Setting} allows.", connection.Connection, connection.Address, connection.Setting);
        }
    }

    // Every model call goes to Prism Gateway (decision D14; design 05, section 7): a host that has agents needs it. A host with no agent and no
    // definition source makes no model call, and starts without one.
    private IEnumerable<ConfigurationError> CheckGateway()
    {
        if (services.GetService<IModelGateway>() is not null)
        {
            yield break;
        }

        var hasAgents = services.GetService<IAgentCatalog>() is not AgentCatalog catalog || catalog.Registered.Count > 0 || services.GetServices<IAgentDefinitionSource>().Any();
        if (hasAgents)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, "Prism:Gateway", "No IModelGateway is registered, and the host has agents, whose every model call goes to Prism Gateway.",
                "Call services.AddPrismGateway(configuration) and add a provider, such as .AddAnthropic(), .AddOpenAI() or .AddOllama(); in tests, use AgentTestHost.");
        }
    }

    // Stores that are not durable are refused in production unless the setting allows them (design 02, section 11).
    private IEnumerable<ConfigurationError> CheckStores(PrismAgentsOptions options)
    {
        if (services.GetService<IHostEnvironment>() is not { } environment || !environment.IsProduction() || options.Stores.InMemory.AllowInProduction)
        {
            yield break;
        }

        var volatileStores = new (string Name, StoreDescriptor Descriptor)[]
        {
            (nameof(IRunStore), services.GetRequiredService<IRunStore>().Descriptor),
            (nameof(IStepJournal), services.GetRequiredService<IStepJournal>().Descriptor),
            (nameof(ISessionStore), services.GetRequiredService<ISessionStore>().Descriptor),
            (nameof(ITenantStore), services.GetRequiredService<ITenantStore>().Descriptor),
            (nameof(IAuditStore), services.GetRequiredService<IAuditStore>().Descriptor),
            (nameof(IFileStore), services.GetRequiredService<IFileStore>().Descriptor),
        }.Where(s => !s.Descriptor.Durable).ToList();
        if (volatileStores.Count > 0)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, $"{PrismAgentsOptions.SectionName}:Stores:InMemory:AllowInProduction",
                $"The environment is production, and these stores keep nothing beyond the process: {string.Join(", ", volatileStores.Select(s => $"{s.Name} ({s.Descriptor.Id})"))}.",
                "Register durable stores, such as AddPostgreSqlStores(), or set Prism:Agents:Stores:InMemory:AllowInProduction to true on purpose.");
        }
    }
}

/// <summary>The check that a host of Prism-Agents runs when it starts, offered without starting a host (design 11, section 8; EXT-3): what
/// <c>prism-agents config explain</c> reports is what the start would stop on.</summary>
public static class PrismAgentsConfigurationCheck
{
    /// <summary>Finds every error of the options and of the host's services that the start-up check would stop on, and acts on nothing: no
    /// tenant is created, no catalogue is initialised.</summary>
    /// <param name="services">A provider built from services to which <c>AddPrismAgents</c> was applied.</param>
    /// <returns>Every error, with its setting and its fix; empty when the host would start.</returns>
    public static IReadOnlyList<ConfigurationError> Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var check = new PrismAgentsStartupCheck(services.GetServices<IConfigureOptions<PrismAgentsOptions>>(), services.GetServices<IPostConfigureOptions<PrismAgentsOptions>>(), services);
        return check.Collect(out _);
    }
}
