using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Storage;

namespace Prism.Agents.Tools;

/// <summary>The function of a built-in tool of this package (design 06, sections 1 and 10): its descriptor's name, description and schema, a
/// written schema rather than one reflected from a method, so that the package stays trimmable; and a call that reads its
/// <see cref="ToolContext"/> from the arguments, where the tool pipeline bound it. A call that was not made through the pipeline has no
/// context, and is refused: a built-in tool never runs for nobody.</summary>
/// <param name="descriptor">The tool's descriptor.</param>
internal abstract class BuiltInFunction(ToolDescriptor descriptor) : AIFunction
{
    private readonly IReadOnlyDictionary<string, object?> _properties = new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        [ToolDescriptor.RiskProperty] = descriptor.Risk,
    };

    public ToolDescriptor Descriptor { get; } = descriptor;

    public override string Name => Descriptor.Name;

    public override string Description => Descriptor.Description;

    public override JsonElement JsonSchema => Descriptor.ParameterSchema;

    public override IReadOnlyDictionary<string, object?> AdditionalProperties => _properties;

    protected sealed override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var context = ToolContext.From(arguments)
            ?? throw new InvalidOperationException($"The built-in tool '{Name}' runs for a run, with the ToolContext the tool pipeline binds; this call was not made through it.");
        cancellationToken.ThrowIfCancellationRequested();
        return await RunAsync(arguments, context, cancellationToken);
    }

    /// <summary>Runs one call.</summary>
    /// <param name="arguments">The call's arguments.</param>
    /// <param name="context">Who the call runs for.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The result, as JSON.</returns>
    protected abstract ValueTask<JsonElement> RunAsync(AIFunctionArguments arguments, ToolContext context, CancellationToken ct);

    /// <summary>A string argument, as the pipeline gives it (a JSON element) or as a caller gives it (a string); null when it is absent or not a
    /// string.</summary>
    /// <param name="arguments">The arguments.</param>
    /// <param name="name">The argument's name.</param>
    /// <returns>The value, or null.</returns>
    protected static string? Text(AIFunctionArguments arguments, string name) =>
        arguments.TryGetValue(name, out var value) ? value switch
        {
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } json => json.GetString(),
            _ => null,
        } : null;

    /// <summary>The clock of the host, for the times a tool writes.</summary>
    /// <param name="context">The call's context.</param>
    /// <returns>The clock.</returns>
    protected static TimeProvider Time(ToolContext context) => context.Services.GetService<TimeProvider>() ?? TimeProvider.System;

    /// <summary>Builds a JSON result with a writer, so that no type is serialised by reflection.</summary>
    /// <param name="write">Writes the value.</param>
    /// <returns>The result.</returns>
    protected static JsonElement Json(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            write(writer);
        }

        return JsonElement.Parse(buffer.WrittenSpan);
    }

    /// <summary>Writes an audit record of a refusal, where the host has an audit writer (design 09, section 8.1): identifiers only, never the
    /// content of the call.</summary>
    /// <param name="context">The call's context.</param>
    /// <param name="action">The action, such as <c>outbound.blocked</c>.</param>
    /// <param name="targetKind">What was refused.</param>
    /// <param name="targetId">Which.</param>
    /// <param name="reason">Why, as a code.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>A task that completes when the record is written.</returns>
    protected async ValueTask AuditRefusalAsync(ToolContext context, string action, string targetKind, string targetId, string reason, CancellationToken ct)
    {
        if (context.Services.GetService<IAuditWriter>() is not { } audit)
        {
            return;
        }

        await audit.WriteAsync(context.Tenant, new AuditRecordDraft
        {
            ActorKind = AuditActorKinds.Agent,
            ActorId = context.Agent,
            Action = action,
            TargetKind = targetKind,
            TargetId = targetId,
            Outcome = AuditOutcomes.Denied,
            Run = context.Run,
            Details = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["tool"] = Name,
                ["step"] = context.Step.ToString(CultureInfo.InvariantCulture),
                ["call_id"] = context.CallId,
                ["reason"] = reason,
            },
            At = Time(context).GetUtcNow(),
        }, ct);
    }
}
