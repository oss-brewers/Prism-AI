using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Prism.Agents.Tools;
using Prism.Gateway;

namespace Prism.Agents.Definition;

/// <summary>Writes an agent's definition (design 04, section 2; AGT-1). A mistake is not thrown where it is made: <see cref="Build"/>
/// reports every problem of the definition at once, each with the member it concerns and the fix (EXT-3).</summary>
public sealed class AgentBuilder
{
    private readonly List<ConfigurationError> _pending = [];
    private readonly List<ModelRef> _fallbacks = [];
    private readonly List<ToolBinding> _tools = [];
    private readonly List<ContextProviderRegistration> _providers = [];
    private IChatReducer? _contextStrategy;
    private readonly List<ApprovalRule> _rules = [];
    private readonly List<Guardrails.IInputGuardrail> _inputGuardrails = [];
    private readonly List<Guardrails.IToolCallGuardrail> _toolCallGuardrails = [];
    private readonly List<Guardrails.IOutputGuardrail> _outputGuardrails = [];
    private readonly Dictionary<string, ApprovalRule> _escalations = new(StringComparer.Ordinal);
    private Guardrails.OutputRelease _outputRelease;
    private readonly List<(IToolProvider Provider, IReadOnlyList<string>? Names)> _toolProviders = [];
    private IToolSelector? _toolSelector;
    private ToolSelectorFailure _onToolSelectorFailure;
    private string? _version;
    private string? _description;
    private string _instructions = string.Empty;
    private ModelTarget? _model;
    private ModelParameters _parameters = new();
    private RunLimits _limits;
    private OutputSchema? _output;
    private Sandbox.SandboxPolicy? _sandbox;
    private readonly List<AITool> _hostedTools = [];
    private readonly List<Hooks.IRunHook> _runHooks = [];
    private readonly List<Hooks.IModelCallHook> _modelCallHooks = [];
    private readonly List<Hooks.IToolCallHook> _toolCallHooks = [];
    private TimeSpan _hookTimeout = Hooks.HookSet.DefaultTimeout;
    private readonly List<DelegateBinding> _delegates = [];
    private readonly List<string> _handoffs = [];
    private HandoffHistory _handoffHistory;

    /// <summary>Starts the definition of an agent, with the design's default limits.</summary>
    /// <param name="name">The agent's name: lower-case letters, digits, hyphens and underscores, at most 64 characters.</param>
    public AgentBuilder(string name)
        : this(name, RunLimits.Default)
    {
    }

