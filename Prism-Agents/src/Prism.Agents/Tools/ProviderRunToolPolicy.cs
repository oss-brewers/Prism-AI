using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents.Audit;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools.Pipeline;
using Prism.Gateway;
using ToolVerdict = Prism.Agents.Tools.Pipeline.ToolVerdict;

namespace Prism.Agents.Tools;

/// <summary>The policy of the tools a model's provider runs itself (design 05, section 10; design 10, section 14; SBX-15): a code interpreter, a
/// web search, an MCP server the provider connects to. Such a call never reaches the tool pipeline, because the provider has made it before the
/// response arrives, so the policy acts on the declaration before the request and on the report after it.</summary>
/// <remarks>
/// <list type="bullet">
/// <item>When an agent is built: each tool must be of a known kind, enabled once, and offered by every model the agent could be answered from
/// (<see cref="Check"/>, <see cref="CheckModels"/>).</item>
/// <item>Before each step's request: a hosted tool the definition enables is screened by the tool pipeline's screener (WP-2.2) with the origin
/// <see cref="ToolCallOrigin.Provider"/>, through the tenant's and the deployment's tool policy (as the tool <c>hosted_&lt;kind&gt;</c>, of the
/// highest risk class, since what it does is visible outside the deployment) and the tenant's permission of the kind; one that is not allowed,
/// and any tool that is not a function and was not allowed, is removed from the request (<see cref="OfferAsync"/>), and again beneath the hooks,
/// just before the gateway (<see cref="Strip"/>). A failure to read the policy removes every hosted tool.</item>
/// <item>After the response: each call the provider reports is audited as <c>tool.call</c> with the origin <c>Provider</c>, and recorded in the
/// step's request manifest with the response at T1 (<see cref="RecordAsync"/>).</item>
/// </list>
/// What cannot be done is what the design says: approval before the call, and a guard on its destination; that is why every kind is refused
/// by default.
/// </remarks>
internal static class ProviderRunToolPolicy
{
    private static readonly JsonElement AnySchema = JsonElement.Parse("""{"type":"object"}""");

    /// <summary>The name under which a kind of hosted tool meets the tool policy: <c>hosted_code_interpreter</c>, <c>hosted_web_search</c> or
    /// <c>hosted_mcp_server</c>. A deployment's or a tenant's <c>Tools:Allowed</c> names it to permit it.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The name.</returns>
    public static string ToolName(HostedToolKind kind) => kind switch
    {
        HostedToolKind.CodeInterpreter => "hosted_code_interpreter",
        HostedToolKind.WebSearch => "hosted_web_search",
        _ => "hosted_mcp_server",
    };

    /// <summary>The descriptor a kind of hosted tool is screened with: destructive, since the provider runs it outside the deployment.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The descriptor.</returns>
    public static ToolDescriptor Describe(HostedToolKind kind) => new()
    {
        Name = ToolName(kind),
        Description = $"A tool the model's provider runs itself: {kind}.",
        ParameterSchema = AnySchema,
        Risk = ToolRisk.Destructive,
    };

