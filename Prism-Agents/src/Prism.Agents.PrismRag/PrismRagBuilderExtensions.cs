using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Prism.Agents.Definition;
using Prism.Agents.Memory;
using Prism.Agents.PrismRag;
using Prism.Agents.Security;

namespace Prism.Agents;

/// <summary>Adds the Prism-RAG connection (design 07, section 6; CTX-2 to CTX-13): to a host with <see cref="AddPrismRag"/>, and to an agent with
/// <see cref="UsePrismRag"/>.</summary>
public static class PrismRagBuilderExtensions
{
    /// <summary>Adds the Prism-RAG connection to the host: its settings from <c>Prism:Agents:PrismRag</c>, validated when the host starts; the
    /// client factory, over the outbound guard; and the eraser of what Prism-RAG's memories hold of a user or a tenant. A tenant is connected by
    /// its own settings (<c>TenantSettings.PrismRag</c>). Calling it again changes the settings and adds nothing else.</summary>
    /// <param name="builder">The builder of Prism-Agents.</param>
    /// <param name="configuration">The configuration that holds the section; the host's when null.</param>
    /// <param name="configure">Changes to the settings, applied after the configuration.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddPrismRag(this PrismAgentsBuilder builder, IConfiguration? configuration = null, Action<PrismRagOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var options = services.AddOptions<PrismRagOptions>();
        if (!services.Any(d => d.ServiceType == typeof(PrismRagRuntime)))
        {
            options.Configure<IServiceProvider>((o, sp) =>
            {
                if ((configuration ?? sp.GetService<IConfiguration>()) is { } source)
                {
                    o.Bind(source.GetSection(PrismRagOptions.SectionName));
                }
            });
            options.ValidateOnStart();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<PrismRagOptions>, PrismRagOptionsValidator>());
            services.TryAddSingleton(sp => new PrismRagClientFactory(sp.GetRequiredService<IGuardedHttpClientFactory>(), sp, sp.GetRequiredService<IOptions<PrismRagOptions>>()));
            services.AddSingleton(sp => new PrismRagRuntime(sp, sp.GetRequiredService<PrismRagClientFactory>(), sp.GetRequiredService<IOptions<PrismRagOptions>>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System));
            services.AddSingleton(sp => new PrismRagMemoryEraser(sp.GetRequiredService<PrismRagRuntime>()));
            services.AddSingleton<IUserDataEraser>(sp => sp.GetRequiredService<PrismRagMemoryEraser>());
        }

        if (configure is not null)
        {
            options.Configure(configure);
        }

        return builder;
    }

    /// <summary>Connects an agent to Prism-RAG (design 07, section 6.1): retrieval before the model is called, the retrieval tools, long-term
    /// memory, or any of them. The host adds the connection with <see cref="AddPrismRag"/>.</summary>
    /// <param name="agent">The agent's builder.</param>
    /// <param name="configure">What the agent takes, such as <c>rag =&gt; rag.Retrieve(o =&gt; o with { TopN = 8 }).WithRetrievalTools()</c>.</param>
    /// <returns>The agent's builder.</returns>
    /// <exception cref="AgentConfigurationException">An option is not valid, or nothing is taken.</exception>
    public static AgentBuilder UsePrismRag(this AgentBuilder agent, Action<PrismRagAgentBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(configure);
        var rag = new PrismRagAgentBuilder();
        configure(rag);
        rag.ApplyTo(agent);
        return agent;
    }
}

/// <summary>What an agent takes of Prism-RAG (design 07, section 6.1): <see cref="Retrieve"/>, <see cref="WithRetrievalTools"/>,
/// <see cref="WithMemory(string, MemoryScopeLevel)"/>.</summary>
public sealed class PrismRagAgentBuilder
{
    private PrismRagRetrievalOptions _options = new() { Datasets = [] };
    private bool _retrieve;
    private bool _tools;
    private PrismRagMemoryProvider? _memory;

    internal PrismRagAgentBuilder()
    {
    }

    /// <summary>Retrieves for the run's input before the model is called, with the options given (design 07, section 6.4): the agent's datasets,
    /// the parameters passed to Prism-RAG, the passage budget, citations and what an outage does.</summary>
    /// <param name="configure">The options, from an empty list of datasets.</param>
    /// <returns>This builder.</returns>
    public PrismRagAgentBuilder Retrieve(Func<PrismRagRetrievalOptions, PrismRagRetrievalOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _options = configure(_options);
        _retrieve = true;
        return this;
    }

    /// <summary>Gives the model the retrieval tools too (design 07, section 6.5), over the same datasets.</summary>
    /// <param name="configure">Changes to the options, for an agent that takes the tools without <see cref="Retrieve"/>.</param>
    /// <returns>This builder.</returns>
    public PrismRagAgentBuilder WithRetrievalTools(Func<PrismRagRetrievalOptions, PrismRagRetrievalOptions>? configure = null)
    {
        if (configure is not null)
        {
            _options = configure(_options);
        }

        _tools = true;
        return this;
    }

    /// <summary>Gives the agent long-term memory over a Prism-RAG memory (design 07, section 6.7).</summary>
    /// <param name="memory">The memory's name in the tenant's workspace.</param>
    /// <param name="level">Whose memory it reads and writes. Default: the user's.</param>
    /// <returns>This builder.</returns>
    public PrismRagAgentBuilder WithMemory(string memory, MemoryScopeLevel level = MemoryScopeLevel.User)
    {
        _memory = new PrismRagMemoryProvider(memory, level);
        return this;
    }

    /// <summary>Gives the agent long-term memory with a provider configured by the caller.</summary>
    /// <param name="provider">The provider.</param>
    /// <returns>This builder.</returns>
    public PrismRagAgentBuilder WithMemory(PrismRagMemoryProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _memory = provider;
        return this;
    }

    internal void ApplyTo(AgentBuilder agent)
    {
        if (!_retrieve && !_tools && _memory is null)
        {
            throw new AgentConfigurationException([new ConfigurationError(AgentErrorCodes.ConfigurationInvalid, "PrismRag",
                "The agent uses Prism-RAG and takes nothing of it.", "Call Retrieve, WithRetrievalTools or WithMemory.")]);
        }

        if (_retrieve)
        {
            // The provider's own time limit bounds its calls; the runtime's is a little longer, so that the provider reports a timeout as one
            // (design 07, section 6.8). Its failure ends the run unless the options say Continue, which the provider handles itself.
            agent.AddContextProvider(new PrismRagContextProvider(_options), new ContextProviderOptions
            {
                Key = "prism-rag",
                Cadence = ContextCadence.Run,
                Timeout = _options.Timeout + TimeSpan.FromSeconds(5),
                OnFailure = ContextProviderFailure.FailRun,
            });
        }

        if (_tools)
        {
            agent.AddTools(new PrismRagToolProvider(_options));
        }

        if (_memory is not null)
        {
            agent.AddMemory(_memory, new ContextProviderOptions
            {
                Key = "prism-rag-memory",
                Cadence = ContextCadence.Step,
                Timeout = _memory.Timeout + TimeSpan.FromSeconds(5),
                OnFailure = ContextProviderFailure.FailRun,
            });
        }
    }
}
