using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Events;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Gateway;
using Prism.Gateway.Testing;

namespace Prism.Agents.Testing;

/// <summary>Builds Prism-Agents in memory for a test, in one call (design 13, section 4; EVL-1, EVL-5): a single tenant, one fake clock for
/// the whole host, Prism Gateway's test host serving scripted models behind <see cref="IModelGateway"/>, the tools given, and a scripted
/// approver. Agents are registered with <see cref="Builder.WithAgent"/> and checked against the scripted models' catalogue; <see cref="Runner"/>
/// starts their runs on the in-process run host (WP-1.8), which the host stops when it is disposed. WP-8.6 adds a cassette, which records the
/// model exchanges of real models or replays them offline (<see cref="Builder.WithCassette(AgentCassette, CassetteMode)"/>), recorded and replayed
/// tools (<see cref="Builder.WithTools(RecordingToolSet)"/>), an approver of the test's, the PostgreSQL stores on a database of the host's own
/// (<see cref="Builder.WithPostgreSql"/>), and <see cref="RunAsync(string, string, CancellationToken)"/>, which runs an agent to its end and
/// returns what it did with assertions.</summary>
public sealed class AgentTestHost : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly List<IHostedService> _hosted;
    private readonly HostParts _parts;
    private bool _disposed;

    private AgentTestHost(ServiceProvider services, GatewayTestHost models, TenantId tenant, IReadOnlyList<AIFunction> tools, List<IHostedService> hosted, HostParts parts)
    {
        _services = services;
        Models = models;
        Tenant = tenant;
        Tools = tools;
        _hosted = hosted;
        _parts = parts;
    }

    /// <summary>The services of the host, Prism-Agents' and the test's.</summary>
    public IServiceProvider Services => _services;

    /// <summary>The tenant of every call of the host.</summary>
    public TenantId Tenant { get; }

    /// <summary>The one clock of the host. <c>Advance</c> drives timeouts and expiry without a real delay.</summary>
    public FakeTimeProvider Time => Models.Time;

    /// <summary>Prism Gateway's test host, with its scripted models, usage and ledger.</summary>
    public GatewayTestHost Models { get; }

    /// <summary>The model gateway that the host's agents ask for models: Prism Gateway's test host, behind the cassette where there is one.</summary>
    public IModelGateway Gateway => _services.GetRequiredService<IModelGateway>();

    /// <summary>The cassette the host records to or replays from; null without one.</summary>
    public AgentCassette? Cassette => _parts.Cassette;

    /// <summary>What the host does with its cassette.</summary>
    public CassetteMode CassetteMode => _parts.Mode;

    /// <summary>The runtime role's connection to the host's own database, with <see cref="Builder.WithPostgreSql"/>; null otherwise.</summary>
    public string? PostgreSqlConnectionString => _parts.Database?.AppConnectionString;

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

    /// <summary>Moves the host's clock forward: timeouts, expiry and limits fire without a real delay.</summary>
    /// <param name="by">How far.</param>
    public void Advance(TimeSpan by) => Time.Advance(by);

    /// <summary>Runs an agent on one message from the user, to its end.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <param name="input">What the user says.</param>
    /// <param name="cancellationToken">Cancels the wait; the run goes on.</param>
    /// <returns>What the run did.</returns>
    /// <exception cref="CassetteMissException">A model request or a tool call missed the cassette (<see cref="VerifyReplay"/>).</exception>
    public Task<AgentTestRun> RunAsync(string agent, string input, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agent);
        ArgumentNullException.ThrowIfNull(input);
        return RunAsync(new RunRequest { Agent = agent, Input = [new ChatMessage(ChatRole.User, input)] }, cancellationToken);
    }

    /// <summary>Starts a run and waits for its end; with a cassette, checks that nothing missed it.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancels the wait; the run goes on.</param>
    /// <returns>What the run did.</returns>
    /// <exception cref="CassetteMissException">A model request or a tool call missed the cassette (<see cref="VerifyReplay"/>).</exception>
    public async Task<AgentTestRun> RunAsync(RunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var handle = await Runner.StartAsync(request, cancellationToken);
        var result = await handle.WaitAsync(cancellationToken);
        var events = new List<RunEvent>();
        await foreach (var e in handle.ReadEventsAsync(0, cancellationToken))
        {
            events.Add(e);
        }

        VerifyReplay();
        return new AgentTestRun(result, events);
    }

    /// <summary>Fails when a model request or a tool call of the host's runs was not in the cassette, naming each that missed, with the
    /// difference from the nearest recorded request.</summary>
    /// <exception cref="CassetteMissException">Something missed.</exception>
    public void VerifyReplay()
    {
        var misses = (_parts.Gateway?.Misses ?? []).Concat(_parts.ReplayTools.SelectMany(t => t.Misses)).ToList();
        if (misses.Count > 0)
        {
            throw new CassetteMissException($"{misses.Count} request(s) missed the cassette:{Environment.NewLine}{string.Join(Environment.NewLine, misses)}");
        }
    }

    /// <summary>Writes the cassette that the host recorded.</summary>
    /// <param name="path">The file; the one given to <see cref="Builder.WithCassette(string, CassetteMode)"/> when null.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the file is written.</returns>
    /// <exception cref="InvalidOperationException">The host has no cassette, no file was named, or the recording failed.</exception>
    public Task SaveCassetteAsync(string? path = null, CancellationToken cancellationToken = default)
    {
        var cassette = _parts.Cassette ?? throw new InvalidOperationException("The host has no cassette: give one with WithCassette.");
        var file = path ?? _parts.CassettePath ?? throw new InvalidOperationException("No file was named for the cassette.");
        return cassette.SaveAsync(file, cancellationToken);
    }

    /// <summary>Stops the host's services and disposes it. A cassette recorded to a file named with
    /// <see cref="Builder.WithCassette(string, CassetteMode)"/> is written here.</summary>
    /// <returns>A task that completes when the host is disposed.</returns>
    /// <exception cref="InvalidOperationException">The recording of a cassette to a file failed: it was not written.</exception>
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
        if (_parts.Database is { } database)
        {
            await database.DisposeAsync();
        }

        if (_parts is { Mode: CassetteMode.Record, CassettePath: { } path, Cassette: { } cassette })
        {
            await cassette.SaveAsync(path);
        }
    }

    /// <summary>What a builder added beyond the services: the cassette, the tool sets and the database.</summary>
    private sealed class HostParts
    {
        public AgentCassette? Cassette { get; init; }

        public string? CassettePath { get; init; }

        public CassetteMode Mode { get; init; }

        public CassetteModelGateway? Gateway { get; set; }

        public IReadOnlyList<ReplayToolSet> ReplayTools { get; init; } = [];

        public PostgreSqlTestDatabase? Database { get; set; }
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
        private readonly List<RecordingToolSet> _recordingTools = [];
        private readonly List<ReplayToolSet> _replayTools = [];
        private readonly List<Action<PrismAgentsBuilder>> _compositions = [];
        private string _tenant = TenantId.Default.Value;
        private DateTimeOffset? _start;
        private AgentCassette? _cassette;
        private string? _cassettePath;
        private CassetteMode _mode;
        private ScriptedApprover? _approver;
        private (string? Server, string Image)? _postgreSql;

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

        /// <summary>Adds a host's composition of Prism-Agents, such as its <see cref="IPrismAgentsComposition"/>: its agents, tools, stores and
        /// policy, registered after the test's agents (WP-8.7, for an evaluation of a host's agents). The test host's model gateway, scripted or a
        /// cassette, replaces any gateway the composition registers, so that the host's runs call no model of the composition's; its tools are
        /// the composition's own.</summary>
        /// <param name="compose">The composition, given the builder that <c>AddPrismAgents</c> returned.</param>
        /// <returns>This builder.</returns>
        public Builder WithComposition(Action<PrismAgentsBuilder> compose)
        {
            ArgumentNullException.ThrowIfNull(compose);
            _compositions.Add(compose);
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

        /// <summary>Records the host's model exchanges in a cassette, or replays them from it (design 13, section 4; EVL-2). Replaying, the
        /// models of the cassette are declared on the test gateway when the test has not declared them, a connection of their own included, so
        /// that an agent recorded against a real model is checked and run offline unchanged; no model is called. Recording, whatever models the
        /// host has are called, such as a real provider added with <see cref="WithModelGateway"/>, and each exchange passes the host's redactor.
        /// A request is matched within the exchanges of its agent's version, so that a changed agent is a miss.</summary>
        /// <param name="cassette">The cassette.</param>
        /// <param name="mode">Whether to replay or to record.</param>
        /// <returns>This builder.</returns>
        public Builder WithCassette(AgentCassette cassette, CassetteMode mode)
        {
            _cassette = cassette ?? throw new ArgumentNullException(nameof(cassette));
            _cassettePath = null;
            _mode = mode;
            return this;
        }

        /// <summary>Records the host's model exchanges to a file, written when the host is disposed, or replays them from it.</summary>
        /// <param name="path">The cassette's file.</param>
        /// <param name="mode">Whether to replay or to record.</param>
        /// <returns>This builder.</returns>
        public Builder WithCassette(string path, CassetteMode mode)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            _cassette = null;
            _cassettePath = path;
            _mode = mode;
            return this;
        }

        /// <summary>Adds the tools of a recording set, which record what the real tools return. The set takes the host's redactor where it
        /// has none.</summary>
        /// <param name="tools">The set.</param>
        /// <returns>This builder.</returns>
        public Builder WithTools(RecordingToolSet tools)
        {
            ArgumentNullException.ThrowIfNull(tools);
            _recordingTools.Add(tools);
            _tools.AddRange(tools.Tools);
            return this;
        }

        /// <summary>Adds the tools of a replay set, which answer from a cassette; a call it does not hold fails <see cref="RunAsync(string, string, CancellationToken)"/>.</summary>
        /// <param name="tools">The set.</param>
        /// <returns>This builder.</returns>
        public Builder WithTools(ReplayToolSet tools)
        {
            ArgumentNullException.ThrowIfNull(tools);
            _replayTools.Add(tools);
            _tools.AddRange(tools.Tools);
            return this;
        }

        /// <summary>Uses an approver of the test's in place of the host's own.</summary>
        /// <param name="approver">The approver, scripted before or after the build.</param>
        /// <returns>This builder.</returns>
        public Builder WithApprover(ScriptedApprover approver)
        {
            _approver = approver ?? throw new ArgumentNullException(nameof(approver));
            return this;
        }

        /// <summary>Uses the PostgreSQL stores, on a database of the host's own, migrated, reached as a login of the runtime role: for an
        /// integration test of a host's agents. The database is removed when the host is disposed.</summary>
        /// <param name="serverConnectionString">A superuser's connection to a server on which the database is created; when null, the host
        /// starts a PostgreSQL container of <paramref name="image"/> and removes it at the end.</param>
        /// <param name="image">The container's image.</param>
        /// <returns>This builder.</returns>
        public Builder WithPostgreSql(string? serverConnectionString = null, string image = "postgres:17-alpine")
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(image);
            _postgreSql = (serverConnectionString, image);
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

            var cassette = _cassette;
            if (_cassettePath is { } path)
            {
                cassette = _mode == CassetteMode.Replay
                    ? File.Exists(path)
                        ? await AgentCassette.LoadAsync(path, cancellationToken)
                        : throw new FileNotFoundException($"The cassette '{path}' does not exist: record it first, with CassetteMode.Record against a real model.", path)
                    : new AgentCassette();
            }

            if (cassette is not null && _mode == CassetteMode.Replay)
            {
                DeclareRecordedModels(gateway, cassette);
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
            var parts = new HostParts { Cassette = cassette, CassettePath = _cassettePath, Mode = _mode, ReplayTools = [.. _replayTools] };
            if (_postgreSql is { } postgreSql)
            {
                try
                {
                    parts.Database = await PostgreSqlTestDatabase.CreateAsync(postgreSql.Server, postgreSql.Image, models.Time.GetUtcNow(), cancellationToken);
                }
                catch
                {
                    await models.DisposeAsync();
                    throw;
                }
            }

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

            if (parts.Database is { } database)
            {
                agents.AddPostgreSqlStores(configure: o =>
                {
                    o.ConnectionString = database.AppConnectionString;
                    o.ManagementConnectionString = database.ManagementConnectionString;
                    o.AllowInsecureTransport = true;
                });
            }

            foreach (var compose in _compositions)
            {
                compose(agents);
            }

            if (cassette is null)
            {
                services.AddSingleton(models.Gateway);
            }
            else
            {
                services.AddSingleton<IModelGateway>(sp => parts.Gateway = new CassetteModelGateway(models.Gateway, cassette, _mode, (request, ct) => VersionOfAsync(sp, request, ct),
                    () => sp.GetService<IRedactor>(), tenant));
            }

            services.AddSingleton(models.Catalogue);
            // The scripted approver decides approvals inline with the in-process host (WP-4.11); a request it has no decision for is left to the test.
            var approver = _approver ?? new ScriptedApprover();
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
            foreach (var set in _recordingTools)
            {
                set.Redactor ??= provider.GetService<IRedactor>();
                set.Tenant ??= tenant;
            }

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
                if (parts.Database is not null)
                {
                    await parts.Database.DisposeAsync();
                }

                throw;
            }

            return new AgentTestHost(provider, models, tenant, [.. _tools], hosted, parts);
        }

        // The agent version a model request is made for: the run's, from its record, or the version of the agent that holds the conversation
        // after a handoff that the handoff pinned; a call made outside a run is keyed by the feature it serves.
        private static async ValueTask<(string Agent, string ConfigHash)> VersionOfAsync(IServiceProvider services, ModelRequest request, CancellationToken ct)
        {
            var tags = request.Use.Tags;
            if (tags.Agent is not { Length: > 0 } agent)
            {
                return ("(no agent)", request.Use.Feature);
            }

            var tenant = new TenantId(request.Tenant);
            string? version = null;
            if (RunId.TryParse(tags.RunId, out var run) && await services.GetRequiredService<IRunStore>().GetAsync(tenant, run, ct) is { } record)
            {
                if (string.Equals(record.AgentName, agent, StringComparison.Ordinal))
                {
                    return (agent, record.ConfigHash);
                }

                // The agent that holds the conversation after a handoff runs at the version its handoff pinned (STA-16).
                version = string.Equals(record.ActiveAgent, agent, StringComparison.Ordinal) ? record.ActiveAgentVersion : null;
            }

            var current = await services.GetRequiredService<IAgentCatalog>().FindAsync(agent, version, tenant, ct);
            return (agent, current?.ConfigHash ?? "(unknown)");
        }

        // A replayed cassette's models, declared on the test gateway where the test has not: a model of the scripted connection on its provider,
        // a model of another connection on a scripted provider of that connection's name. The cassette answers them; none is called.
        private static void DeclareRecordedModels(GatewayTestHost.Builder gateway, AgentCassette cassette)
        {
            var references = cassette.Models.Select(m => ModelRef.TryParse(m, out var r) ? r : (ModelRef?)null).OfType<ModelRef>().ToList();
            var scripted = references.Where(r => r.Connection == "scripted").Select(r => r.Model).ToList();
            if (scripted.Count > 0)
            {
                gateway.WithModels(p =>
                {
                    var declared = p.DescribeKnownModels("scripted").Select(d => d.Reference.Model).ToHashSet(StringComparer.Ordinal);
                    foreach (var model in scripted.Where(m => !declared.Contains(m)))
                    {
                        p.AddChatModel(model);
                    }
                });
            }

            foreach (var connection in references.Where(r => r.Connection != "scripted").GroupBy(r => r.Connection, StringComparer.Ordinal))
            {
                var provider = new ScriptedModelProvider("cassette-" + connection.Key);
                foreach (var reference in connection)
                {
                    provider.AddChatModel(reference.Model);
                }

                gateway.WithGateway(g => g.AddModelProvider(provider).AddDefaultConnection(new DefaultConnectionRegistration(connection.Key, provider.Id)));
            }
        }
    }
}
