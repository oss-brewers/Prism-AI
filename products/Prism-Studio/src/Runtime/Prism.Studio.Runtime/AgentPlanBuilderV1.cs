using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents;
using Prism.Agents.Contexts;
using Prism.Agents.Definition;
using Prism.Agents.Guardrails;
using Prism.Gateway;
using Prism.Studio.Artefacts;
using Prism.Studio.Plans;

namespace Prism.Studio.Runtime;

/// <summary>The builder of <c>prism.studio/agent/1</c> (L05, section 3.1): each part of the plan becomes a call on Prism-Agents'
/// <see cref="AgentBuilder"/>, in the plan's order, with nothing from the clock, the machine or the request, so that two builds of one artefact
/// give definitions that Prism-Agents hashes alike. Skills are a context provider and tools of the agent's own until Prism-Agents' definition has
/// them (STU-DEP-8); context layers go to a contributor.</summary>
public sealed class AgentPlanBuilderV1(IEnumerable<IAgentPlanContributor> contributors, Tools.ToolSourceRegistry? tools = null,
    Secrets.ISecretReader? secrets = null, IInstructionValues? values = null, IServiceProvider? services = null,
    Guardrails.GuardrailRegistry? guardrails = null) : IAgentPlanBuilder
{
    /// <summary>The group that decides a tool marked "always": every principal that holds <c>approvals.decide</c> in the workspace, which is how
    /// Studio's component caller names it (L06, section 2.1). A plan carries no approvers of its own.</summary>
    public const string DecidersGroup = "studio-deciders";

    /// <summary>The code of a plan that names an MCP server the workspace's tenant has not registered.</summary>
    public const string McpNotRegistered = "studio.runtime.mcp_not_registered";

    /// <summary>The code of a plan with MCP servers in a runtime without Prism-Agents' MCP tools (<c>AddMcpTools</c>).</summary>
    public const string McpUnavailable = "studio.runtime.mcp_unavailable";

    /// <summary>The code of a plan whose tool has a source this runtime does not have.</summary>
    public const string UnknownToolSource = "studio.runtime.unknown_tool_source";

    /// <summary>The code of a plan that uses a part this runtime does not build yet.</summary>
    public const string UnsupportedPart = "studio.runtime.unsupported_part";

    /// <summary>The code of a plan with skills in a runtime without a reader of published artefacts, whose blobs hold the skills.</summary>
    public const string SkillsUnavailable = "studio.runtime.skills_unavailable";

    /// <inheritdoc />
    public string Schema => AgentPlan.Schema;

    /// <inheritdoc />
    public async ValueTask<AgentDefinition> BuildAsync(PublishedArtefact artefact, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(artefact);
        var plan = AgentPlanReader.Read(artefact.Content.Span);
        var builder = new AgentBuilder(plan.Name).WithVersion(artefact.Ref.Version).WithInstructions(plan.Instructions);
        if (plan.Description is { } description)
        {
            builder.WithDescription(description);
        }

        Model(builder, plan.Model);
        Limits(builder, plan.Limits);
        Tools(builder, plan, artefact.Workspace);
        Skills(builder, plan, artefact.Workspace);
        await McpAsync(builder, plan, artefact.Workspace, ct);
        Guardrails(builder, plan, artefact.Workspace);
        Orchestration(builder, plan);
        Sandbox(builder, plan);
        if (plan.Output.Mode == "schema")
        {
            builder.WithOutput(plan.Output.Name!, plan.Output.Schema!.Value, Enum.Parse<OutputMode>(plan.Output.SchemaMode));
        }

        if (plan.Compaction is { } compaction)
        {
            builder.WithContextStrategy(Strategy(compaction, plan.Model));
        }

        builder.ReleaseOutput(Enum.Parse<OutputRelease>(plan.OutputRelease));
        if (InstructionsTemplate.Parse(plan.Instructions) is { References.Count: > 0 } template)
        {
            builder.AddContextProvider(new InstructionsContextProvider(template, values ?? InstructionValues.FromRequest), new ContextProviderOptions
            {
                Key = InstructionsContextProvider.Key,
                Cadence = ContextCadence.Step,
                OnFailure = ContextProviderFailure.Continue,
            });
        }

        var context = new AgentBuildContext(artefact.Workspace, artefact);
        var handled = false;
        foreach (var contributor in contributors)
        {
            if (contributor.Handles(plan))
            {
                await contributor.ApplyAsync(plan, builder, context, ct);
                handled = true;
            }
        }

        if (plan.Context.Count > 0 && !handled)
        {
            throw new AgentBuildException(StudioErrors.Create(StudioErrors.ContextUnavailable,
                $"The agent '{plan.Name}' uses a context layer, and this runtime has no context nodes (AddContextNodes)."));
        }

        return builder.Build();
    }

    private static void Model(AgentBuilder builder, ModelPlan model)
    {
        if (model.Target.StartsWith("route:", StringComparison.Ordinal))
        {
            builder.UseRoute(model.Target[6..]);
        }
        else if (model.Target.StartsWith("default:", StringComparison.Ordinal))
        {
            builder.UseModel(new ModelTarget.Default(Enum.Parse<ModelKind>(model.Target[8..], ignoreCase: true)));
        }
        else
        {
            builder.UseModel(model.Target);
        }

        if (model.Fallbacks.Count > 0)
        {
            builder.WithFallback([.. model.Fallbacks]);
        }

        var parameters = model.Parameters;
        if (parameters != new ModelParametersPlan())
        {
            builder.WithParameters(p => p with
            {
                Temperature = parameters.Temperature is { } t ? (float)t : p.Temperature,
                TopP = parameters.TopP is { } top ? (float)top : p.TopP,
                MaxOutputTokens = parameters.MaxOutputTokens ?? p.MaxOutputTokens,
                ReasoningEffort = parameters.ReasoningEffort ?? p.ReasoningEffort,
                Additional = Additional(p.Additional, parameters),
            });
        }
    }

    // Prism-Agents' parameters have no penalties: they travel as additional options, as Microsoft.Extensions.AI names them.
    private static IReadOnlyDictionary<string, JsonElement> Additional(IReadOnlyDictionary<string, JsonElement> current, ModelParametersPlan plan)
    {
        if (plan.PresencePenalty is null && plan.FrequencyPenalty is null)
        {
            return current;
        }

        var additional = new Dictionary<string, JsonElement>(current, StringComparer.Ordinal);
        if (plan.PresencePenalty is { } presence)
        {
            additional[nameof(ChatOptions.PresencePenalty)] = JsonSerializer.SerializeToElement(presence);
        }

        if (plan.FrequencyPenalty is { } frequency)
        {
            additional[nameof(ChatOptions.FrequencyPenalty)] = JsonSerializer.SerializeToElement(frequency);
        }

        return additional;
    }

    private static void Limits(AgentBuilder builder, Canvas.LimitSettings limits)
    {
        if (limits == new Canvas.LimitSettings())
        {
            return;
        }

        builder.WithLimits(l => l with
        {
            MaxSteps = limits.MaxSteps ?? l.MaxSteps,
            MaxTokens = limits.MaxTokens ?? l.MaxTokens,
            MaxCost = limits.MaxCost ?? l.MaxCost,
            MaxActiveTime = limits.MaxActiveTime ?? l.MaxActiveTime,
            MaxDepth = limits.MaxDepth ?? l.MaxDepth,
            MaxAgents = limits.MaxAgents ?? l.MaxAgents,
        });
    }

    /// <summary>A compaction strategy of the plan, as one of Prism-Agents' context strategies.</summary>
    internal static IChatReducer Strategy(CompactionPlan compaction, ModelPlan model) => compaction.Strategy switch
    {
        "none" => ContextStrategies.None,
        "drop-oldest" or "sliding-window" => ContextStrategies.DropOldest(Math.Max(1, compaction.KeepTurns)),
        "summarise" or "summarize" => ContextStrategies.Summarize(SummaryModel(model), Math.Max(1, compaction.KeepTurns)),
        "automatic" => ContextStrategies.Automatic(SummaryModel(model)),
        _ => throw new AgentBuildException(new Error(UnsupportedPart, $"'{compaction.Strategy}' is not a compaction strategy: none, drop-oldest, summarise or automatic.", ErrorKind.Unprocessable)),
    };

    // The summary is written by the agent's own model target; a route's or a default's first model resolves it.
    private static ModelTarget SummaryModel(ModelPlan model) => model.Target switch
    {
        var t when t.StartsWith("route:", StringComparison.Ordinal) => new ModelTarget.Route(t[6..]),
        var t when t.StartsWith("default:", StringComparison.Ordinal) => new ModelTarget.Default(Enum.Parse<ModelKind>(t[8..], ignoreCase: true)),
        var t => ModelRef.Parse(t),
    };

    // The planned tools as one provider of Prism-Agents, made for each run through their sources; a tool marked "always" waits for a person
    // beyond what the tenant's policy asks for its risk.
    private void Tools(AgentBuilder builder, AgentPlan plan, WorkspaceId workspace)
    {
        if (plan.Tools.Count == 0)
        {
            return;
        }

        var planned = new List<(ToolPlan, Extensions.IToolSource)>(plan.Tools.Count);
        foreach (var tool in plan.Tools)
        {
            var source = tools?.For(tool.Source.Kind)
                         ?? throw new AgentBuildException(new Error(UnknownToolSource, $"The tool '{tool.Ref}' of the agent '{plan.Name}' has the source '{tool.Source.Kind}', which this runtime does not have.", ErrorKind.Unprocessable));
            planned.Add((tool, source));
        }

        builder.AddTools(new Tools.PlannedToolProvider(workspace, planned, secrets));
        var always = plan.Tools.Where(t => t.Approval == ToolApproval.Always).Select(t => t.Descriptor.Name).ToArray();
        if (always.Length > 0)
        {
            builder.RequireApproval(rule => rule.ForTool(always).AssignTo("group:" + DecidersGroup));
        }
    }

    // Each MCP server the plan names is the tenant's registration of that name (Prism-Agents' tenant settings, narrowed to the hosts the
    // deployment lists), with the plan's accepted tools and its pin: a server whose tool list no longer has that hash offers no tool.
    private async ValueTask McpAsync(AgentBuilder builder, AgentPlan plan, WorkspaceId workspace, CancellationToken ct)
    {
        if (plan.Mcp.Count == 0)
        {
            return;
        }

        var pool = services?.GetService<Prism.Agents.Mcp.McpConnectionPool>()
                   ?? throw new AgentBuildException(new Error(McpUnavailable, $"The agent '{plan.Name}' uses MCP servers, and this runtime has no MCP tools: call AddMcpTools on Prism-Agents.", ErrorKind.Unprocessable));
        var tenant = new Prism.Agents.Tenancy.TenantId(workspace.Value);
        var registrations = await Prism.Agents.Mcp.TenantMcpServers.ListAsync(services, tenant, ct);
        foreach (var mcp in plan.Mcp)
        {
            var registration = registrations.FirstOrDefault(r => r.Name == mcp.Server)
                               ?? throw new AgentBuildException(new Error(McpNotRegistered, $"The agent '{plan.Name}' uses the MCP server '{mcp.Server}', which the workspace has not registered at a host the deployment lists.", ErrorKind.Unprocessable));
            var provider = await Prism.Agents.Mcp.McpToolProvider.CreateAsync(registration with
            {
                PinnedToolsHash = mcp.PinnedToolsHash,
                AllowedTools = mcp.Tools.Count > 0 ? mcp.Tools : registration.AllowedTools,
            }, pool, tenant, ct);
            builder.AddTools(provider);
        }
    }

    // Each planned guardrail at its stage, answering to <id>@<hash prefix>; an escalation of a tool-call guardrail goes to the approvers the plan
    // names, or to the workspace's deciders.
    private void Guardrails(AgentBuilder builder, AgentPlan plan, WorkspaceId workspace)
    {
        if (plan.Guardrails.Count == 0)
        {
            return;
        }

        if (guardrails is null)
        {
            throw new AgentBuildException(new Error(Runtime.Guardrails.GuardrailRegistry.UnknownGuardrail, $"The agent '{plan.Name}' uses guardrails, and this runtime has none.", ErrorKind.Unprocessable));
        }

        foreach (var guardrail in plan.Guardrails)
        {
            var made = guardrails.Create(guardrail, new Extensions.GuardrailActivation(workspace, services ?? EmptyServices.Instance) { OutputSchema = plan.Output.Schema });
            switch (guardrail.Stage)
            {
                case "input":
                    builder.AddGuardrail((Prism.Agents.Guardrails.IInputGuardrail)made);
                    break;
                case "toolCall":
                    // A role, role:<role>, is the group its members carry (group:role:<role>), which Prism-Agents matches by the caller's role claims.
                    var approvers = guardrail.EscalateTo.Count > 0 ? guardrail.EscalateTo.Select(Kernel.WorkspaceRoles.ToComponentAssignee).ToArray() : ["group:" + DecidersGroup];
                    builder.AddGuardrail((Prism.Agents.Guardrails.IToolCallGuardrail)made, guardrail.OnFinding == "escalate" ? rule => rule.AssignTo(approvers) : null);
                    break;
                default:
                    builder.AddGuardrail((Prism.Agents.Guardrails.IOutputGuardrail)made);
                    break;
            }
        }
    }

    // Delegates and handoff targets by their pinned names (L05, section 3.3; STU-DEP-6): Prism-Agents' bindings carry a name and no version,
    // so the name holds the version the parent was published with. A delegate's risk and description are the plan's, computed at compile time.
    private static void Orchestration(AgentBuilder builder, AgentPlan plan)
    {
        foreach (var d in plan.Delegates)
        {
            builder.DelegateTo(new DelegateBinding
            {
                Agent = d.Agent,
                Description = d.Description,
                Risk = Enum.Parse<Prism.Agents.Tools.ToolRisk>(d.Risk),
                PassConversation = d.PassConversation,
                FailureEndsRun = d.FailureEndsRun,
                MaxResultBytes = d.MaxResultBytes,
            });
        }

        if (plan.Handoffs.Count > 0)
        {
            builder.HandOffTo([.. plan.Handoffs.Select(h => h.Agent)]);
            builder.WithHandoffHistory(Enum.Parse<HandoffHistory>(plan.HandoffHistory));
        }
    }

    // The sandbox's isolation, limits and destinations as Prism-Agents' policy, and its code tool when the plan asks for it; without a sandbox in
    // the plan no code tool is offered.
    private static void Sandbox(AgentBuilder builder, AgentPlan plan)
    {
        if (plan.Sandbox is not { } sandbox)
        {
            return;
        }

        var limits = sandbox.Limits.ValueKind == System.Text.Json.JsonValueKind.Object && sandbox.Limits.EnumerateObject().Any()
            ? System.Text.Json.JsonSerializer.Deserialize<Prism.Agents.Sandbox.SandboxLimits>(sandbox.Limits.GetRawText(), PlanJson.Options)
            : null;
        builder.WithSandbox(new Prism.Agents.Sandbox.SandboxPolicy
        {
            MinimumIsolation = Enum.Parse<Prism.Agents.Sandbox.SandboxIsolation>(sandbox.Isolation),
            Limits = limits,
            NetworkDestinations = sandbox.AllowedDestinations.Count == 0 ? null
                : [.. sandbox.AllowedDestinations.Select(d => Prism.Agents.Sandbox.SandboxDestination.TryParse(d, out var parsed) ? parsed
                    : throw new AgentBuildException(new Error(UnsupportedPart, $"'{d}' is not a sandbox destination: host:port.", ErrorKind.Unprocessable)))],
        });
        if (sandbox.CodeExecution)
        {
            Prism.Agents.Sandbox.CodeExecution.AddCodeExecution(builder);
        }
    }

    private sealed class EmptyServices : IServiceProvider
    {
        public static readonly EmptyServices Instance = new();

        public object? GetService(Type serviceType) => null;
    }

    // The skills (L05, section 8; STU-DEP-8): the list as a context provider asked once a run, which reads nothing of a skill until the model
    // asks; loading, reading and running as the agent's own tools, the script only where the plan has a sandbox.
    private void Skills(AgentBuilder builder, AgentPlan plan, WorkspaceId workspace)
    {
        if (plan.Skills.Count == 0)
        {
            return;
        }

        var blobs = services?.GetService<IPublishedArtifactReader>()
                    ?? throw new AgentBuildException(new Error(SkillsUnavailable, $"The agent '{plan.Name}' uses skills, and this runtime has no reader of published artefacts to read them from.", ErrorKind.Unprocessable));
        var skills = global::Prism.Studio.Runtime.Skills.StudioSkills.ProviderFor(workspace, plan.Skills, plan.Sandbox, blobs, services?.GetService<TimeProvider>());
        builder.AddContextProvider(skills, new ContextProviderOptions
        {
            Key = global::Prism.Studio.Runtime.Skills.StudioSkills.ProviderKey,
            Cadence = ContextCadence.Run,
            OnFailure = ContextProviderFailure.Continue,
        });
        builder.AddTools(skills.Tools);
    }
}
