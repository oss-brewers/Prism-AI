using System.Text.Json;
using Prism.Studio.Extensions;
using Prism.Studio.Plans;

namespace Prism.Studio.Runtime.Guardrails;

/// <summary>The guardrails of the runtime, by identifier (L05, section 8). The pack is the interim measure of STU-DEP-7: it ends when Prism-Agents
/// has a library of guardrails as data.</summary>
public sealed class GuardrailRegistry
{
    /// <summary>The code of a plan whose guardrail this runtime does not have.</summary>
    public const string UnknownGuardrail = "studio.runtime.unknown_guardrail";

    /// <summary>The code of a guardrail whose settings or stage its factory refuses.</summary>
    public const string InvalidGuardrail = "studio.runtime.guardrail_settings";

    private readonly Dictionary<string, IGuardrailFactory> _byId = new(StringComparer.Ordinal);

    /// <summary>Creates the registry; two factories of one identifier are a configuration error.</summary>
    public GuardrailRegistry(IEnumerable<IGuardrailFactory> factories)
    {
        ArgumentNullException.ThrowIfNull(factories);
        foreach (var factory in factories)
        {
            if (!_byId.TryAdd(factory.Id, factory))
            {
                throw new InvalidOperationException($"Two guardrail factories claim the identifier '{factory.Id}'.");
            }
        }
    }

    /// <summary>The identifiers.</summary>
    public IReadOnlyCollection<string> Ids => _byId.Keys;

    /// <summary>The factory of an identifier; null when there is none.</summary>
    public IGuardrailFactory? For(string id) => _byId.GetValueOrDefault(id);

    /// <summary>A planned guardrail: an input, tool-call or output guardrail of Prism-Agents, by the plan's stage, answering to
    /// <c>&lt;id&gt;@&lt;hash prefix&gt;</c>.</summary>
    public object Create(GuardrailPlan plan, GuardrailActivation activation)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(activation);
        var factory = For(plan.Id) ?? throw new AgentBuildException(new Error(UnknownGuardrail, $"There is no guardrail '{plan.Id}' in this runtime.", ErrorKind.Unprocessable));
        if (!factory.Stages.Contains(plan.Stage))
        {
            throw Invalid(plan, $"cannot guard the stage {plan.Stage}; it guards {string.Join(", ", factory.Stages)}");
        }

        var settings = plan.Settings.ValueKind == JsonValueKind.Undefined ? PlanJson.EmptyObject : plan.Settings;
        if (PlanSchema.Validate(factory.SettingsSchema, settings) is { Count: > 0 } errors)
        {
            throw Invalid(plan, "has settings its schema refuses: " + string.Join("; ", errors.Select(e => $"{e.Path} {e.Message}")));
        }

        try
        {
            return factory.Create(settings, activation with { Id = $"{plan.Id}@{plan.Hash[..Math.Min(8, plan.Hash.Length)]}", OnFinding = plan.OnFinding });
        }
        catch (ArgumentException exception)
        {
            throw Invalid(plan, exception.Message);
        }
    }

    private static AgentBuildException Invalid(GuardrailPlan plan, string what) =>
        new(new Error(InvalidGuardrail, $"The guardrail '{plan.Id}' {what}.", ErrorKind.Unprocessable));
}
