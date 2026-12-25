using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Agents.Guardrails;
using Prism.Agents.Tenancy;

namespace Prism.Studio.Runtime.Guardrails;

/// <summary>Where a text was judged.</summary>
public enum GuardrailStageOf
{
    /// <summary>The run's input.</summary>
    Input,

    /// <summary>A tool call's arguments.</summary>
    ToolCall,

    /// <summary>The run's answer.</summary>
    Output,
}

/// <summary>What a guardrail of the pack is judging: the stage, the run and its tenant.</summary>
public sealed record GuardrailCall(GuardrailStageOf Stage, TenantId Tenant, Prism.Agents.RunId Run);

/// <summary>A guardrail of the pack that judges texts, at any of the three stages it is registered for: the input's text, each string of a tool
/// call's arguments, the answer (each string of a structured one). An escalation is a tool call's; at the input or the output it blocks.</summary>
public abstract class TextGuardrail(string id) : IInputGuardrail, IToolCallGuardrail, IOutputGuardrail
{
    /// <inheritdoc cref="IInputGuardrail.Id" />
    public string Id { get; } = id;

    /// <summary>Judges one text.</summary>
    protected abstract ValueTask<GuardrailVerdict> JudgeAsync(string text, GuardrailCall call, CancellationToken ct);

    /// <inheritdoc />
    public async ValueTask<GuardrailVerdict> CheckAsync(InputGuardrailContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Final(await JudgeAsync(context.Text, new GuardrailCall(GuardrailStageOf.Input, context.Tenant, context.Run), ct), escalates: false);
    }

    /// <inheritdoc />
    public async ValueTask<GuardrailVerdict> CheckAsync(ToolCallGuardrailContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return await JudgeJsonAsync(context.Arguments, new GuardrailCall(GuardrailStageOf.ToolCall, context.Tenant, context.Run), escalates: true, ct);
    }

    /// <inheritdoc />
    public async ValueTask<GuardrailVerdict> CheckAsync(OutputGuardrailContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var call = new GuardrailCall(GuardrailStageOf.Output, context.Tenant, context.Run);
        if (context.StructuredOutput is { } structured)
        {
            return await JudgeJsonAsync(structured, call, escalates: false, ct);
        }

        return context.Output is null ? GuardrailVerdict.Allowed : Final(await JudgeAsync(context.Output, call, ct), escalates: false);
    }

    private static GuardrailVerdict Final(GuardrailVerdict verdict, bool escalates) => verdict switch
    {
        GuardrailVerdict.Escalate escalate when !escalates => new GuardrailVerdict.Block(escalate.Reason),
        _ => verdict,
    };

    // Each string of a JSON value is judged; the first block or escalation decides, and changes are gathered into one replacement.
    private async ValueTask<GuardrailVerdict> JudgeJsonAsync(JsonElement value, GuardrailCall call, bool escalates, CancellationToken ct)
    {
        var node = JsonNode.Parse(value.GetRawText());
        var reasons = new List<string>();
        var (stop, replaced) = await WalkAsync(node, call, reasons, ct);
        if (stop is not null)
        {
            return Final(stop, escalates);
        }

        return reasons.Count == 0
            ? GuardrailVerdict.Allowed
            : new GuardrailVerdict.Change(JsonSerializer.SerializeToElement(replaced), string.Join("; ", reasons.Distinct(StringComparer.Ordinal)));
    }

    private async ValueTask<(GuardrailVerdict? Stop, JsonNode? Node)> WalkAsync(JsonNode? node, GuardrailCall call, List<string> reasons, CancellationToken ct)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (key, child) in o.ToList())
                {
                    var (stop, replaced) = await WalkAsync(child, call, reasons, ct);
                    if (stop is not null)
                    {
                        return (stop, null);
                    }

                    o[key] = replaced?.DeepClone();
                }

                return (null, o);
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                {
                    var (stop, replaced) = await WalkAsync(a[i], call, reasons, ct);
                    if (stop is not null)
                    {
                        return (stop, null);
                    }

                    a[i] = replaced?.DeepClone();
                }

                return (null, a);
            case JsonValue v when v.TryGetValue<string>(out var text):
                switch (await JudgeAsync(text, call, ct))
                {
                    case GuardrailVerdict.Change change:
                        reasons.Add(change.Reason);
                        return (null, JsonNode.Parse(change.Replacement.GetRawText()));
                    case GuardrailVerdict.Allow:
                        return (null, v);
                    case var stop:
                        return (stop, null);
                }

            default:
                return (null, node);
        }
    }

    /// <summary>A change of a text to another text.</summary>
    protected static GuardrailVerdict.Change Changed(string text, string reason) => new(JsonSerializer.SerializeToElement(text), reason);
}