    // The catalogue starts a builder from the deployment's default limits (Prism:Agents:Limits).
    internal AgentBuilder(string name, RunLimits defaultLimits)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        _limits = defaultLimits;
    }

    /// <summary>The agent's name.</summary>
    public string Name { get; }

    /// <summary>Names the version. Without one, the version is derived from the configuration hash, so that a changed definition gets a new
    /// version without anyone remembering to raise it (design 04, section 2.1).</summary>
    /// <param name="version">The version.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder WithVersion(string version)
    {
        _version = version;
        return this;
    }

    /// <summary>Describes the agent for people.</summary>
    /// <param name="description">The description.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder WithDescription(string description)
    {
        _description = description;
        return this;
    }

    /// <summary>Sets the instructions the model is given.</summary>
    /// <param name="instructions">The instructions.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder WithInstructions(string instructions)
    {
        _instructions = instructions ?? string.Empty;
        return this;
    }

    /// <summary>Uses a model of Prism Gateway.</summary>
    /// <param name="model">The model, <c>connection/model</c>, such as <c>anthropic/claude-sonnet-5-5</c>.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder UseModel(string model)
    {
        if (ModelRef.TryParse(model, out var reference))
        {
            _model = reference;
        }
        else
        {
            _pending.Add(new(AgentErrorCodes.ConfigurationInvalid, "Model", $"'{model}' is not a model reference.",
                "Write it as 'connection/model', such as 'anthropic/claude-sonnet-5-5'."));
        }

        return this;
    }

    /// <summary>Uses a model, a route or the default chat model of Prism Gateway.</summary>
    /// <param name="target">The target.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder UseModel(ModelTarget target)
    {
        _model = target ?? throw new ArgumentNullException(nameof(target));
        return this;
    }

    /// <summary>Uses a route that the operator or a tenant has defined in Prism Gateway.</summary>
    /// <param name="route">The route's name.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder UseRoute(string route)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(route);
        _model = new ModelTarget.Route(route);
        return this;
    }

    /// <summary>Adds fallback models, tried in order by the gateway after the model or its route.</summary>
    /// <param name="models">The models, <c>connection/model</c>.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder WithFallback(params string[] models)
    {
        ArgumentNullException.ThrowIfNull(models);
        foreach (var model in models)
        {
            if (ModelRef.TryParse(model, out var reference))
            {
                _fallbacks.Add(reference);
            }
            else
            {
                _pending.Add(new(AgentErrorCodes.ConfigurationInvalid, $"FallbackModels[{_fallbacks.Count}]", $"'{model}' is not a model reference.",
                    "Write it as 'connection/model'."));
            }
        }

        return this;
    }

    /// <summary>Sets the model parameters.</summary>
    /// <param name="configure">A change of the parameters, such as <c>p =&gt; p with { Temperature = 0.2f }</c>.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder WithParameters(Func<ModelParameters, ModelParameters> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _parameters = configure(_parameters) ?? throw new InvalidOperationException("The change of the parameters returned null.");
        return this;
    }

    /// <summary>Adds a .NET method as a tool; its name, description and schema come from its signature and its <c>Description</c> attributes
    /// (design 06, section 1; TOOL-1).</summary>
    /// <param name="method">The method.</param>
    /// <param name="risk">The tool's risk class. Required: there is no default (TOOL-6).</param>
    /// <returns>This builder.</returns>
    [RequiresUnreferencedCode("A tool made from a delegate reflects over the delegate's method; pass an AIFunction made with a JsonSerializerOptions of a source-generated context instead.")]
    [RequiresDynamicCode("A tool made from a delegate reflects over the delegate's method; pass an AIFunction made with a JsonSerializerOptions of a source-generated context instead.")]
    public AgentBuilder AddTool(Delegate method, ToolRisk risk) => AddTool(method, risk, static _ => { });

    /// <summary>Adds a .NET method as a tool, with settings of its own (design 06, section 1; TOOL-1).</summary>
    /// <param name="method">The method.</param>
    /// <param name="risk">The tool's risk class. Required: there is no default (TOOL-6).</param>
    /// <param name="configure">The tool's settings, such as <c>tool =&gt; tool.Timeout = TimeSpan.FromSeconds(20)</c>.</param>
    /// <returns>This builder.</returns>
    [RequiresUnreferencedCode("A tool made from a delegate reflects over the delegate's method; pass an AIFunction made with a JsonSerializerOptions of a source-generated context instead.")]
    [RequiresDynamicCode("A tool made from a delegate reflects over the delegate's method; pass an AIFunction made with a JsonSerializerOptions of a source-generated context instead.")]
    public AgentBuilder AddTool(Delegate method, ToolRisk risk, Action<ToolOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(method);
        return AddTool(ToolFunctions.Create(method), risk, configure);
    }

    /// <summary>Adds a function as a tool, with a schema of its own included (design 06, section 1).</summary>
    /// <param name="function">The function.</param>
    /// <param name="risk">The tool's risk class. Required: there is no default (TOOL-6).</param>
    /// <returns>This builder.</returns>
    public AgentBuilder AddTool(AIFunction function, ToolRisk risk) => AddTool(function, risk, static _ => { });

    /// <summary>Adds a function as a tool, with settings of its own (design 06, section 1).</summary>
    /// <param name="function">The function.</param>
    /// <param name="risk">The tool's risk class. Required: there is no default (TOOL-6).</param>
    /// <param name="configure">The tool's settings.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder AddTool(AIFunction function, ToolRisk risk, Action<ToolOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new ToolOptions();
        configure(options);
        _tools.Add(new ToolBinding(function, new ToolDescriptor
        {
            Name = function.Name,
            Description = function.Description,
            ParameterSchema = function.JsonSchema,
            Risk = risk,
            Timeout = options.Timeout,
            Retry = options.Retry,
            ErrorsEndRun = options.ErrorsEndRun,
            MaxResultBytes = options.MaxResultBytes,
            OnOverflow = options.OnOverflow,
            ParallelSafe = options.ParallelSafe,
            RequiresSandbox = options.RequiresSandbox,
            CredentialKinds = [.. options.CredentialKinds],
        }));
        return this;
    }

    /// <summary>Adds a function as a tool, with the risk class that the function itself declares under
    /// <see cref="ToolDescriptor.RiskProperty"/>, as a tool package or an adapter declares it. A function that declares none is refused when the
    /// agent is built, with <c>tool.risk_missing</c>.</summary>
    /// <param name="function">The function.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder AddTool(AIFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        if (DeclaredRisk(function) is { } risk)
        {
            return AddTool(function, risk);
        }

        _pending.Add(new(AgentErrorCodes.ToolRiskMissing, $"Tools[{function.Name}].Risk", $"The tool '{function.Name}' declares no risk class.",
            "Add it with AddTool(function, ToolRisk.ReadOnly | StateChanging | Destructive), or declare the class under the property 'prism.tool.risk'."));
        return this;
    }

    /// <summary>Adds every tool of a provider, such as a tool package (design 06, section 1). The provider describes its tools when the agent
    /// is built, each with its risk class, and creates their functions when a run first calls one.</summary>
    /// <param name="provider">The provider.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder AddTools(IToolProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _toolProviders.Add((provider, null));
        return this;
    }

    /// <summary>Adds some tools of a provider, by name (design 06, section 1).</summary>
    /// <param name="provider">The provider.</param>
    /// <param name="tools">The names of the tools to add; a name the provider does not describe is refused when the agent is built.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder AddTools(IToolProvider provider, params string[] tools)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(tools);
        _toolProviders.Add((provider, [.. tools]));
        return this;
    }

    /// <summary>Chooses, before each step, which of the agent's tools the model is offered (design 06, section 6; TOOL-9). The selector narrows
    /// and never adds; its choice is recorded with the step, so that a replayed step never asks it again.</summary>
    /// <param name="selector">The selector.</param>
    /// <param name="onFailure">What a step offers when the selector throws: no tool (the default), or every tool of the agent.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder WithToolSelector(IToolSelector selector, ToolSelectorFailure onFailure = ToolSelectorFailure.OfferNone)
    {
        _toolSelector = selector ?? throw new ArgumentNullException(nameof(selector));
        _onToolSelectorFailure = onFailure;
        return this;
    }

    /// <summary>Adds a context provider, asked once per run with the default options (design 07, section 4): its contributions are journalled,
    /// delimited as data, held to a time limit of 10 seconds, and its failure ends the run.</summary>
    /// <param name="provider">The provider: any framework <see cref="AIContextProvider"/>.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder AddContextProvider(AIContextProvider provider) => AddContextProvider(provider, ContextProviderOptions.Default);

    /// <summary>Adds a context provider asked with the cadence given (design 07, section 4): once per run, or before every model call.</summary>
    /// <param name="provider">The provider.</param>
    /// <param name="cadence">When it is asked.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder AddContextProvider(AIContextProvider provider, ContextCadence cadence) =>
        AddContextProvider(provider, ContextProviderOptions.Default with { Cadence = cadence });

    /// <summary>Adds a context provider with its options (design 07, section 4): its key, cadence, allowance of tokens, time limit, and what its
    /// failure does.</summary>
    /// <param name="provider">The provider.</param>
    /// <param name="options">How it is asked.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder AddContextProvider(AIContextProvider provider, ContextProviderOptions options)
    {
        _providers.Add(new ContextProviderRegistration(provider ?? throw new ArgumentNullException(nameof(provider)), options ?? throw new ArgumentNullException(nameof(options))));
        return this;
    }

    /// <summary>Adds long-term memory (design 07, section 5; MEM-4): a memory provider is a context provider with a declared scope, journalled like
    /// any other; it is asked before every model call by default. Register the same provider with <c>AddMemoryProvider</c>, so that deleting a
    /// user reaches what it stored.</summary>
    /// <param name="provider">The memory provider.</param>
    /// <param name="options">How it is asked; when null, before every model call, under the key <c>memory</c>, with <see cref="ContextProviderFailure.Continue"/>.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder AddMemory(Memory.MemoryContextProvider provider, ContextProviderOptions? options = null) =>
        AddContextProvider(provider, options ?? new ContextProviderOptions { Key = "memory", Cadence = ContextCadence.Step, OnFailure = ContextProviderFailure.Continue });

    /// <summary>Sets the strategy that keeps the history within the model's window (design 07, section 3; MEM-2): one of
    /// <c>ContextStrategies</c>, or any <see cref="IChatReducer"/>. Without one, <c>ContextStrategies.Automatic()</c>.</summary>
    /// <param name="strategy">The strategy.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder WithContextStrategy(IChatReducer strategy)
    {
        _contextStrategy = strategy ?? throw new ArgumentNullException(nameof(strategy));
        return this;
    }

    /// <summary>Lets the agent call another agent as a tool, <c>delegate_to_&lt;agent&gt;</c>, whose one argument is the task (design 04, section
    /// 10.2; ORC-2). A call runs the agent as a child run, under one budget with this agent's tree; its final output is the call's result.</summary>
    /// <param name="agent">The agent to delegate to, by its name.</param>
    /// <param name="description">What the agent does, which the model reads to decide when to delegate.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder DelegateTo(string agent, string description) => DelegateTo(new DelegateBinding { Agent = agent, Description = description });

    /// <summary>Lets the agent call another agent as a tool, with the delegate's settings: its risk class, the conversation it is given, whether
    /// its failure ends the run and the limit of its result (design 04, section 10.2).</summary>
    /// <param name="binding">The delegate.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder DelegateTo(DelegateBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        _delegates.Add(binding);
        return this;
    }

    /// <summary>Lets the agent hand the conversation to other agents, each offered to the model as the tool <c>handoff_to_&lt;agent&gt;</c> (design
    /// 04, section 10.3; ORC-1). After a handoff the next step runs under the target's definition, in the same run and session.</summary>
    /// <param name="agents">The agents, by name.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder HandOffTo(params string[] agents)
    {
        ArgumentNullException.ThrowIfNull(agents);
        _handoffs.AddRange(agents);
        return this;
    }

    /// <summary>Sets what this agent sees of the tool calls of the agents that held the conversation before it (design 04, section 10.3).</summary>
    /// <param name="history">The filter. Default: <see cref="HandoffHistory.DropHandoffCalls"/>.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder WithHandoffHistory(HandoffHistory history)
    {
        _handoffHistory = history;
        return this;
    }

    /// <summary>Changes the agent's limits, starting from the deployment's defaults (design 04, section 6).</summary>
    /// <param name="configure">A change of the limits, such as <c>limits =&gt; limits with { MaxSteps = 12 }</c>.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder WithLimits(Func<RunLimits, RunLimits> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _limits = configure(_limits) ?? throw new InvalidOperationException("The change of the limits returned null.");
        return this;
    }

    /// <summary>Sets the agent's own sandbox policy for its code tools (design 10, section 2): it may raise the minimum isolation level and
    /// lower the limits and network destinations, and never loosens the deployment's or a tenant's.</summary>
    /// <param name="policy">The policy, such as <c>new SandboxPolicy { MinimumIsolation = SandboxIsolation.VirtualMachine }</c>.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder WithSandbox(Sandbox.SandboxPolicy policy)
    {
        _sandbox = policy ?? throw new ArgumentNullException(nameof(policy));
        return this;
    }

    /// <summary>Enables a tool that the model's provider runs itself (design 05, section 10; SBX-15): a <see cref="HostedCodeInterpreterTool"/>,
    /// a <see cref="HostedWebSearchTool"/> or a <see cref="HostedMcpServerTool"/>. It runs outside the tool pipeline, the sandbox, the outbound
    /// guard and approval, so it is offered only where the run's tenant permits its kind too, and the agent builds only where every model
    /// offers it. What the provider reports of its use is audited with the origin <c>Provider</c>.</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder EnableHostedTool(AITool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        _hostedTools.Add(tool);
        return this;
    }

    /// <summary>Requires structured output of a type, whose JSON schema is derived from the type (design 04, section 9.1; AGT-7).</summary>
    /// <typeparam name="T">The type of the output.</typeparam>
    /// <returns>This builder.</returns>
    [RequiresUnreferencedCode("The schema of the output type is derived by reflection; pass the schema with WithOutput(name, schema, mode) instead.")]
    [RequiresDynamicCode("The schema of the output type is derived by reflection; pass the schema with WithOutput(name, schema, mode) instead.")]
    public AgentBuilder WithOutput<T>() => WithOutput<T>(OutputMode.Native);

    /// <summary>Requires structured output of a type, asked for in a mode of its own (design 04, section 9.1; AGT-7).</summary>
    /// <typeparam name="T">The type of the output.</typeparam>
    /// <param name="mode">How the output is asked for.</param>
    /// <returns>This builder.</returns>
    [RequiresUnreferencedCode("The schema of the output type is derived by reflection; pass the schema with WithOutput(name, schema, mode) instead.")]
    [RequiresDynamicCode("The schema of the output type is derived by reflection; pass the schema with WithOutput(name, schema, mode) instead.")]
    public AgentBuilder WithOutput<T>(OutputMode mode)
    {
        try
        {
            var schema = AIJsonUtilities.CreateJsonSchema(typeof(T), serializerOptions: AIJsonUtilities.DefaultOptions);
            return WithOutput(typeof(T).Name, schema, mode);
        }
        catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            _pending.Add(new(AgentErrorCodes.ConfigurationInvalid, "Output", $"No JSON schema can be derived from the type {typeof(T).Name}: {exception.Message}",
                "Use a type with public properties, or pass the schema with WithOutput(name, schema, mode)."));
            return this;
        }
    }

    /// <summary>Requires structured output that matches a schema (design 04, section 9.1; AGT-7).</summary>
    /// <param name="name">The name of the output.</param>
    /// <param name="schema">The JSON schema.</param>
    /// <param name="mode">How the output is asked for.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder WithOutput(string name, JsonElement schema, OutputMode mode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _output = new OutputSchema { Name = name, Schema = schema.Clone(), Mode = mode };
        return this;
    }

    /// <summary>Requires approval before calls of some tools run (design 08, section 4).</summary>
    /// <param name="configure">The rule, such as <c>rule =&gt; rule.ForRisk(ToolRisk.Destructive).AssignTo("group:support-leads")</c>.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder RequireApproval(Action<ApprovalRuleBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var rule = new ApprovalRuleBuilder();
        configure(rule);
        _rules.Add(rule.Build());
        return this;
    }

    /// <summary>Adds a guardrail on the agent's input (design 06, section 9): it runs after the deployment's, in the order added.</summary>
    /// <param name="guardrail">The guardrail.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder AddGuardrail(Guardrails.IInputGuardrail guardrail)
    {
        ArgumentNullException.ThrowIfNull(guardrail);
        _inputGuardrails.Add(guardrail);
        return this;
    }

    /// <summary>Adds a guardrail on the agent's tool calls (design 06, section 9), and the approval rule whose approvers are asked when it
    /// escalates a call; a guardrail with none that escalates has its call denied.</summary>
    /// <param name="guardrail">The guardrail.</param>
    /// <param name="escalateTo">The approvers of an escalation, such as <c>rule =&gt; rule.AssignTo("group:security")</c>; the tools of the rule
    /// are not used.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder AddGuardrail(Guardrails.IToolCallGuardrail guardrail, Action<ApprovalRuleBuilder>? escalateTo = null)
    {
        ArgumentNullException.ThrowIfNull(guardrail);
        _toolCallGuardrails.Add(guardrail);
        if (escalateTo is not null)
        {
            var rule = new ApprovalRuleBuilder();
            escalateTo(rule);
            _escalations[guardrail.Id ?? string.Empty] = rule.Build();
        }

        return this;
    }

    /// <summary>Adds a guardrail on the agent's output (design 06, section 9).</summary>
    /// <param name="guardrail">The guardrail.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder AddGuardrail(Guardrails.IOutputGuardrail guardrail)
    {
        ArgumentNullException.ThrowIfNull(guardrail);
        _outputGuardrails.Add(guardrail);
        return this;
    }

    /// <summary>Sets when the deltas of the final answer reach the caller: as the model writes them (the default), or only after the output
    /// guardrails have passed the answer (design 06, section 9).</summary>
    /// <param name="release">The release.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder ReleaseOutput(Guardrails.OutputRelease release)
    {
        _outputRelease = release;
        return this;
    }

    /// <summary>Adds a hook before and after each run of the agent (design 04, section 8; AGT-9). Hooks run in registration order before the
    /// operation and in reverse after it, after those registered for the deployment.</summary>
    /// <param name="hook">The hook.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder AddHook(Hooks.IRunHook hook)
    {
        _runHooks.Add(hook ?? throw new ArgumentNullException(nameof(hook)));
        return this;
    }

    /// <summary>Adds a hook before and after each model call of the agent (design 04, section 8; AGT-9).</summary>
    /// <param name="hook">The hook.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder AddHook(Hooks.IModelCallHook hook)
    {
        _modelCallHooks.Add(hook ?? throw new ArgumentNullException(nameof(hook)));
        return this;
    }

    /// <summary>Adds a hook before and after each tool call of the agent (design 04, section 8; AGT-9).</summary>
    /// <param name="hook">The hook.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder AddHook(Hooks.IToolCallHook hook)
    {
        _toolCallHooks.Add(hook ?? throw new ArgumentNullException(nameof(hook)));
        return this;
    }

    /// <summary>Sets how long one hook of the agent may take before it is taken to have vetoed (design 04, section 8; SEC-9). Default: ten
    /// seconds.</summary>
    /// <param name="timeout">The time limit, above zero.</param>
    /// <returns>This builder.</returns>
    public AgentBuilder WithHookTimeout(TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero)
        {
            _pending.Add(new(AgentErrorCodes.ConfigurationInvalid, "Hooks.Timeout", $"The hook time limit {timeout:c} is not above zero.", "Give a time limit above zero, such as TimeSpan.FromSeconds(10)."));
            return this;
        }

        _hookTimeout = timeout;
        return this;
    }

    /// <summary>Builds the definition, after every check that needs nothing of the host: the name, the model, the instructions, the tools and
    /// their risk classes, the approval rules, the output schema and the limits. The checks against the deployment's ceiling and Prism
    /// Gateway's catalogue run when the host starts (design 04, section 2.4).</summary>
    /// <returns>The definition.</returns>
    /// <exception cref="AgentConfigurationException">The definition is not valid; every problem is listed.</exception>
    public AgentDefinition Build()
    {
        var (definition, errors) = Collect(ceiling: null);
        return errors.Count > 0 || definition is null ? throw new AgentConfigurationException(errors, Name) : definition;
    }

    // The definition and every error of it; no definition when it names no model.
    internal (AgentDefinition? Definition, IReadOnlyList<ConfigurationError> Errors) Collect(RunLimits? ceiling)
    {
        // The tools of the delegates and the handoffs are tools of the agent like any other, so that their calls pass the tool pipeline (WP-7.2,
        // WP-7.3). A delegate whose risk class is not set is destructive here; the catalogue derives it from the delegate's tools.
        var (tools, toolErrors) = ToolRegistry.Build([.. _tools, .. Orchestration.OrchestrationTools.Bindings(_delegates, _handoffs.Where(h => h is not null).ToList())], _toolProviders);
        var candidate = new AgentDefinition
        {
            Name = Name,
            Version = _version,
            Description = _description,
            Instructions = _instructions,
            Model = _model ?? new ModelTarget.Default(ModelKind.Chat),
            FallbackModels = _fallbacks,
            Parameters = _parameters,
            Tools = tools,
            ToolSelector = _toolSelector,
            OnToolSelectorFailure = _onToolSelectorFailure,
            Approvals = new ApprovalPolicy { Rules = _rules },
            Guardrails = new Guardrails.GuardrailSet
            {
                Input = _inputGuardrails,
                ToolCalls = _toolCallGuardrails,
                Output = _outputGuardrails,
                Escalations = _escalations,
                Release = _outputRelease,
            },
            Output = _output,
            Limits = _limits,
            Context = new ContextOptions { Registrations = _providers, Strategy = _contextStrategy },
            Sandbox = _sandbox,
            HostedTools = _hostedTools,
            Hooks = _runHooks.Count == 0 && _modelCallHooks.Count == 0 && _toolCallHooks.Count == 0 && _hookTimeout == Hooks.HookSet.DefaultTimeout
                ? Hooks.HookSet.None
                : new Hooks.HookSet { Run = _runHooks, ModelCalls = _modelCallHooks, ToolCalls = _toolCallHooks, Timeout = _hookTimeout },
            Handoffs = _handoffs,
            HandoffHistory = _handoffHistory,
            Delegates = _delegates,
        };
        var errors = new List<ConfigurationError>();
        if (_model is null && !_pending.Any(e => e.Setting == "Model"))
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, "Model", "The agent names no model.", "Call UseModel(\"connection/model\") or UseRoute(\"name\")."));
        }

        errors.AddRange(_pending);
        errors.AddRange(toolErrors);
        errors.AddRange(AgentDefinitionValidator.Check(candidate, ceiling));
        return (_model is null ? null : candidate, errors);
    }

    private static ToolRisk? DeclaredRisk(AIFunction function) =>
        function.AdditionalProperties.TryGetValue(ToolDescriptor.RiskProperty, out var value)
            ? value switch
            {
                ToolRisk risk when Enum.IsDefined(risk) => risk,
                string text when Enum.TryParse<ToolRisk>(text, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) => parsed,
                _ => null,
            }
            : null;
}
