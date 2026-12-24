using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Gateway;

namespace Prism.Agents.Definition;

/// <summary>The checks of design 04, section 2.4, made when an agent is built and never during a run (EXT-3). Each returns every error it
/// finds, each naming the member of the definition and the fix.</summary>
internal static partial class AgentDefinitionValidator
{
    /// <summary>Every check that needs no service: the name, the instructions, the tools, the approval rules, the output schema and the limits
    /// against the ceiling given.</summary>
    public static IReadOnlyList<ConfigurationError> Check(AgentDefinition definition, RunLimits? ceiling)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var errors = new List<ConfigurationError>();
        if (definition.Name is null || !AgentName().IsMatch(definition.Name))
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, "Name", $"The name '{definition.Name}' is not a valid agent name.",
                $"Use lower-case letters, digits, hyphens and underscores, at most {AgentDefinition.MaxNameLength} characters, such as 'support'."));
        }

        if (definition.Version is { } version && (version.Length is 0 or > 64 || version.Any(char.IsWhiteSpace)))
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, "Version", $"The version '{version}' is not valid.",
                "Use at most 64 characters with no white space, or leave it unset so that it is derived from the configuration hash."));
        }

        if (string.IsNullOrWhiteSpace(definition.Instructions))
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, "Instructions", "The agent has no instructions.", "Call WithInstructions with what the agent is to do."));
        }

        if (definition.Model is null)
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, "Model", "The agent names no model.", "Call UseModel(\"connection/model\") or UseRoute(\"name\")."));
        }

        if (definition.Parameters.ReasoningEffort is { } effort && Models.ModelParameterMapper.ParseEffort(effort) is null)
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, "Parameters.ReasoningEffort", $"The reasoning effort '{effort}' names no effort.",
                $"Use one of: {string.Join(", ", Enum.GetNames<Microsoft.Extensions.AI.ReasoningEffort>())}, or leave it unset."));
        }

        errors.AddRange(CheckTools(definition));
        errors.AddRange(Tools.ProviderRunToolPolicy.Check(definition));
        errors.AddRange(CheckSandbox(definition.Sandbox));
        errors.AddRange(CheckApprovals(definition));
        errors.AddRange(CheckGuardrails(definition));
        errors.AddRange(CheckContext(definition.Context));
        errors.AddRange(CheckOutput(definition.Output));
        errors.AddRange(CheckOrchestration(definition));
        errors.AddRange(RunLimitsRules.Check(definition.Limits, ceiling, "Limits"));
        return errors;
    }

    // Delegates and handoffs (design 04, sections 10.2 and 10.3; WP-7.2, WP-7.3): each names an agent by a valid name, once, never the agent
    // itself for a handoff, and has its tool among the agent's tools. Whether the agent is registered is checked when the host starts.
    private static IEnumerable<ConfigurationError> CheckOrchestration(AgentDefinition definition)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (target, i) in definition.Handoffs.Select((t, i) => (t, i)))
        {
            var key = $"Handoffs[{i}]";
            if (target is null || !AgentName().IsMatch(target))
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, key, $"The handoff target '{target}' is not a valid agent name.", "Name a registered agent, such as 'billing'.");
                continue;
            }

            if (string.Equals(target, definition.Name, StringComparison.Ordinal))
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, key, $"The agent '{target}' hands off to itself.", "Remove it from HandOffTo: the agent holds the conversation already.");
            }
            else if (!seen.Add(target))
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, key, $"The handoff target '{target}' is named twice.", "Name each target once.");
            }
            else if (!definition.Tools.Any(t => t.Function is Orchestration.HandoffFunction h && string.Equals(h.Target, target, StringComparison.Ordinal)))
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, key, $"The handoff to '{target}' has no tool.", "Add handoffs with AgentBuilder.HandOffTo, which adds their tools.");
            }
        }

        seen.Clear();
        foreach (var (binding, i) in definition.Delegates.Select((d, i) => (d, i)))
        {
            var key = $"Delegates[{i}]";
            if (binding?.Agent is null || !AgentName().IsMatch(binding.Agent))
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, key, $"The delegate '{binding?.Agent}' is not a valid agent name.", "Name a registered agent, such as 'researcher'.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(binding.Description))
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, $"{key}.Description", $"The delegate '{binding.Agent}' has no description.",
                    "Say what the agent does: the calling model reads it to decide when to delegate.");
            }

            if (binding.MaxResultBytes is <= 0)
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, $"{key}.MaxResultBytes", $"The result limit of the delegate '{binding.Agent}' is not positive.", "Set it above zero, or leave it unset.");
            }

            if (!seen.Add(binding.Agent))
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, key, $"The delegate '{binding.Agent}' is named twice.", "Name each delegate once.");
            }
            else if (!definition.Tools.Any(t => t.Function is Orchestration.DelegateFunction d && string.Equals(d.Binding.Agent, binding.Agent, StringComparison.Ordinal)))
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, key, $"The delegate '{binding.Agent}' has no tool.", "Add delegates with AgentBuilder.DelegateTo, which adds their tools.");
            }
        }
    }

    /// <summary>The checks against Prism Gateway's catalogue, for a tenant (design 05, section 3; MDL-4): every model of the route and every
    /// fallback is known, declares what the definition needs, and has a price where the agent sets a cost budget.</summary>
    public static async ValueTask<IReadOnlyList<ConfigurationError>> CheckModelsAsync(AgentDefinition definition, IModelCatalogue catalogue, string tenant, CancellationToken ct,
        Tools.IHostedToolSupport? hostedTools = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(catalogue);
        ResolvedRoute route;
        try
        {
            route = await catalogue.ResolveAsync(tenant, definition.Model, definition.FallbackModels, ct);
        }
        catch (ModelNotPermittedException exception)
        {
            return [new(AgentErrorCodes.PolicyNotPermitted, "Model", $"The model {definition.Model} is not permitted: {exception.Message}", "Use a model the deployment permits.")];
        }
        catch (ModelException exception) when (exception is not ModelCapabilityException)
        {
            return [new(AgentErrorCodes.AgentModelUnknown, "Model", $"The model {exception.Model?.ToString() ?? definition.Model.ToString()} is not known to Prism Gateway: {exception.Message}",
                "Name a model of a connection that Prism Gateway has, as 'connection/model', or a route it defines.")];
        }

        var needs = (definition.Tools.Count > 0 ? ModelCapabilities.Tools : ModelCapabilities.None)
            | (definition.Output is { Mode: OutputMode.Native } ? ModelCapabilities.StructuredOutput : ModelCapabilities.None);
        var errors = new List<ConfigurationError>();
        foreach (var model in route.Models)
        {
            var setting = Setting(definition, model.Reference);
            var missing = needs & ~model.Capabilities;
            if (missing != ModelCapabilities.None)
            {
                errors.Add(new(AgentErrorCodes.ModelCapabilityMissing, setting, $"The model {model.Reference} does not declare {missing}, which the agent needs.",
                    missing.HasFlag(ModelCapabilities.StructuredOutput) && !missing.HasFlag(ModelCapabilities.Tools)
                        ? "Use a model that declares structured output, or WithOutput with OutputMode.Validated."
                        : $"Use a model that declares {missing}, or remove what needs it."));
            }

            if (definition.Limits.MaxCost is not null && catalogue.EstimateCost(model, 1_000, 1_000) is null)
            {
                errors.Add(new(AgentErrorCodes.LimitsCostUnpriced, setting, $"The agent sets a cost budget, and the model {model.Reference} has no price.",
                    "Give the model a price in Prism Gateway, use a priced model, or set a token budget instead of a cost budget."));
            }
        }

        // A hosted tool must be offered by every model the agent could be answered from (WP-6.10).
        errors.AddRange(Tools.ProviderRunToolPolicy.CheckModels(definition, route.Models, hostedTools, m => Setting(definition, m)));

        return errors;
    }

    private static IEnumerable<ConfigurationError> CheckTools(AgentDefinition definition)
    {
        if (!Enum.IsDefined(definition.OnToolSelectorFailure))
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, "OnToolSelectorFailure", $"The fallback {(int)definition.OnToolSelectorFailure} of the tool selector is not one.",
                "Use ToolSelectorFailure.OfferNone or ToolSelectorFailure.OfferAll.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in definition.Tools)
        {
            var descriptor = tool.Descriptor;
            var key = $"Tools[{descriptor.Name}]";
            if (string.IsNullOrEmpty(descriptor.Name) || !ToolName().IsMatch(descriptor.Name))
            {
                yield return new(AgentErrorCodes.ToolInvalid, key, $"The tool name '{descriptor.Name}' is not valid.",
                    "Use letters, digits, hyphens and underscores, at most 64 characters.");
            }
            else if (!seen.Add(descriptor.Name))
            {
                yield return new(AgentErrorCodes.ToolInvalid, key, $"Two tools are named '{descriptor.Name}'.", "Give each tool a name of its own.");
            }

            if (!string.Equals(tool.Function.Name, descriptor.Name, StringComparison.Ordinal))
            {
                yield return new(AgentErrorCodes.ToolInvalid, key, $"The descriptor names '{descriptor.Name}' and the function '{tool.Function.Name}'.",
                    "Make the descriptor's name the function's.");
            }

            if (!Enum.IsDefined(descriptor.Risk))
            {
                yield return new(AgentErrorCodes.ToolRiskMissing, $"{key}.Risk", $"The tool '{descriptor.Name}' has no valid risk class ({(int)descriptor.Risk}).",
                    "Declare ToolRisk.ReadOnly, StateChanging or Destructive (TOOL-6).");
            }

            if (descriptor.ParameterSchema.ValueKind != JsonValueKind.Object
                || (descriptor.ParameterSchema.TryGetProperty("type", out var type) && !(type.ValueKind == JsonValueKind.String && type.ValueEquals("object"))))
            {
                yield return new(AgentErrorCodes.ToolInvalid, $"{key}.ParameterSchema", $"The schema of the tool '{descriptor.Name}' is not a JSON schema of an object.",
                    "Give the tool a schema whose type is 'object', with its arguments as properties.");
            }

            if (descriptor.Timeout <= TimeSpan.Zero)
            {
                yield return new(AgentErrorCodes.ToolInvalid, $"{key}.Timeout", $"The timeout of the tool '{descriptor.Name}' is not positive.", "Set it above zero.");
            }

            if (descriptor.MaxResultBytes <= 0)
            {
                yield return new(AgentErrorCodes.ToolInvalid, $"{key}.MaxResultBytes", $"The result limit of the tool '{descriptor.Name}' is not positive.", "Set it above zero.");
            }
        }
    }

    // The agent's own sandbox policy (design 10, section 2): a minimum that is a level, positive limits. Whether a provider reaches the minimum
    // needs the host, and is the sandbox policy's check when the catalogue is built (SandboxPolicyEvaluator.CheckAgentAsync).
    // The context providers (design 07, section 4): each has a key of its own in the journal, a positive time limit and allowance, and a known
    // cadence and failure.
    private static IEnumerable<ConfigurationError> CheckContext(ContextOptions context)
    {
        var keys = Contexts.ContextProviderKeys.Of(context.Registrations);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stateKeys = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < context.Registrations.Count; i++)
        {
            var options = context.Registrations[i].Options;
            var key = $"Context.Providers[{i}]";
            if (string.IsNullOrWhiteSpace(keys[i]) || keys[i].Length > Contexts.ContextProviderKeys.MaxLength)
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, $"{key}.Key", $"The key '{keys[i]}' is blank or longer than {Contexts.ContextProviderKeys.MaxLength} characters.",
                    "Give the provider a short key of its own, or leave it unset for its type's name.");
            }
            else if (!seen.Add(keys[i]))
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, $"{key}.Key", $"Two context providers have the key '{keys[i]}'.", "Give each provider a key of its own.");
            }

            if (options.Timeout <= TimeSpan.Zero)
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, $"{key}.Timeout", "The provider's time limit is not positive.", "Set it above zero, such as 00:00:10.");
            }

            if (options.MaxTokens is < 1)
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, $"{key}.MaxTokens", $"The provider's allowance of {options.MaxTokens} tokens is not positive.",
                    "Set it to at least 1, or leave it unset for no allowance of its own.");
            }

            // The framework keeps each provider's state in the session under the provider's state keys: two providers with one key would write
            // over each other's state, and the framework refuses them when the step's agent is made.
            foreach (var stateKey in context.Registrations[i].Provider.StateKeys)
            {
                if (stateKeys.TryGetValue(stateKey, out var other))
                {
                    yield return new(AgentErrorCodes.ConfigurationInvalid, key, $"The context providers {other} and {i} keep their state under the same key '{stateKey}'.",
                        "Override StateKeys of one of them, so that each keeps its state under a key of its own.");
                }
                else
                {
                    stateKeys[stateKey] = i;
                }
            }

            if (!Enum.IsDefined(options.Cadence) || !Enum.IsDefined(options.OnFailure))
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, key, "The provider's cadence or failure is not one.", "Use ContextCadence.Run or Step, and ContextProviderFailure.FailRun or Continue.");
            }
        }
    }

    private static IEnumerable<ConfigurationError> CheckSandbox(Sandbox.SandboxPolicy? policy)
    {
        if (policy?.MinimumIsolation is { } level && (!Enum.IsDefined(level) || level == Sandbox.SandboxIsolation.None))
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, "Sandbox.MinimumIsolation", $"The level {level} is not a minimum.",
                "Use SharedKernel, UserSpaceKernel or VirtualMachine, or leave it unset for the deployment's and the tenant's.");
        }

        foreach (var name in policy?.Limits?.NotPositive() ?? [])
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, $"Sandbox.Limits.{name}", "The limit is not positive.", "Set it above zero, or leave the limits unset.");
        }
    }

    // The approver rules of a rule (design 08, sections 4.1 and 4.4): a quorum of at least one that the named approvers can reach, and no blank
    // escalation approver. Approval on expiry is checked against the deployment's setting when the host starts (ApprovalOptionsRules).
    private static IEnumerable<ConfigurationError> CheckApprovers(ApprovalRule rule, string key)
    {
        if (rule.RequiredApprovers < 1)
        {
            yield return new(AgentErrorCodes.ApprovalRuleInvalid, key, $"The rule requires {rule.RequiredApprovers} approvers.", "Require at least one approver, or leave the quorum unset.");
        }
        else if (rule.Approvers.Count > 0 && rule.Approvers.All(a => !a.StartsWith("group:", StringComparison.Ordinal))
            && rule.RequiredApprovers > rule.Approvers.Concat(rule.EscalationAssignees).Distinct(StringComparer.Ordinal).Count())
        {
            yield return new(AgentErrorCodes.ApprovalRuleInvalid, key, $"The rule requires {rule.RequiredApprovers} approvers and names only {rule.Approvers.Count}.",
                "Name more approvers, name a group, or lower the quorum.");
        }

        if (rule.EscalationAssignees.Any(string.IsNullOrWhiteSpace))
        {
            yield return new(AgentErrorCodes.ApprovalRuleInvalid, key, "The rule names a blank escalation approver.", "Remove it, or name who joins the approvers on escalation.");
        }
    }

    // The guardrails (design 06, section 9): each has an identifier, unique within its stage; an escalation rule names a tool-call guardrail of the
    // agent and has approvers.
    private static IEnumerable<ConfigurationError> CheckGuardrails(AgentDefinition definition)
    {
        var set = definition.Guardrails;
        foreach (var (stage, ids) in new[]
                 {
                     ("Input", set.Input.Select(g => g.Id).ToList()), ("ToolCalls", set.ToolCalls.Select(g => g.Id).ToList()), ("Output", set.Output.Select(g => g.Id).ToList()),
                 })
        {
            for (var i = 0; i < ids.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(ids[i]))
                {
                    yield return new(AgentErrorCodes.ConfigurationInvalid, $"Guardrails.{stage}[{i}]", "The guardrail has no identifier.", "Give the guardrail an Id.");
                }
                else if (ids.IndexOf(ids[i]) < i)
                {
                    yield return new(AgentErrorCodes.ConfigurationInvalid, $"Guardrails.{stage}[{i}]", $"The identifier '{ids[i]}' is used by another guardrail of the stage.",
                        "Give each guardrail of a stage an identifier of its own.");
                }
            }
        }

        foreach (var (id, rule) in set.Escalations)
        {
            var key = $"Guardrails.Escalations[{id}]";
            if (!set.ToolCalls.Any(g => string.Equals(g.Id, id, StringComparison.Ordinal)))
            {
                yield return new(AgentErrorCodes.ApprovalRuleInvalid, key, $"The escalation names the guardrail '{id}', which is not a tool-call guardrail of the agent.",
                    "Name the escalation with the guardrail it belongs to.");
            }

            if (rule.Approvers.Count == 0 || rule.Approvers.Any(string.IsNullOrWhiteSpace))
            {
                yield return new(AgentErrorCodes.ApprovalRuleInvalid, key, "The escalation names no approver.", "Name who decides with AssignTo, such as AssignTo(\"group:security\").");
            }

            if (rule.Expiry is { } expiry && expiry <= TimeSpan.Zero)
            {
                yield return new(AgentErrorCodes.ApprovalRuleInvalid, key, "The escalation's expiry is not positive.", "Set it above zero, or leave it to the deployment's default.");
            }

            foreach (var error in CheckApprovers(rule, key))
            {
                yield return error;
            }
        }
    }

    private static IEnumerable<ConfigurationError> CheckApprovals(AgentDefinition definition)
    {
        var names = definition.Tools.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < definition.Approvals.Rules.Count; i++)
        {
            var rule = definition.Approvals.Rules[i];
            var key = $"Approvals.Rules[{i}]";
            if (rule.Approvers.Count == 0 || rule.Approvers.Any(string.IsNullOrWhiteSpace))
            {
                yield return new(AgentErrorCodes.ApprovalRuleInvalid, key, "The rule names no approver.", "Name who may approve with AssignTo, such as AssignTo(\"group:support-leads\").");
            }

            if (rule.Tools.Count == 0 && rule.MinimumRisk is null)
            {
                yield return new(AgentErrorCodes.ApprovalRuleInvalid, key, "The rule covers no tool.", "Name the tools with ForTool, or a risk class with ForRisk.");
            }

            foreach (var tool in rule.Tools.Where(t => !names.Contains(t)))
            {
                yield return new(AgentErrorCodes.ApprovalRuleInvalid, key, $"The rule names the tool '{tool}', which the agent does not have.", "Name a tool of the agent.");
            }

            if (rule.Expiry is { } expiry && expiry <= TimeSpan.Zero)
            {
                yield return new(AgentErrorCodes.ApprovalRuleInvalid, key, "The rule's expiry is not positive.", "Set it above zero, or leave it to the deployment's default.");
            }

            foreach (var error in CheckApprovers(rule, key))
            {
                yield return error;
            }
        }
    }

    private static IEnumerable<ConfigurationError> CheckOutput(OutputSchema? output)
    {
        if (output is null)
        {
            yield break;
        }

        var schema = output.Schema;
        if (schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("type", out var type) || !(type.ValueKind == JsonValueKind.String && type.ValueEquals("object")))
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, "Output.Schema", $"The output '{output.Name}' has no JSON schema of an object.",
                "Use a type with public properties in WithOutput<T>(), or pass a schema whose type is 'object'.");
        }

        if (!Enum.IsDefined(output.Mode))
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, "Output.Mode", $"The output mode {(int)output.Mode} is not valid.", "Use OutputMode.Native or OutputMode.Validated.");
        }
    }

    private static string Setting(AgentDefinition definition, ModelRef model)
    {
        for (var i = 0; i < definition.FallbackModels.Count; i++)
        {
            if (definition.FallbackModels[i] == model)
            {
                return $"FallbackModels[{i}]";
            }
        }

        return "Model";
    }

    [GeneratedRegex("^[a-z0-9_-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex AgentName();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex ToolName();
}
