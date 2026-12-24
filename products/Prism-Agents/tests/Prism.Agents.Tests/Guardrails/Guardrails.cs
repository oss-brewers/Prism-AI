using System.Collections.Concurrent;
using System.Text.Json;
using Prism.Agents.Guardrails;

namespace Prism.Agents.Tests.Guardrails;

/// <summary>What the tests of WP-2.8 share: guardrails of each stage that answer as a function decides, record what they were shown, and can throw
/// or never answer.</summary>
internal static class TestGuardrails
{
    public static GuardrailVerdict Verdict(string kind, JsonElement replacement) => kind switch
    {
        "allow" => GuardrailVerdict.Allowed,
        "change" => new GuardrailVerdict.Change(replacement, "masked"),
        "block" => new GuardrailVerdict.Block("it mentions a card number"),
        _ => new GuardrailVerdict.Escalate("a person should look at this"),
    };
}

/// <summary>A guardrail of any stage with one behaviour: answer, throw, or hang until its time is up.</summary>
internal abstract class TestGuardrail<TContext>(string id, Func<TContext, GuardrailVerdict>? decide)
{
    public string Id { get; } = id;

    public ConcurrentQueue<TContext> Seen { get; } = new();

    public bool Throws { get; init; }

    public bool Hangs { get; init; }

    public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected async ValueTask<GuardrailVerdict> CheckCoreAsync(TContext context, CancellationToken ct)
    {
        Seen.Enqueue(context);
        Asked.TrySetResult();
        if (Throws)
        {
            throw new InvalidOperationException("secret-model.internal refused the guardrail's call");
        }

        if (Hangs)
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        return decide?.Invoke(context) ?? GuardrailVerdict.Allowed;
    }
}

internal sealed class InputGuardrail(string id, Func<InputGuardrailContext, GuardrailVerdict>? decide = null) : TestGuardrail<InputGuardrailContext>(id, decide), IInputGuardrail
{
    public ValueTask<GuardrailVerdict> CheckAsync(InputGuardrailContext context, CancellationToken ct) => CheckCoreAsync(context, ct);
}

internal sealed class ToolCallGuardrail(string id, Func<ToolCallGuardrailContext, GuardrailVerdict>? decide = null) : TestGuardrail<ToolCallGuardrailContext>(id, decide), IToolCallGuardrail
{
    public ValueTask<GuardrailVerdict> CheckAsync(ToolCallGuardrailContext context, CancellationToken ct) => CheckCoreAsync(context, ct);
}

internal sealed class OutputGuardrail(string id, Func<OutputGuardrailContext, GuardrailVerdict>? decide = null) : TestGuardrail<OutputGuardrailContext>(id, decide), IOutputGuardrail
{
    public ValueTask<GuardrailVerdict> CheckAsync(OutputGuardrailContext context, CancellationToken ct) => CheckCoreAsync(context, ct);
}
