using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Prism.Agents.Definition;

/// <summary>The configuration hash of an agent (design 04, section 2.1; AGT-16): the SHA-256 of a canonical JSON form of the definition. The
/// form holds the name, the instructions, the model and its fallbacks, the parameters, each tool's name, description, schema and risk class,
/// the declarative part of every approval rule, the output schema, the limits and the context providers. Code is not in it: a tool's body, a
/// provider's behaviour. Keys are sorted at every level, tools are sorted by name, and numbers are written in an invariant form, so that the
/// hash is the same in every process and on every platform.</summary>
public static class AgentConfigurationHasher
{
    /// <summary>The version of the canonical form. A change of the form is a change of this number, and of every derived version.</summary>
    public const int FormatVersion = 1;

    /// <summary>The canonical form of a definition: what the hash covers, and what <c>agent_versions</c> keeps (OBS-6).</summary>
    /// <param name="definition">The definition.</param>
    /// <returns>The canonical JSON.</returns>
    public static JsonElement CanonicalForm(AgentDefinition definition) => JsonElement.Parse(CanonicalBytes(definition).Span);

    /// <summary>The configuration hash of a definition, in lower-case hexadecimal.</summary>
    /// <param name="definition">The definition.</param>
    /// <returns>The hash.</returns>
    public static string ComputeHash(AgentDefinition definition) => Convert.ToHexStringLower(SHA256.HashData(CanonicalBytes(definition).Span));

    /// <summary>The version of a definition: its own, or <c>h</c> followed by the first twelve hexadecimal digits of its hash.</summary>
    /// <param name="definition">The definition.</param>
    /// <returns>The version.</returns>
    public static string VersionOf(AgentDefinition definition) => Describe(definition).Version;

    /// <summary>A definition with its version and its hash, as the catalogue holds it.</summary>
    /// <param name="definition">The definition.</param>
    /// <returns>The descriptor.</returns>
    public static AgentDescriptor Describe(AgentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var hash = ComputeHash(definition);
        return new AgentDescriptor(definition, definition.Version ?? "h" + hash[..12], hash);
    }

