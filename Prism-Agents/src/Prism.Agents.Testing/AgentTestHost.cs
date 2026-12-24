using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Tenancy;
using Prism.Gateway;
using Prism.Gateway.Testing;

namespace Prism.Agents.Testing;

/// <summary>Builds Prism-Agents in memory for a test, in one call (design 13, section 4; EVL-1, EVL-5): a single tenant, one fake clock for
/// the whole host, Prism Gateway's test host serving scripted models behind <see cref="IModelGateway"/>, the tools given, and a scripted
/// approver. Agents are registered with <see cref="Builder.WithAgent"/> and checked against the scripted models' catalogue; <see cref="Runner"/>
/// starts their runs on the in-process run host (WP-1.8), which the host stops when it is disposed.</summary>
public sealed class AgentTestHost : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly List<IHostedService> _hosted;
    private bool _disposed;

    private AgentTestHost(ServiceProvider services, GatewayTestHost models, TenantId tenant, IReadOnlyList<AIFunction> tools, List<IHostedService> hosted)
    {
        _services = services;
        Models = models;
        Tenant = tenant;
        Tools = tools;
        _hosted = hosted;
    }

    /// <summary>The services of the host, Prism-Agents' and the test's.</summary>
    public IServiceProvider Services => _services;

    /// <summary>The tenant of every call of the host.</summary>
    public TenantId Tenant { get; }

    /// <summary>The one clock of the host. <c>Advance</c> drives timeouts and expiry without a real delay.</summary>
    public FakeTimeProvider Time => Models.Time;

    /// <summary>Prism Gateway's test host, with its scripted models, usage and ledger.</summary>
    public GatewayTestHost Models { get; }

    /// <summary>The model gateway that the host's agents ask for models.</summary>
    public IModelGateway Gateway => Models.Gateway;

    /// <summary>The runner that starts the host's runs.</summary>
    public IAgentRunner Runner => _services.GetRequiredService<IAgentRunner>();

    /// <summary>The approver of the host.</summary>
    public ScriptedApprover Approver => _services.GetRequiredService<ScriptedApprover>();

    /// <summary>The tools given to the host.</summary>
    public IReadOnlyList<AIFunction> Tools { get; }

    /// <summary>Starts a builder.</summary>
    /// <returns>The builder.</returns>
    public static Builder Create() => new();

    /// <summary>The scripted client of a model, to script more of it or to assert on the requests it received.</summary>
    /// <param name="model">The model's name, as given to <see cref="Builder.WithModel"/>.</param>
    /// <returns>Its scripted client.</returns>
    public ScriptedChatClient Model(string model) => Models.Provider.ChatClient(model);

    /// <summary>A tool given to the host, by name.</summary>
    /// <typeparam name="TTool">The tool's type, such as <see cref="FakeTool"/>.</typeparam>
    /// <param name="name">The tool's name.</param>
    /// <returns>The tool.</returns>
    public TTool Tool<TTool>(string name)
        where TTool : AIFunction =>
        Tools.OfType<TTool>().FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"The host has no tool '{name}' of type {typeof(TTool).Name}.");

    /// <summary>A request for a model, for the host's tenant.</summary>
    /// <param name="model">The model's name.</param>
    /// <param name="feature">What the call serves; <c>test</c> when null.</param>
    /// <returns>The request.</returns>
    public ModelRequest Request(string model, string? feature = null) => Models.Request(model, feature);

    /// <summary>A chat client for a model, through the gateway, for the host's tenant.</summary>
    /// <param name="model">The model's name.</param>
    /// <param name="cancellationToken">Cancels the resolution.</param>
    /// <returns>The client.</returns>
    public ValueTask<IChatClient> ChatAsync(string model, CancellationToken cancellationToken) => Gateway.GetChatClientAsync(Request(model), cancellationToken);

    /// <summary>Stops the host's services and disposes it.</summary>
    /// <returns>A task that completes when the host is disposed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // As the generic host stops: the run host lets the steps in flight finish within the deadline, and ends what cannot go on.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        foreach (var service in Enumerable.Reverse(_hosted))
        {
            await service.StopAsync(deadline.Token);
        }

        await _services.DisposeAsync();
        await Models.DisposeAsync();
    }

    /// <summary>Builds an <see cref="AgentTestHost"/>.</summary>
    public sealed class Builder
    {
        private readonly List<(string Model, ScriptedResponse[] Script)> _models = [];
        private readonly List<Action<ScriptedModelProvider>> _declarations = [];
        private readonly List<AIFunction> _tools = [];
        private readonly List<Action<IServiceCollection>> _services = [];
        private readonly List<Action<PrismAgentsOptions>> _options = [];
        private readonly List<Action<GatewayTestHost.Builder>> _gateway = [];
        private readonly List<(string Name, Action<Definition.AgentBuilder> Configure)> _agents = [];
        private string _tenant = TenantId.Default.Value;
        private DateTimeOffset? _start;

        internal Builder()
        {
        }

        /// <summary>Adds a scripted model.</summary>
        /// <param name="model">The model's name.</param>
        /// <param name="script">Its answers, in order; <see cref="ScriptedSteps"/> helps to write them.</param>
        /// <returns>This builder.</returns>
        public Builder WithModel(string model, params ScriptedResponse[] script)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(model);
            _models.Add((model, script ?? []));
            return this;
        }

        /// <summary>Declares scripted models with capabilities of their own, such as a model without image input.</summary>
        /// <param name="declare">The declarations, on Prism Gateway's scripted provider.</param>
        /// <returns>This builder.</returns>
        public Builder WithModels(Action<ScriptedModelProvider> declare)
        {
            ArgumentNullException.ThrowIfNull(declare);
            _declarations.Add(declare);
            return this;
        }

        /// <summary>Changes Prism Gateway's test host: prices, quotas, settings such as <c>Retry:MaxAttempts</c>, a tenant's model settings, or a
        /// provider of a third party's with <see cref="GatewayTestHost.Builder.WithGateway"/>.</summary>
        /// <param name="configure">The change, applied after the models are declared.</param>
        /// <returns>This builder.</returns>
        public Builder WithModelGateway(Action<GatewayTestHost.Builder> configure)
        {
            ArgumentNullException.ThrowIfNull(configure);
            _gateway.Add(configure);
            return this;
        }

        /// <summary>Adds a tool, such as a <see cref="FakeTool"/>. A fake tool takes the host's clock.</summary>
        /// <param name="tool">The tool.</param>
        /// <returns>This builder.</returns>
        public Builder WithTool(AIFunction tool)
        {
            ArgumentNullException.ThrowIfNull(tool);
            _tools.Add(tool);
            return this;
        }

        /// <summary>Registers an agent, as <c>AddAgent</c> does. Its model is a scripted model of the host, such as <c>scripted/helper</c>.</summary>
        /// <param name="name">The agent's name.</param>
        /// <param name="configure">The definition.</param>
        /// <returns>This builder.</returns>
        public Builder WithAgent(string name, Action<Definition.AgentBuilder> configure)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(configure);
            _agents.Add((name, configure));
            return this;
        }

        /// <summary>Sets the host's tenant; <c>default</c> otherwise.</summary>
        /// <param name="tenant">The tenant.</param>
        /// <returns>This builder.</returns>
        public Builder WithTenant(string tenant)
        {
            _tenant = new TenantId(tenant).Value;
            return this;
        }

        /// <summary>Changes Prism-Agents' settings.</summary>
        /// <param name="configure">The change.</param>
        /// <returns>This builder.</returns>
        public Builder WithOptions(Action<PrismAgentsOptions> configure)
        {
            ArgumentNullException.ThrowIfNull(configure);
            _options.Add(configure);
            return this;
        }

        /// <summary>Adds or replaces services of the host.</summary>
        /// <param name="configure">The registrations.</param>
        /// <returns>This builder.</returns>
        public Builder WithServices(Action<IServiceCollection> configure)
        {
            ArgumentNullException.ThrowIfNull(configure);
            _services.Add(configure);
            return this;
        }

        /// <summary>Sets the time at which the host's clock starts.</summary>
        /// <param name="start">The time.</param>
        /// <returns>This builder.</returns>
        public Builder StartingAt(DateTimeOffset start)
        {
            _start = start;
            return this;
        }

        /// <summary>Builds and starts the host.</summary>
        /// <param name="cancellationToken">Cancels the start.</param>
        /// <returns>The host.</returns>
        /// <exception cref="AgentConfigurationException">The settings are not valid.</exception>
        public async Task<AgentTestHost> BuildAsync(CancellationToken cancellationToken = default)
        {
            var gateway = GatewayTestHost.Create().WithTenant(_tenant);
            if (_start is { } start)
            {
                gateway.StartingAt(start);
            }

            foreach (var (model, script) in _models)
            {
                gateway.WithModel(model, script);
            }

            foreach (var declare in _declarations)
            {
                gateway.WithModels(declare);
            }

            foreach (var configure in _gateway)
            {
                configure(gateway);
            }

            var models = await gateway.BuildAsync();
            foreach (var tool in _tools.OfType<FakeTool>())
            {
                tool.Time = models.Time;
            }

            var tenant = new TenantId(_tenant);
            var services = new ServiceCollection();
            var agents = services.AddPrismAgents(o =>
            {
                o.Tenancy.SingleTenant(tenant.Value);
                foreach (var configure in _options)
                {
                    configure(o);
                }
            }).UseTimeProvider(models.Time);
            foreach (var (name, configure) in _agents)
            {
                agents.AddAgent(name, configure);
            }

            services.AddSingleton(models.Gateway);
            services.AddSingleton(models.Catalogue);
            // The scripted approver decides approvals inline with the in-process host (WP-4.11); a request it has no decision for is left to the test.
            var approver = new ScriptedApprover();
            agents.UseInlineApprover(approver.DecideInlineAsync);
            services.AddSingleton(approver);
            foreach (var tool in _tools)
            {
                services.AddSingleton(tool);
            }

            foreach (var configure in _services)
            {
                configure(services);
            }

            var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
            var hosted = new List<IHostedService>();
            try
            {
                foreach (var service in provider.GetServices<IHostedService>())
                {
                    if (service is IHostedLifecycleService lifecycle)
                    {
                        await lifecycle.StartingAsync(cancellationToken);
                    }

                    await service.StartAsync(cancellationToken);
                    hosted.Add(service);
                }
            }
            catch
            {
                await provider.DisposeAsync();
                await models.DisposeAsync();
                throw;
            }

            return new AgentTestHost(provider, models, tenant, [.. _tools], hosted);
        }
    }
}
