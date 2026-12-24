using System.Buffers;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Knowledge;
using Prism.Agents.Memory;
using Prism.Agents.Models;
using Prism.Agents.Storage;

namespace Prism.Agents.Contexts;

/// <summary>The context providers of one step and their journal (design 07, sections 1 and 4; CTX-1, SEC-3): each provider of the agent is
/// wrapped in a <see cref="JournalledContextProvider"/>, which asks it once for its cadence and records what it supplied as a context item
/// before the model is called. A step entered again, and every later step of a provider asked once per run, read the recorded item and do not
/// ask the provider again, so a replayed step sends the same request. What each provider supplied is named in the step's request manifest.
/// When the run has ended, each provider is told what was said, once (design 07, section 4: the storing side). It lives for one segment of
/// one step.</summary>
internal sealed class StepContextJournal
{
    /// <summary>The part of the step's request manifest that names the context items.</summary>
    public const string ManifestPart = "context";

    private readonly IContextItemStore _store;
    private readonly RunRecord _run;
    private readonly AgentDefinition _agent;
    private readonly RunModelContext _context;
    private readonly IReadOnlyList<StoredMessage> _history;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Dictionary<(int Step, string Key), ContextItemRecord> _items;
    private readonly SortedDictionary<int, JsonElement> _notes = [];
    private readonly Lock _gate = new();
    private readonly ISourceRegistry? _sources;
    private readonly IServiceProvider _services;

    private StepContextJournal(IServiceProvider services, IContextItemStore store, RunRecord run, AgentDefinition agent, int step, IReadOnlyList<StoredMessage> history,
        RunModelContext context, IReadOnlyList<ContextItemRecord> items, TimeProvider time, ILogger logger, SourceRegistries? sources)
    {
        _services = services;
        _store = store;
        _run = run;
        _agent = agent;
        Step = step;
        _history = history;
        _context = context;
        _items = items.ToDictionary(i => (i.Step, i.ProviderKey));
        _time = time;
        _logger = logger;
        var keys = ContextProviderKeys.Of(agent.Context.Registrations);
        Providers = [.. agent.Context.Registrations.Select((r, i) => (AIContextProvider)new JournalledContextProvider(this, r, keys[i], i))];
        Scope = MemoryScope.For(MemoryScopeLevel.Session, run.Tenant, agent.Name, run.User, run.Session, run.Id);
        _sources = sources?.Open(run.Tenant, run.Id, step, items);
    }

    /// <summary>The step.</summary>
    public int Step { get; }

    /// <summary>The wrapped providers, in the agent's order, for the step's agent.</summary>
    public IReadOnlyList<AIContextProvider> Providers { get; }

    /// <summary>The run's memory scope at its narrowest level, which a memory provider narrows to its own (design 07, section 5).</summary>
    public MemoryScope Scope { get; }