    /// <summary>The checks of a definition's hosted tools that need no service: each is of a known kind, and none is enabled twice.</summary>
    /// <param name="definition">The definition.</param>
    /// <returns>The errors.</returns>
    public static IEnumerable<ConfigurationError> Check(AgentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < definition.HostedTools.Count; i++)
        {
            var tool = definition.HostedTools[i];
            if (tool is null || HostedTools.KindOf(tool) is null)
            {
                yield return new(AgentErrorCodes.ToolInvalid, $"HostedTools[{i}]", $"'{tool?.GetType().Name ?? "null"}' is not a tool a model's provider runs.",
                    "Enable a HostedCodeInterpreterTool, a HostedWebSearchTool or a HostedMcpServerTool; add a function with AddTool.");
            }
            else if (!seen.Add(HostedTools.KeyOf(tool)))
            {
                yield return new(AgentErrorCodes.ToolInvalid, $"HostedTools[{i}]", $"The hosted tool {HostedTools.KindOf(tool)} is enabled twice.", "Enable each hosted tool once.");
            }
        }
    }

    /// <summary>The check against the models the agent could be answered from (plan 07, WP-6.10): every model offers every kind enabled.</summary>
    /// <param name="definition">The definition.</param>
    /// <param name="models">The models of the route and the fallbacks.</param>
    /// <param name="support">What the host says each model offers; none offers anything when null.</param>
    /// <param name="setting">The setting that names a model.</param>
    /// <returns>The errors.</returns>
    public static IEnumerable<ConfigurationError> CheckModels(AgentDefinition definition, IReadOnlyList<ModelDescriptor> models, IHostedToolSupport? support,
        Func<ModelRef, string> setting)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(models);
        ArgumentNullException.ThrowIfNull(setting);
        var kinds = definition.HostedTools.Select(HostedTools.KindOf).OfType<HostedToolKind>().Distinct().ToList();
        foreach (var model in models)
        {
            foreach (var kind in kinds.Where(k => support?.Offers(model, k) != true))
            {
                yield return new(AgentErrorCodes.ModelCapabilityMissing, setting(model.Reference), $"The model {model.Reference} does not offer the hosted tool {kind}, which the agent enables.",
                    support is null
                        ? "Register an IHostedToolSupport that says which models offer it (Prism Gateway's descriptor does not declare hosted tools yet), or remove the hosted tool."
                        : "Use a model whose provider runs the tool, or remove the hosted tool.");
            }
        }
    }

    /// <summary>The hosted tools of the definition that a step may offer: those the tool pipeline's screener allows for the run's tenant, at the
    /// settings version the run started with.</summary>
    /// <param name="run">The run.</param>
    /// <param name="agent">The run's agent.</param>
    /// <param name="step">The step.</param>
    /// <param name="services">The host's services.</param>
    /// <param name="logger">Where a refusal is reported.</param>
    /// <param name="ct">Cancels the screening.</param>
    /// <returns>The tools, in the definition's order.</returns>
    public static async ValueTask<IReadOnlyList<AITool>> PermittedAsync(RunRecord run, AgentDefinition agent, int step, IServiceProvider services, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(services);
        if (agent.HostedTools.Count == 0)
        {
            return [];
        }

        var seams = ToolScreeningSeams.Of(services);
        var screener = new ToolCallScreener([ToolPolicyStage.Instance, ProviderRunToolStage.Instance], seams.StageTimeout, services.GetService<TimeProvider>() ?? TimeProvider.System, logger);
        var permitted = new List<AITool>();
        var empty = JsonElement.Parse("{}");
        foreach (var tool in agent.HostedTools)
        {
            if (HostedTools.KindOf(tool) is not { } kind)
            {
                continue;
            }

            var descriptor = Describe(kind);
            var (verdict, _) = await screener.ScreenAsync(new ToolScreeningCall
            {
                Run = run,
                Agent = agent,
                Step = step,
                CallId = "hosted:" + descriptor.Name,
                Tool = descriptor.Name,
                Binding = new ToolBinding(new HostedToolStandIn(descriptor), descriptor),
                ModelArguments = empty,
                Arguments = empty,
                Origin = ToolCallOrigin.Provider,
                Services = services,
            }, ct);
            if (verdict is ToolVerdict.Allow)
            {
                permitted.Add(tool);
            }
            else
            {
                logger.LogInformation("The hosted tool {Kind} of the agent {Agent} is not offered in step {Step} of the run {Run}: {Verdict}.", kind, agent.Name, step, run.Id, verdict);
            }
        }

        return permitted;
    }

    /// <summary>The options of a step's request with its hosted tools: those permitted added, and every other tool that is not a function
    /// removed.</summary>
    /// <param name="options">The options, with the step's functions.</param>
    /// <param name="permitted">The hosted tools the step may offer.</param>
    /// <returns>The options; a copy where anything changed.</returns>
    public static ChatOptions? Apply(ChatOptions? options, IReadOnlyList<AITool> permitted)
    {
        ArgumentNullException.ThrowIfNull(permitted);
        var stripped = Strip(options, permitted);
        var missing = permitted.Where(p => stripped?.Tools?.Any(t => t is not AIFunctionDeclaration && Same(t, p)) != true).ToList();
        if (missing.Count == 0)
        {
            return stripped;
        }

        var offered = ReferenceEquals(stripped, options) ? stripped?.Clone() ?? new ChatOptions() : stripped!;
        offered.Tools = [.. offered.Tools ?? [], .. missing];
        return offered;
    }

    /// <summary>The options of a request with every tool that is not a function and not permitted removed: what reaches the gateway.</summary>
    /// <param name="options">The options.</param>
    /// <param name="permitted">The hosted tools the step may offer.</param>
    /// <returns>The options; a copy where a tool was removed.</returns>
    public static ChatOptions? Strip(ChatOptions? options, IReadOnlyList<AITool> permitted)
    {
        ArgumentNullException.ThrowIfNull(permitted);
        // A permitted tool is kept once: a second of the same key, whoever added it, is removed with the tools that are not permitted.
        if (options?.Tools is not { Count: > 0 } tools
            || (tools.All(t => t is AIFunctionDeclaration || permitted.Any(p => Same(t, p)))
                && tools.Where(t => t is not AIFunctionDeclaration).Select(HostedTools.KeyOf).Distinct(StringComparer.Ordinal).Count() == tools.Count(t => t is not AIFunctionDeclaration)))
        {
            return options;
        }

        var narrowed = options.Clone();
        var hosted = new HashSet<string>(StringComparer.Ordinal);
        narrowed.Tools = [.. tools.Where(t => t is AIFunctionDeclaration || (permitted.Any(p => Same(t, p)) && hosted.Add(HostedTools.KeyOf(t))))];
        if (narrowed.Tools.Count == 0)
        {
            narrowed.Tools = null;
            narrowed.ToolMode = null;
        }

        return narrowed;
    }

    /// <summary>The step's offer of hosted tools: screens the definition's for the run, keeps them on the chain's context for the last check
    /// before the gateway, and applies them to the options.</summary>
    /// <param name="context">The run's chain context.</param>
    /// <param name="run">The run.</param>
    /// <param name="agent">The run's agent.</param>
    /// <param name="services">The host's services.</param>
    /// <param name="options">The step's options, with its functions.</param>
    /// <param name="logger">Where a refusal is reported.</param>
    /// <param name="ct">Cancels the screening.</param>
    /// <returns>The options to send.</returns>
    public static async ValueTask<ChatOptions?> OfferAsync(Models.RunModelContext context, RunRecord run, AgentDefinition agent, IServiceProvider? services, ChatOptions? options,
        ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var permitted = services is null ? [] : await PermittedAsync(run, agent, context.Step, services, logger, ct);
        context.HostedTools = permitted;
        return Apply(options, permitted);
    }

    /// <summary>Audits the calls the provider reports in a response, and records them, with the hosted tools offered, in the step's request
    /// manifest (design 06, section 11): each with the origin <c>provider</c>. Called before T1, as the denials are audited, so that a stop
    /// between the two loses no record; a step stopped before T1 asks the model again, and what the provider did again is audited again.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="run">The run.</param>
    /// <param name="agent">The run's agent.</param>
    /// <param name="step">The step.</param>
    /// <param name="response">The model's response.</param>
    /// <param name="offered">The hosted tools the request offered.</param>
    /// <param name="manifest">The step's request manifest so far.</param>
    /// <param name="logger">Where a call of a tool that was not offered is reported.</param>
    /// <param name="ct">Cancels the writes.</param>
    /// <returns>The manifest, with the hosted tools offered and the calls reported; unchanged when there are none.</returns>
    public static async ValueTask<JsonElement?> RecordAsync(IServiceProvider services, RunRecord run, AgentDefinition agent, int step, ChatResponse response,
        IReadOnlyList<AITool> offered, JsonElement? manifest, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(response);
        var calls = Reported(response, offered);
        if (calls.Count == 0 && offered.Count == 0)
        {
            return manifest;
        }

        var audit = services.GetService<IAuditWriter>();
        var now = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        foreach (var call in calls)
        {
            if (!call.Offered)
            {
                logger.LogWarning("The provider reported a call {CallId} of the hosted tool {Tool} in step {Step} of the run {Run}, which the request did not offer.",
                    call.CallId, call.Tool, step, run.Id);
            }

            if (audit is null)
            {
                continue;
            }

            // The fields of a tool call's record (design 09, section 8.1), with its origin; the provider made one attempt, as far as it reports.
            var details = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["step"] = step.ToString(CultureInfo.InvariantCulture),
                ["call_id"] = call.CallId,
                ["origin"] = nameof(ToolCallOrigin.Provider),
                ["verdict"] = call.Offered ? "allow" : "not_offered",
                ["risk"] = nameof(ToolRisk.Destructive),
                ["attempt"] = "1",
                ["result"] = call.ResultSha256 is null ? "not_reported" : "reported",
                ["arguments_sha256"] = call.ArgumentsSha256,
            };
            if (call.ResultSha256 is { } result)
            {
                details["result_sha256"] = result;
            }

            await audit.WriteAsync(run.Tenant, new AuditRecordDraft
            {
                ActorKind = AuditActorKinds.Agent,
                ActorId = agent.Name,
                Action = AuditActions.ToolCall,
                TargetKind = "tool",
                TargetId = call.Tool,
                Outcome = AuditOutcomes.Succeeded,
                Run = run.Id,
                Details = details,
                At = now,
            }, ct);
        }

        return Manifest(manifest, offered, calls);
    }

    /// <summary>The calls a provider reports in a response: every tool call that is not a function's, with whether a result was reported.</summary>
    /// <param name="response">The response.</param>
    /// <param name="offered">The hosted tools the request offered.</param>
    /// <returns>The calls, in order.</returns>
    public static IReadOnlyList<ProviderCall> Reported(ChatResponse response, IReadOnlyList<AITool> offered)
    {
        ArgumentNullException.ThrowIfNull(response);
        var contents = response.Messages.SelectMany(m => m.Contents).ToList();
        var results = contents.OfType<ToolResultContent>().Where(r => r is not FunctionResultContent).GroupBy(r => r.CallId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => Sha256(g.First()), StringComparer.Ordinal);
        var offeredKinds = offered.Select(HostedTools.KindOf).OfType<HostedToolKind>().ToHashSet();
        return
        [
            .. contents.OfType<ToolCallContent>().Where(c => c is not FunctionCallContent).Select(c =>
            {
                var (tool, kind) = Describe(c);
                return new ProviderCall(c.CallId, tool, kind is { } k && offeredKinds.Contains(k), Sha256(c), results.GetValueOrDefault(c.CallId));
            }),
        ];
    }

    private static (string Tool, HostedToolKind? Kind) Describe(ToolCallContent call) => call switch
    {
        CodeInterpreterToolCallContent => (ToolName(HostedToolKind.CodeInterpreter), HostedToolKind.CodeInterpreter),
        WebSearchToolCallContent => (ToolName(HostedToolKind.WebSearch), HostedToolKind.WebSearch),
        McpServerToolCallContent mcp => ($"{ToolName(HostedToolKind.McpServer)}:{mcp.ServerName}/{mcp.Name}", HostedToolKind.McpServer),
        _ => ("hosted:" + call.GetType().Name, null),
    };

    // A provider's call and its result are named by their hash, never kept (SEC-13). A content the serialiser does not know is named by its type.
    private static string Sha256(AIContent content)
    {
        string text;
        try
        {
            text = JsonSerializer.Serialize(content, AIJsonUtilities.DefaultOptions.GetTypeInfo<AIContent>());
        }
        catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException)
        {
            text = content.GetType().FullName ?? content.GetType().Name;
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static bool Same(AITool tool, AITool permitted) =>
        ReferenceEquals(tool, permitted) || (HostedTools.KindOf(tool) is not null && string.Equals(HostedTools.KeyOf(tool), HostedTools.KeyOf(permitted), StringComparison.Ordinal));

    private static JsonElement Manifest(JsonElement? manifest, IReadOnlyList<AITool> offered, IReadOnlyList<ProviderCall> calls)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            if (manifest is { ValueKind: JsonValueKind.Object } existing)
            {
                foreach (var property in existing.EnumerateObject().Where(p => p.Name is not ("hosted_tools" or "provider_calls")))
                {
                    property.WriteTo(w);
                }
            }

            w.WriteStartArray("hosted_tools");
            foreach (var kind in offered.Select(HostedTools.KindOf).OfType<HostedToolKind>())
            {
                w.WriteStringValue(ToolName(kind));
            }

            w.WriteEndArray();
            w.WriteStartArray("provider_calls");
            foreach (var call in calls)
            {
                w.WriteStartObject();
                w.WriteString("call_id", call.CallId);
                w.WriteString("tool", call.Tool);
                w.WriteString("origin", "provider");
                w.WriteBoolean("offered", call.Offered);
                w.WriteBoolean("result_reported", call.ResultSha256 is not null);
                w.WriteString("arguments_sha256", call.ArgumentsSha256);
                if (call.ResultSha256 is { } result)
                {
                    w.WriteString("result_sha256", result);
                }
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return JsonElement.Parse(buffer.WrittenSpan);
    }

    /// <summary>The function a hosted tool is screened as: its descriptor, never invoked.</summary>
    private sealed class HostedToolStandIn(ToolDescriptor descriptor) : AIFunction
    {
        public override string Name => descriptor.Name;

        public override string Description => descriptor.Description;

        public override JsonElement JsonSchema => descriptor.ParameterSchema;

        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A tool a model's provider runs is run by the provider, never by Prism-Agents.");
    }
}

