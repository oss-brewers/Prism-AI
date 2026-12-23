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
        // The options as configured, without the validators of IOptions, so that the errors keep their structure.
        var options = new OptionsFactory<PrismAgentsOptions>(setups, postConfigures).Create(Options.DefaultName);
        var errors = new List<ConfigurationError>(PrismAgentsOptionsValidator.Collect(options));
        if (errors.Count == 0)
        {
            errors.AddRange(CheckStores(options));
            errors.AddRange(CheckGateway());
            errors.AddRange(CheckResolver());
        }

        if (errors.Count > 0)
        {
            throw new AgentConfigurationException(errors);
        }

        WarnOfSandboxMinimum(options);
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