    private static ReadOnlyMemory<byte> CanonicalBytes(AgentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteStartArray("approvals");
            foreach (var rule in definition.Approvals.Rules)
            {
                WriteRule(w, rule);
            }

            w.WriteEndArray();
            w.WriteStartObject("context");
            w.WriteStartArray("providers");
            foreach (var registration in definition.Context.Registrations)
            {
                // A provider with options of its own is written with them; one with the defaults as its type only, as before WP-5.3, so that
                // the hash of an agent that sets none is unchanged.
                if (registration.Options == ContextProviderOptions.Default)
                {
                    w.WriteStringValue(registration.Provider.GetType().FullName);
                    continue;
                }

                w.WriteStartObject();
                w.WriteString("cadence", registration.Options.Cadence.ToString());
                w.WriteString("key", registration.Options.Key);
                WriteNullable(w, "max_tokens", registration.Options.MaxTokens);
                w.WriteString("on_failure", registration.Options.OnFailure.ToString());
                w.WriteNumber("timeout_ticks", registration.Options.Timeout.Ticks);
                w.WriteString("type", registration.Provider.GetType().FullName);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            if (definition.Context.Strategy is { } strategy)
            {
                w.WriteString("strategy", Contexts.ContextStrategies.Describe(strategy));
            }

            w.WriteEndObject();
            // Written only for an agent with delegates, so that the hashes of the others stand (WP-7.2). Each delegate's tool, with its risk
            // class, is among the tools.
            if (definition.Delegates.Count > 0)
            {
                w.WriteStartArray("delegates");
                foreach (var binding in definition.Delegates.OrderBy(d => d.Agent, StringComparer.Ordinal))
                {
                    w.WriteStartObject();
                    w.WriteString("agent", binding.Agent);
                    w.WriteBoolean("failure_ends_run", binding.FailureEndsRun);
                    WriteNullable(w, "max_result_bytes", binding.MaxResultBytes);
                    w.WriteBoolean("pass_conversation", binding.PassConversation);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
            }

            w.WriteStartArray("fallback_models");
            foreach (var model in definition.FallbackModels)
            {
                w.WriteStringValue(model.ToString());
            }

            w.WriteEndArray();
            w.WriteNumber("format_version", FormatVersion);
            WriteGuardrails(w, definition.Guardrails);

            // Written only where it matters, so that the hashes of the others stand (WP-7.3): the targets by name, since two agents that hand off
            // to each other cannot each hold the other's hash (STATUS.md, section 4).
            if (definition.HandoffHistory != HandoffHistory.DropHandoffCalls)
            {
                w.WriteString("handoff_history", definition.HandoffHistory.ToString());
            }

            if (definition.Handoffs.Count > 0)
            {
                w.WriteStartArray("handoffs");
                foreach (var target in definition.Handoffs.Order(StringComparer.Ordinal))
                {
                    w.WriteStringValue(target);
                }

                w.WriteEndArray();
            }

            if (definition.HostedTools.Count > 0)
            {
                // Written only for an agent that enables one, so that the hashes of the others stand (WP-6.10); by key, never a header.
                WriteStrings(w, "hosted_tools", definition.HostedTools.Select(Tools.HostedTools.KeyOf).Order(StringComparer.Ordinal));
            }

            w.WriteString("instructions", definition.Instructions);
            WriteLimits(w, definition.Limits);
            w.WriteString("model", definition.Model?.ToString());
            w.WriteString("name", definition.Name);
            if (definition.Output is { } output)
            {
                w.WriteStartObject("output");
                w.WriteString("mode", output.Mode.ToString());
                w.WriteString("name", output.Name);
                w.WritePropertyName("schema");
                WriteCanonical(w, output.Schema);
                w.WriteEndObject();
            }
            else
            {
                w.WriteNull("output");
            }

            WriteParameters(w, definition.Parameters);
            if (definition.Sandbox is { } sandbox)
            {
                WriteSandbox(w, sandbox);
            }

            // Written only for an agent with a selector, so that the hashes of the others stand (WP-2.5). The selector is code: its type is
            // hashed, as a context provider's is, with what a step falls back to when it fails.
            if (definition.ToolSelector is { } selector)
            {
                w.WriteStartObject("tool_selection");
                w.WriteString("on_failure", definition.OnToolSelectorFailure.ToString());
                w.WriteString("selector", selector.GetType().FullName);
                w.WriteEndObject();
            }

            w.WriteStartArray("tools");
            foreach (var tool in definition.Tools.Select(t => t.Descriptor).OrderBy(d => d.Name, StringComparer.Ordinal))
            {
                w.WriteStartObject();
                w.WriteString("description", tool.Description);
                w.WriteString("name", tool.Name);
                w.WriteString("risk", tool.Risk.ToString());
                w.WritePropertyName("schema");
                WriteCanonical(w, tool.ParameterSchema);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return buffer.WrittenMemory;
    }

    private static void WriteLimits(Utf8JsonWriter w, RunLimits limits)
    {
        w.WriteStartObject("limits");
        w.WriteNumber("max_active_time_ticks", limits.MaxActiveTime.Ticks);
        w.WriteNumber("max_agents", limits.MaxAgents);
        if (limits.MaxCost is { } cost)
        {
            w.WriteNumber("max_cost", cost);
        }
        else
        {
            w.WriteNull("max_cost");
        }

        w.WriteNumber("max_depth", limits.MaxDepth);
        w.WriteNumber("max_output_repairs", limits.MaxOutputRepairs);
        w.WriteNumber("max_parallel_tool_calls", limits.MaxParallelToolCalls);
        w.WriteNumber("max_steps", limits.MaxSteps);
        w.WriteNumber("max_tokens", limits.MaxTokens);
        w.WriteNumber("max_tool_calls_per_step", limits.MaxToolCallsPerStep);
        w.WriteNumber("repeated_call_limit", limits.RepeatedCallLimit);
        w.WriteEndObject();
    }

    // Written only where the agent has a policy of its own, so that the hash of an agent without one is as it was (format version 1).
    private static void WriteSandbox(Utf8JsonWriter w, Sandbox.SandboxPolicy policy)
    {
        w.WriteStartObject("sandbox");
        if (policy.Limits is { } l)
        {
            w.WriteStartObject("limits");
            w.WriteNumber("cpu_time_ticks", l.CpuTime.Ticks);
            w.WriteNumber("execution_file_bytes", l.ExecutionFileBytes);
            w.WriteNumber("execution_files", l.ExecutionFiles);
            w.WriteNumber("file_bytes", l.FileBytes);
            w.WriteNumber("memory_bytes", l.MemoryBytes);
            w.WriteNumber("output_bytes", l.OutputBytes);
            w.WriteNumber("processes", l.Processes);
            w.WriteNumber("processors", decimal.Parse(l.Processors.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture));
            w.WriteNumber("temp_disk_bytes", l.TempDiskBytes);
            w.WriteNumber("wall_clock_ticks", l.WallClock.Ticks);
            w.WriteNumber("work_disk_bytes", l.WorkDiskBytes);
            w.WriteEndObject();
        }
        else
        {
            w.WriteNull("limits");
        }

        w.WriteString("minimum_isolation", policy.MinimumIsolation?.ToString());
        if (policy.NetworkDestinations is { } destinations)
        {
            w.WriteStartArray("network_destinations");
            foreach (var destination in destinations.Select(d => d.ToString()).Order(StringComparer.Ordinal))
            {
                w.WriteStringValue(destination);
            }

            w.WriteEndArray();
        }
        else
        {
            w.WriteNull("network_destinations");
        }

        w.WriteEndObject();
    }

    private static void WriteParameters(Utf8JsonWriter w, ModelParameters parameters)
    {
        w.WriteStartObject("parameters");
        w.WriteStartObject("additional");
        foreach (var (name, value) in parameters.Additional.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            w.WritePropertyName(name);
            WriteCanonical(w, value);
        }

        w.WriteEndObject();
        WriteNullable(w, "max_output_tokens", parameters.MaxOutputTokens);
        w.WriteString("reasoning_effort", parameters.ReasoningEffort);
        WriteNullable(w, "seed", parameters.Seed);
        if (parameters.StopSequences is { } stops)
        {
            w.WriteStartArray("stop_sequences");
            foreach (var stop in stops)
            {
                w.WriteStringValue(stop);
            }

            w.WriteEndArray();
        }
        else
        {
            w.WriteNull("stop_sequences");
        }

        WriteFloat(w, "temperature", parameters.Temperature);
        WriteFloat(w, "top_p", parameters.TopP);
        w.WriteEndObject();
    }

    // A float is written as its shortest round-trip decimal form, which is the same on every platform.
    private static void WriteFloat(Utf8JsonWriter w, string name, float? value)
    {
        if (value is { } v)
        {
            w.WriteNumber(name, decimal.Parse(v.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture));
        }
        else
        {
            w.WriteNull(name);
        }
    }

    // An approval rule's declarative part, its keys in order. A member that has its default is left out, so that the hash of an agent written
    // before WP-4.6 gave the rules these members is unchanged; the predicate is code, and is not hashed.
    private static void WriteRule(Utf8JsonWriter w, ApprovalRule rule)
    {
        w.WriteStartObject();
        if (rule.AllowEdit)
        {
            w.WriteBoolean("allow_edit", true);
        }

        WriteStrings(w, "approvers", rule.Approvers);
        if (rule.EscalationAssignees.Count > 0)
        {
            WriteStrings(w, "escalation_assignees", rule.EscalationAssignees);
        }

        WriteNullable(w, "expiry_ticks", rule.Expiry?.Ticks);
        if (rule.Locked)
        {
            w.WriteBoolean("locked", true);
        }

        w.WriteString("minimum_risk", rule.MinimumRisk?.ToString());
        if (rule.OnExpiry != Approvals.ApprovalExpiryAction.Reject)
        {
            w.WriteString("on_expiry", rule.OnExpiry.ToString());
        }

        if (rule.Origins.Count > 0)
        {
            WriteStrings(w, "origins", rule.Origins.Select(o => o.ToString()));
        }

        if (rule.Reason is { } reason)
        {
            w.WriteString("reason", reason);
        }

        if (rule.RequiredApprovers != 1)
        {
            w.WriteNumber("required_approvers", rule.RequiredApprovers);
        }

        if (rule.SeparateFromRequester)
        {
            w.WriteBoolean("separate_from_requester", true);
        }

        WriteStrings(w, "tools", rule.Tools);
        if (rule.When is not null)
        {
            w.WriteBoolean("when", true);
        }

        w.WriteEndObject();
    }

    // The guardrails' identifiers by stage, their escalation rules and the release (design 04, section 2.1); nothing for an agent without.
    private static void WriteGuardrails(Utf8JsonWriter w, Guardrails.GuardrailSet set)
    {
        if (set.IsEmpty && set.Escalations.Count == 0 && set.Release == Guardrails.OutputRelease.Streaming)
        {
            return;
        }

        w.WriteStartObject("guardrails");
        w.WriteStartObject("escalations");
        foreach (var (id, rule) in set.Escalations.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            w.WritePropertyName(id);
            WriteRule(w, rule);
        }

        w.WriteEndObject();
        WriteStrings(w, "input", set.Input.Select(g => g.Id));
        WriteStrings(w, "output", set.Output.Select(g => g.Id));
        w.WriteString("release", set.Release.ToString());
        WriteStrings(w, "tool_calls", set.ToolCalls.Select(g => g.Id));
        w.WriteEndObject();
    }

    private static void WriteStrings(Utf8JsonWriter w, string name, IEnumerable<string> values)
    {
        w.WriteStartArray(name);
        foreach (var value in values)
        {
            w.WriteStringValue(value);
        }

        w.WriteEndArray();
    }

    private static void WriteNullable(Utf8JsonWriter w, string name, long? value)
    {
        if (value is { } v)
        {
            w.WriteNumber(name, v);
        }
        else
        {
            w.WriteNull(name);
        }
    }

    // JSON with the keys of every object sorted, so that two schemas that differ only in the order of their keys hash alike.
    private static void WriteCanonical(Utf8JsonWriter w, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                w.WriteStartObject();
                foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    w.WritePropertyName(property.Name);
                    WriteCanonical(w, property.Value);
                }

                w.WriteEndObject();
                break;
            case JsonValueKind.Array:
                w.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                {
                    WriteCanonical(w, item);
                }

                w.WriteEndArray();
                break;
            case JsonValueKind.Undefined:
                w.WriteNullValue();
                break;
            default:
                value.WriteTo(w);
                break;
        }
    }
}
