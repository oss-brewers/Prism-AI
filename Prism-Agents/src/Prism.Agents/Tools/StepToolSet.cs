using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Prism.Agents.Storage;

namespace Prism.Agents.Tools;

/// <summary>The tools a step offers the model (design 06, sections 1 and 6; TOOL-9, SEC-2): the agent's tools, narrowed by its selector where
/// it has one. A selector narrows and never adds: a name outside the agent's set is ignored. A selector that throws falls back to what the
/// definition says, every tool or none. The selection is applied to the step's <see cref="ChatOptions.Tools"/> and recorded in the step's
/// request manifest with a hash of the declarations, so that a reconstructed step shows the tools the model had, and a replayed step, which
/// reaches no model, never asks the selector again.</summary>
/// <param name="Names">The tools offered, by name, in the agent's order.</param>
/// <param name="DeclarationsSha256">The SHA-256 of the offered declarations (name, description, schema), in lower-case hexadecimal.</param>
/// <param name="SelectorFailed">Whether the selector failed, so that the set is the definition's fallback.</param>
internal sealed record StepToolSet(IReadOnlyList<string> Names, string DeclarationsSha256, bool SelectorFailed)
{
    /// <summary>The offered names, as screening's allow-list reads them.</summary>
    public IReadOnlySet<string> Offered { get; } = Names.ToHashSet(StringComparer.Ordinal);

    /// <summary>Selects the tools of a step.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="run">The run.</param>
    /// <param name="step">The step.</param>
    /// <param name="messages">The messages the model is about to be sent.</param>
    /// <param name="logger">Where a selector that failed is reported.</param>
    /// <param name="ct">Cancels the selection; a cancellation is not a failure.</param>
    /// <returns>The step's tools.</returns>
    public static async ValueTask<StepToolSet> SelectAsync(AgentDefinition agent, RunRecord run, int step, IReadOnlyList<ChatMessage> messages, ILogger logger,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(run);
        if (agent.ToolSelector is not { } selector || agent.Tools.Count == 0)
        {
            return Of(agent.Tools, failed: false);
        }

        ToolSelection selection;
        try
        {
            selection = await selector.SelectAsync(new ToolSelectionContext(run.Tenant, run.Id, agent.Name, step, messages, [.. agent.Tools.Select(t => t.Descriptor)]), ct)
                ?? throw new InvalidOperationException("The tool selector returned no selection.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(exception, "The tool selector of the agent {Agent} failed in step {Step} of the run {Run}; the step offers {Fallback}.",
                agent.Name, step, run.Id, agent.OnToolSelectorFailure == ToolSelectorFailure.OfferAll ? "every tool" : "no tool");
            return Of(agent.OnToolSelectorFailure == ToolSelectorFailure.OfferAll ? agent.Tools : [], failed: true);
        }

        return Of([.. agent.Tools.Where(t => selection.Offers(t.Name))], failed: false);
    }

    /// <summary>The step's options with its tools: the given options' other settings, and only the offered tools.</summary>
    /// <param name="options">The options of the step's model call.</param>
    /// <returns>A copy of the options, narrowed; the options themselves when they offer nothing to narrow.</returns>
    public ChatOptions? Apply(ChatOptions? options)
    {
        if (options?.Tools is not { Count: > 0 } tools)
        {
            return options;
        }

        var narrowed = options.Clone();
        narrowed.Tools = [.. tools.Where(t => t is not AIFunctionDeclaration declaration || Offered.Contains(declaration.Name))];
        if (narrowed.Tools.Count == 0)
        {
            narrowed.Tools = null;
            narrowed.ToolMode = null;
        }

        return narrowed;
    }

    /// <summary>The request manifest of the step (design 02, section 4.4; OBS-6): the names of the tools offered and the hash of their
    /// declarations.</summary>
    /// <returns>The manifest, as JSON.</returns>
    public JsonElement Manifest()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteStartArray("tools");
            foreach (var name in Names)
            {
                w.WriteStringValue(name);
            }

            w.WriteEndArray();
            w.WriteString("tools_sha256", DeclarationsSha256);
            if (SelectorFailed)
            {
                w.WriteBoolean("tool_selector_failed", true);
            }

            w.WriteEndObject();
        }

        return JsonElement.Parse(buffer.WrittenSpan);
    }

    internal static StepToolSet Of(IReadOnlyList<ToolBinding> tools, bool failed)
    {
        var text = new StringBuilder();
        foreach (var descriptor in tools.Select(t => t.Descriptor).OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            text.Append(descriptor.Name).Append('\u001f').Append(descriptor.Description).Append('\u001f').Append(descriptor.ParameterSchema.GetRawText()).Append('\u001e');
        }

        return new StepToolSet([.. tools.Select(t => t.Name)], Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))), failed);
    }
}