/// <summary>A call a model's provider reports having made with a tool it runs (design 05, section 10).</summary>
/// <param name="CallId">The provider's identifier of the call.</param>
/// <param name="Tool">The tool, as <c>hosted_&lt;kind&gt;</c>, or <c>hosted_mcp_server:&lt;server&gt;/&lt;tool&gt;</c>.</param>
/// <param name="Offered">Whether the request offered a tool of its kind.</param>
/// <param name="ArgumentsSha256">The SHA-256 of the call as the provider reported it.</param>
/// <param name="ResultSha256">The SHA-256 of the result the provider reported; null when it reported none.</param>
internal sealed record ProviderCall(string CallId, string Tool, bool Offered, string ArgumentsSha256, string? ResultSha256);

/// <summary>The tenant's permission of a kind of hosted tool (design 05, section 10; SBX-15): the tenant's settings permit or forbid each kind,
/// and forbid all by default. It screens the declaration of a hosted tool before a step's request, after the tool policy; a store that cannot be
/// read fails it, which removes the tool.</summary>
internal sealed class ProviderRunToolStage : IToolScreeningStage
{
    public static ProviderRunToolStage Instance { get; } = new();

    public string Name => "the tenant's permission of hosted tools";

    public async ValueTask<ToolVerdict> ScreenAsync(ToolScreeningCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var kind = Enum.GetValues<HostedToolKind>().First(k => ProviderRunToolPolicy.ToolName(k) == call.Tool);
        var settings = await PolicyServices.Of(call.Services).Settings.GetAsync(call.Run.Tenant, call.Run.SettingsVersion, ct);
        return settings.Settings.Tools.HostedTools.Contains(kind)
            ? ToolVerdict.Allow.Unchanged
            : new ToolVerdict.Deny(AgentErrorCodes.PolicyNotPermitted, $"The tenant does not permit the hosted tool {kind}.");
    }
}