    /// <summary>The journal of a step, with the run's recorded items read once; none for an agent with no context provider.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="run">The run.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="step">The step.</param>
    /// <param name="history">The session's messages as the segment read them.</param>
    /// <param name="context">The run's chain context, whose request manifest names the items.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The journal, or null.</returns>
    public static async ValueTask<StepContextJournal?> OpenAsync(IServiceProvider services, RunRecord run, AgentDefinition agent, int step,
        IReadOnlyList<StoredMessage> history, RunModelContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(agent);
        if (agent.Context.Registrations.Count == 0)
        {
            return null;
        }

        var store = services.GetService<IContextItemStore>() ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid,
            $"The agent '{agent.Name}' has context providers, and no IContextItemStore is registered to journal what they supply. Register the stores' context item store with the other stores."));
        var items = await store.ReadAsync(run.Tenant, run.Id, ct);
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger<StepContextJournal>() ?? (ILogger)NullLogger.Instance;
        return new StepContextJournal(services, store, run, agent, step, history, context, items, services.GetService<TimeProvider>() ?? TimeProvider.System, logger,
            services.GetService<ISourceRegistries>() as SourceRegistries);
    }

    /// <summary>The agent a provider is handed: the step's agent, which also answers <see cref="MemoryScope"/> with the run's scope and
    /// <see cref="ISourceRegistry"/> with the run's source registry for the step, and <see cref="IServiceProvider"/> with the host's services.</summary>
    /// <param name="agent">The step's agent.</param>
    /// <returns>The agent.</returns>
    public AIAgent Scoped(AIAgent agent) => agent is RunScopedAgent ? agent : new RunScopedAgent(agent, Scope, _sources, _services);

    /// <summary>What a provider supplies for the step: the recorded item where its cadence has one, else what it supplies now, recorded.</summary>
    /// <param name="key">The provider's key.</param>
    /// <param name="registration">The provider and its options.</param>
    /// <param name="context">The invocation.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The block.</returns>
    /// <exception cref="ContextProviderFailedException">The provider failed or took too long, and its failure ends the run.</exception>
    public async ValueTask<ContextBlock> ResolveAsync(string key, ContextProviderRegistration registration, AIContextProvider.InvokingContext context, CancellationToken ct)
    {
        var options = registration.Options;

        // The provider's span, beneath the step's, with the event that what it supplied was recorded or read back (design 11, section 2; WP-8.1).
        using var span = Diagnostics.AgentSpans.StartChild(Diagnostics.PrismAgentsTelemetryNames.Spans.Context, _run, Step);
        span?.SetTag(Diagnostics.PrismAgentsTelemetryNames.Attributes.ContextProvider, key);
        if (Find(key, options.Cadence) is { } recorded)
        {
            var replayed = ContextBlock.FromJson(recorded.Content);
            Note(key, recorded.Step, options.Cadence, recorded.ContentSha256, replayed, replayed: true);
            Supplied(span, key, recorded.Step, recorded.ContentSha256, replayed, fromJournal: true);
            return ContextBlock.FromJson(recorded.Content);
        }

        ContextBlock block;
        IReadOnlyList<SourceReference> sources = [];
        var asked = _time.GetTimestamp();
        try
        {
            using var timeout = new CancellationTokenSource(options.Timeout, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            var input = ProviderInput();
            var probe = FrameworkContext.Invoking(Scoped(context.Agent), context.Session, new AIContext { Messages = input });
            var supplied = await registration.Provider.InvokingAsync(probe, linked.Token);
            var added = (supplied.Messages ?? []).Where(m => !input.Any(i => ReferenceEquals(i, m))).ToList();
            block = ContextBlock.Of(key, supplied.Instructions, added, supplied.Tools, options.MaxTokens);

            // The sources of the passages the provider supplied, as it attached them, recorded with the item (design 07, section 6.6; CTX-7).
            sources = [.. added.SelectMany(KnowledgeSources.Of)];
            if (block.DroppedTools.Count > 0)
            {
                _logger.LogWarning("The context provider {Key} of the agent {Agent} supplied the tools {Tools}; a tool the agent was not given is dropped (SEC-2).",
                    key, _agent.Name, string.Join(", ", block.DroppedTools));
            }
        }
        catch (OperationCanceledException exception) when (!ct.IsCancellationRequested)
        {
            block = Failed(key, options, $"did not answer within its time limit of {options.Timeout:c}", exception, span);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not ContextProviderFailedException)
        {
            // A provider that names its failure with an error of the catalogue, such as a knowledge source's timeout, refusal or outage, is
            // reported in its words (design 07, section 6.8); any other by the kind of its exception alone.
            var reason = exception is AgentException named ? $"failed: {exception.GetType().Name}: {named.Error.Message}" : $"failed: {exception.GetType().Name}";
            block = Failed(key, options, reason, exception, span);
        }

        (Diagnostics.StepTelemetry.Current?.Metrics ?? Diagnostics.AgentMetrics.Shared).ContextProvided(_run.Tenant, key, _time.GetElapsedTime(asked));
        var content = block.ToJson();
        await _store.RecordAsync(_run.Tenant, _run.Id,
            [new NewContextItem
            {
                Step = Step, ProviderKey = key, Cadence = options.Cadence, Content = content, Tokens = block.Tokens, CreatedAt = _time.GetUtcNow(),
                Sources = sources.Count == 0 ? null : KnowledgeSources.ToJson(sources),
            }], ct);
        var sha256 = Sha256(content);
        Note(key, Step, options.Cadence, sha256, block, replayed: false);
        Supplied(span, key, Step, sha256, block, fromJournal: false);
        return block;
    }

    // What a provider supplied, on its span: the item's step, hash, tokens and whether it was read back, with the content itself only when content
    // is captured, after the redactor; and its log record, which carries no content.
    private void Supplied(System.Diagnostics.Activity? span, string key, int step, string sha256, ContextBlock block, bool fromJournal)
    {
        var items = block.Text is null ? 0 : 1;
        if (span is not null)
        {
            span.SetTag(Diagnostics.PrismAgentsTelemetryNames.Attributes.ContextItems, items);
            span.SetTag(Diagnostics.PrismAgentsTelemetryNames.Attributes.ContextTokens, block.Tokens);
            span.SetTag(Diagnostics.PrismAgentsTelemetryNames.Attributes.Replayed, fromJournal);
            span.AddEvent(new System.Diagnostics.ActivityEvent(Diagnostics.PrismAgentsTelemetryNames.Events.ContextSupplied, tags: new System.Diagnostics.ActivityTagsCollection
            {
                [Diagnostics.PrismAgentsTelemetryNames.Attributes.Step] = step,
                ["prism.context.sha256"] = sha256,
                [Diagnostics.PrismAgentsTelemetryNames.Attributes.ContextTokens] = block.Tokens,
                [Diagnostics.PrismAgentsTelemetryNames.Attributes.Replayed] = fromJournal,
            }));
            Diagnostics.StepTelemetry.Current?.Capture.Put(span, Diagnostics.PrismAgentsTelemetryNames.Attributes.ContextContent, block.Text);
        }

        Diagnostics.AgentLog.ContextSupplied(Diagnostics.StepTelemetry.Current?.Logger ?? _logger, key, items, block.Tokens, fromJournal);
    }

    /// <summary>Tells each provider what the run said, once the run has ended (design 07, section 4): the run's input as the request, and what
    /// the run produced as the response. A provider's failure here is logged and ends nothing.</summary>
    /// <param name="agent">The step's agent.</param>
    /// <param name="session">The step's session.</param>
    /// <param name="produced">What the last step produced, which the history does not hold yet.</param>
    /// <param name="ct">Cancels the calls.</param>
    /// <returns>A task that completes when every provider has been told.</returns>
    public async ValueTask ForwardRunEndAsync(AIAgent agent, AgentSession session, IReadOnlyList<ChatMessage> produced, CancellationToken ct)
    {
        var request = _history.Where(m => m.Run == _run.Id && m.Step is null).Select(m => m.ToChatMessage()).ToList();
        var response = _history.Where(m => m.Run == _run.Id && m.Step is not null).Select(m => m.ToChatMessage()).Concat(produced).ToList();
        var scoped = Scoped(agent);
        var keys = ContextProviderKeys.Of(_agent.Context.Registrations);
        for (var i = 0; i < _agent.Context.Registrations.Count; i++)
        {
            try
            {
                await _agent.Context.Registrations[i].Provider.InvokedAsync(FrameworkContext.Invoked(scoped, session, request, response), ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(exception, "The context provider {Key} of the agent {Agent} failed to store what the run {Run} said; the run's end stands.",
                    keys[i], _agent.Name, _run.Id);
            }
        }
    }

    // The messages a provider is asked with: earlier runs' history as history, and the run's own messages, its input first, as the messages
    // the run was given, which a provider's default filter reads.
    private List<ChatMessage> ProviderInput() =>
        [.. _history.Select(m => m.Run == _run.Id
            ? m.ToChatMessage()
            : m.ToChatMessage().WithAgentRequestMessageSource(AgentRequestMessageSourceType.ChatHistory, nameof(StepContextJournal)))];

    private ContextItemRecord? Find(string key, ContextCadence cadence)
    {
        if (cadence == ContextCadence.Step)
        {
            return _items.GetValueOrDefault((Step, key));
        }

        return _items.Values.Where(i => string.Equals(i.ProviderKey, key, StringComparison.Ordinal) && i.Cadence == ContextCadence.Run).MinBy(i => i.Step);
    }

    private ContextBlock Failed(string key, ContextProviderOptions options, string reason, Exception exception, System.Diagnostics.Activity? span)
    {
        var message = $"The context provider '{key}' of the agent '{_agent.Name}' {reason}.";
        Diagnostics.AgentSpans.Fail(span, options.OnFailure == ContextProviderFailure.FailRun ? AgentErrorCodes.KnowledgeUnavailable : null, "failed");
        if (options.OnFailure == ContextProviderFailure.FailRun)
        {
            throw new ContextProviderFailedException(key, message, exception);
        }

        _logger.LogWarning(exception, "{Message} The run goes on without its context (Continue).", message);
        return ContextBlock.Failed(key, reason);
    }

    private void Note(string key, int step, ContextCadence cadence, string sha256, ContextBlock block, bool replayed)
    {
        var index = _agent.Context.Registrations.Count == 0 ? 0 : ContextProviderKeys.Of(_agent.Context.Registrations).ToList().IndexOf(key);
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("key", key);
            w.WriteNumber("step", step);
            w.WriteString("cadence", cadence.ToString().ToLowerInvariant());
            w.WriteString("sha256", sha256);
            w.WriteNumber("tokens", block.Tokens);
            w.WriteBoolean("replayed", replayed);
            if (block.Failure is { } failure)
            {
                w.WriteString("failure", failure);
            }

            w.WriteEndObject();
        }

        lock (_gate)
        {
            _notes[index] = JsonElement.Parse(buffer.WrittenSpan);
            var manifest = new ArrayBufferWriter<byte>();
            using (var w = new Utf8JsonWriter(manifest))
            {
                w.WriteStartArray();
                foreach (var note in _notes.Values)
                {
                    note.WriteTo(w);
                }

                w.WriteEndArray();
            }

            _context.ManifestParts[ManifestPart] = JsonElement.Parse(manifest.WrittenSpan);
        }
    }

    private static string Sha256(JsonElement content) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content.GetRawText())));

    /// <summary>The step's agent as a provider is handed it: it answers <see cref="MemoryScope"/> with the run's scope, <see cref="ISourceRegistry"/>
    /// with the step's source registry and <see cref="IServiceProvider"/> with the host's services, and is otherwise the
    /// step's agent.</summary>
    private sealed class RunScopedAgent(AIAgent inner, MemoryScope scope, ISourceRegistry? sources, IServiceProvider services) : DelegatingAIAgent(inner)
    {
        public override object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceKey is not null ? base.GetService(serviceType, serviceKey)
            : serviceType == typeof(MemoryScope) ? scope
            : serviceType == typeof(ISourceRegistry) && sources is not null ? sources
            : serviceType == typeof(IServiceProvider) ? services
            : base.GetService(serviceType, serviceKey);
    }
}
