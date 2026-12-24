using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Audit;
using Prism.Agents.Contexts;
using Prism.Agents.Models;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using Prism.Agents.Tools.Results;

namespace Prism.Agents.Management;

/// <summary>Rebuilds what a model was sent at a step (design 11, section 6; design 07, section 1; OBS-6; WP-8.3), from the step's journal and its
/// request manifest: the instructions of the agent's version, checked against the hash the manifest holds; the session's history as it stood
/// when the step began, with each tool result in its data block, and reduced as the manifest says the context strategy reduced it; each context
/// provider's block, from the context item the manifest names, checked against its hash; the tools offered, by the manifest's names, checked
/// against the hash of their declarations; the parameters the manifest recorded; and the response the journal holds. What cannot be rebuilt
/// exactly is flagged with its reason, and nothing is invented: content deleted by retention, content the stores hold as the redactor left it,
/// a version that is gone, a part a step of an earlier release did not record, a model-call hook that changed the request.</summary>
/// <remarks>It needs <c>runs.read_content</c>; each use is audited as <c>run.reconstruct</c> before anything is returned.</remarks>
internal sealed class StepReconstructor(CallerAccess access, IStepJournal journal, ISessionStore sessions)
{
    private IServiceProvider Services => access.Services;

    /// <summary>Reconstructs a step for a caller.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="run">The run.</param>
    /// <param name="step">The step's index.</param>
    /// <param name="ct">Cancels the reads.</param>
    /// <returns>The reconstruction, or null when the step has no recorded response.</returns>
    public async ValueTask<StepReconstruction?> ReconstructAsync(ClaimsPrincipal caller, RunId run, int step, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(step);
        var record = await access.DemandAsync(caller, run, Permissions.RunsReadContent, ct);
        await AuditAsync(caller, record, step, ct);
        if ((await journal.ReadAsync(record.Tenant, run, step, ct)).Step is not { } recorded)
        {
            return null;
        }

        var gaps = new List<ReconstructionGap>();
        var response = recorded.Response;
        var manifest = response.RequestManifest is { ValueKind: JsonValueKind.Object } m ? m : (JsonElement?)null;
        var part = (string name) => manifest is { } o && o.TryGetProperty(name, out var value) ? value : (JsonElement?)null;

        // The agent's version: the run's own for its agent, else the version the manifest names (an agent the conversation was handed to).
        var agentName = response.AgentName;
        var named = part(RequestManifestParts.AgentPart);
        var version = string.Equals(agentName, record.AgentName, StringComparison.Ordinal) ? record.AgentVersion : Text(named, "version");
        var definition = await DefinitionAsync(record, agentName, version, ct);
        if (definition is null)
        {
            gaps.Add(new ReconstructionGap(ReconstructedPart.Tools, $"The version '{version ?? "unknown"}' of the agent '{agentName}' is no longer available: the tools are named, their declarations are not."));
        }

        var instructions = await InstructionsAsync(definition, agentName, version, Text(named, "instructions_sha256"), gaps, ct);
        var tools = Tools(definition, manifest, gaps);
        var parameters = part(RequestManifestParts.ParametersPart);
        if (parameters is null)
        {
            gaps.Add(new ReconstructionGap(ReconstructedPart.Parameters, "The step recorded no parameters."));
        }

        // The history as it stood when the step began, delimited and reduced as the step's chain did; then each provider's block.
        var history = await HistoryAsync(record, step, gaps, ct);
        var delimited = definition is null ? history : [.. ResultDelimiter.Delimit(history, definition)];
        var reduced = Reduce(delimited, part(ContextStrategyChatClient.ManifestPart), gaps);
        var blocks = await ContextAsync(record, part(StepContextJournal.ManifestPart), gaps, ct);
        if (part("hooks") is not null)
        {
            gaps.Add(new ReconstructionGap(ReconstructedPart.History, "A model-call hook changed the request; the reconstruction shows it as the chain built it, before the hook."));
        }

        if (Services.GetService<IRedactor>() is not null)
        {
            const string Redacted = "A redactor is registered: the stores hold content as the redactor left it, which may not be every byte the model saw.";
            gaps.Add(new ReconstructionGap(ReconstructedPart.History, Redacted));
            gaps.Add(new ReconstructionGap(ReconstructedPart.Context, Redacted));
            gaps.Add(new ReconstructionGap(ReconstructedPart.Response, Redacted));
        }

        var result = new StepReconstruction
        {
            Run = run,
            Step = step,
            AgentName = agentName,
            AgentVersion = version ?? string.Empty,
            Instructions = instructions,
            Messages = [.. reduced, .. blocks],
            Tools = tools,
            Parameters = parameters?.Clone(),
            Response = response,
            Manifest = manifest?.Clone(),
            Gaps = gaps,
        };
        var logger = Services.GetService<ILoggerFactory>()?.CreateLogger(Diagnostics.AgentLog.Category) ?? (ILogger)NullLogger.Instance;
        using (logger.BeginScope(Diagnostics.RunLogScope.Of(record, step)))
        {
            Diagnostics.AgentLog.StepReconstructed(logger, step, run.Value, result.IsExact, string.Join(",", gaps.Select(g => g.Part.ToString()).Distinct()));
        }

        return result;
    }

    private async ValueTask AuditAsync(ClaimsPrincipal caller, RunRecord record, int step, CancellationToken ct)
    {
        if (Services.GetService<IAuditWriter>() is not { } audit)
        {
            return;
        }

        await audit.WriteAsync(record.Tenant, new AuditRecordDraft
        {
            ActorKind = AuditActorKinds.User,
            ActorId = TenantAdministration.Actor(caller),
            Action = AuditActions.RunReconstruct,
            TargetKind = "run",
            TargetId = record.Id.Value,
            Outcome = AuditOutcomes.Succeeded,
            Run = record.Id,
            Details = new Dictionary<string, string>(StringComparer.Ordinal) { ["step"] = step.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            At = (Services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow(),
        }, ct);
    }

    // The definition of the version, from the catalogue, where it still holds the version with the run's configuration.
    private async ValueTask<AgentDefinition?> DefinitionAsync(RunRecord record, string agent, string? version, CancellationToken ct)
    {
        if (Services.GetService<IAgentCatalog>() is not { } catalog)
        {
            return null;
        }

        AgentDescriptor? descriptor;
        try
        {
            descriptor = await catalog.FindAsync(agent, version, record.Tenant, ct);
        }
        catch (AgentConfigurationException)
        {
            return null;
        }

        if (descriptor is null || (string.Equals(agent, record.AgentName, StringComparison.Ordinal) && !string.Equals(descriptor.ConfigHash, record.ConfigHash, StringComparison.Ordinal)))
        {
            return null;
        }

        return descriptor.Definition;
    }

    // The instructions, as the step's options had them: the agent's own, with the instruction of its output schema where the step asked for it in
    // validated mode; chosen by the hash the manifest holds. A version that is gone is read from the record of versions where it has them.
    private async ValueTask<string?> InstructionsAsync(AgentDefinition? definition, string agent, string? version, string? sha256, List<ReconstructionGap> gaps,
        CancellationToken ct)
    {
        List<string?> candidates = [];
        if (definition is not null)
        {
            candidates.Add(definition.Instructions);
            if (definition.Output is { } output)
            {
                candidates.Add(string.IsNullOrEmpty(definition.Instructions) ? OutputContract.Instruction(output) : definition.Instructions + "\n\n" + OutputContract.Instruction(output));
            }
        }
        else if (version is not null && Services.GetService<IAgentVersionStore>() is { } versions
            && await versions.GetAsync(agent, version, ct) is { Definition: { ValueKind: JsonValueKind.Object } stored }
            && stored.TryGetProperty("instructions", out var text) && text.ValueKind == JsonValueKind.String)
        {
            candidates.Add(text.GetString());
        }

        if (candidates.Count == 0)
        {
            gaps.Add(new ReconstructionGap(ReconstructedPart.Instructions, $"The version '{version ?? "unknown"}' of the agent '{agent}' is no longer available, and the stores do not hold its instructions."));
            return null;
        }

        if (sha256 is null)
        {
            gaps.Add(new ReconstructionGap(ReconstructedPart.Instructions, "The step recorded no hash of its instructions; they are the version's, unchecked."));
            return candidates[0];
        }

        if (candidates.FirstOrDefault(c => string.Equals(RequestManifestParts.Sha256(c), sha256, StringComparison.Ordinal)) is { } matched)
        {
            return matched;
        }

        gaps.Add(new ReconstructionGap(ReconstructedPart.Instructions, "The instructions the stores hold do not match the hash the step recorded."));
        return candidates[0];
    }

    private static List<StepToolDeclaration> Tools(AgentDefinition? definition, JsonElement? manifest, List<ReconstructionGap> gaps)
    {
        var offered = manifest is { } o && o.TryGetProperty("tools", out var names) && names.ValueKind == JsonValueKind.Array
            ? names.EnumerateArray().Select(n => n.GetString() ?? string.Empty).ToList()
            : null;
        if (definition is null)
        {
            return [.. (offered ?? []).Select(n => new StepToolDeclaration(n, null, null))];
        }

        if (offered is null)
        {
            offered = [.. definition.Tools.Select(t => t.Name)];
            if (definition.Tools.Count > 0)
            {
                gaps.Add(new ReconstructionGap(ReconstructedPart.Tools, "The step recorded no tools; every tool of the agent is shown."));
            }
        }

        var bindings = offered.Select(n => definition.Tools.FirstOrDefault(t => string.Equals(t.Name, n, StringComparison.Ordinal))).ToList();
        if (bindings.Any(b => b is null))
        {
            gaps.Add(new ReconstructionGap(ReconstructedPart.Tools, "A tool the step offered is not in the agent's version."));
        }

        var known = bindings.Where(b => b is not null).Select(b => b!).ToList();
        if (manifest is { } recorded && recorded.TryGetProperty("tools_sha256", out var hash) && hash.ValueKind == JsonValueKind.String
            && !string.Equals(StepToolSet.Of(known, failed: false).DeclarationsSha256, hash.GetString(), StringComparison.Ordinal))
        {
            gaps.Add(new ReconstructionGap(ReconstructedPart.Tools, "The declarations of the tools do not match the hash the step recorded."));
        }

        return [.. offered.Select((n, i) => bindings[i] is { } b
            ? new StepToolDeclaration(b.Name, b.Descriptor.Description, b.Descriptor.ParameterSchema.Clone())
            : new StepToolDeclaration(n, null, null))];
    }

    // The session's messages before the step: every message earlier than the first that the step, a later step of the run, or a later run wrote.
    // A sequence that is missing below that point was deleted by retention.
    private async ValueTask<List<ChatMessage>> HistoryAsync(RunRecord record, int step, List<ReconstructionGap> gaps, CancellationToken ct)
    {
        var stored = new List<StoredMessage>();
        await foreach (var message in sessions.ReadMessagesAsync(record.Tenant, record.Session, MessageRange.All, ct))
        {
            stored.Add(message);
        }

        var last = stored.Where(s => s.Run == record.Id).Select(s => (long?)s.Seq).Max() ?? -1;
        var boundary = stored.Where(s => (s.Run == record.Id && s.Step >= step) || (s.Run != record.Id && s.Seq > last)).Select(s => (long?)s.Seq).Min() ?? long.MaxValue;
        var before = stored.Where(s => s.Seq < boundary).OrderBy(s => s.Seq).ToList();
        var expected = boundary == long.MaxValue ? (before.Count == 0 ? 0 : before[^1].Seq + 1) : boundary;
        if (before.Count < expected)
        {
            gaps.Add(new ReconstructionGap(ReconstructedPart.History,
                $"{expected - before.Count} messages of the session before the step were deleted, as retention deletes them; the history shows those that remain."));
        }

        return [.. before.Select(s => s.ToChatMessage())];
    }

    // The history as the context strategy left it, from the manifest: the ranges of indexes it kept and the messages it wrote, in their places.
    private static List<ChatMessage> Reduce(List<ChatMessage> history, JsonElement? recorded, List<ReconstructionGap> gaps)
    {
        if (recorded is not { ValueKind: JsonValueKind.Object } part)
        {
            return history;
        }

        if (!part.TryGetProperty("kept_ranges", out var ranges) || !part.TryGetProperty("written_detail", out var places))
        {
            gaps.Add(new ReconstructionGap(ReconstructedPart.History, "The context strategy reduced the history, and the step did not record where each message came from."));
            return history;
        }

        var kept = new Queue<int>(ranges.EnumerateArray().SelectMany(r => Enumerable.Range(r[0].GetInt32(), r[1].GetInt32() - r[0].GetInt32() + 1)));
        var written = new Queue<string?>(part.TryGetProperty("written", out var texts) ? texts.EnumerateArray().Select(t => t.GetString()) : []);
        var at = places.EnumerateArray().ToDictionary(p => p.GetProperty("at").GetInt32(), p => p.GetProperty("role").GetString() ?? "system");
        var count = part.TryGetProperty("kept", out var total) ? total.GetInt32() : kept.Count + at.Count;
        var result = new List<ChatMessage>(count);
        for (var i = 0; i < count; i++)
        {
            if (at.TryGetValue(i, out var role))
            {
                result.Add(new ChatMessage(new ChatRole(role), written.Count > 0 ? written.Dequeue() : null));
            }
            else if (kept.Count > 0 && kept.Peek() < history.Count)
            {
                result.Add(history[kept.Dequeue()]);
            }
            else
            {
                gaps.Add(new ReconstructionGap(ReconstructedPart.History, "A message the context strategy kept is no longer in the session."));
                break;
            }
        }

        return result;
    }

    // Each provider's block, in the agent's order, from the context item the manifest names.
    private async ValueTask<List<ChatMessage>> ContextAsync(RunRecord record, JsonElement? recorded, List<ReconstructionGap> gaps, CancellationToken ct)
    {
        if (recorded is not { ValueKind: JsonValueKind.Array } notes || notes.GetArrayLength() == 0)
        {
            return [];
        }

        if (Services.GetService<IContextItemStore>() is not { } store)
        {
            gaps.Add(new ReconstructionGap(ReconstructedPart.Context, "No context item store is registered."));
            return [];
        }

        var items = await store.ReadAsync(record.Tenant, record.Id, ct);
        var blocks = new List<ChatMessage>();
        foreach (var note in notes.EnumerateArray())
        {
            var key = note.GetProperty("key").GetString();
            var step = note.GetProperty("step").GetInt32();
            if (items.FirstOrDefault(i => i.Step == step && string.Equals(i.ProviderKey, key, StringComparison.Ordinal)) is not { } item)
            {
                gaps.Add(new ReconstructionGap(ReconstructedPart.Context, $"What the provider '{key}' supplied at step {step} was deleted."));
                continue;
            }

            if (note.TryGetProperty("sha256", out var sha) && !string.Equals(sha.GetString(), item.ContentSha256, StringComparison.Ordinal)
                && !string.Equals(sha.GetString(), RequestManifestParts.Sha256(item.Content.GetRawText()), StringComparison.Ordinal))
            {
                gaps.Add(new ReconstructionGap(ReconstructedPart.Context, $"What the provider '{key}' supplied does not match the hash the step recorded."));
            }

            if (ContextBlock.FromJson(item.Content).ToMessage() is { } message)
            {
                blocks.Add(message);
            }
        }

        return blocks;
    }

    private static string? Text(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
