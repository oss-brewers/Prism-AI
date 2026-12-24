using System.Text.Json;

namespace Prism.Agents.Tools.Pipeline;

/// <summary>The question to the user (design 06, section 10; design 08, section 4.6; HIL-4): a call of the built-in <c>ask_user</c> that every
/// stage before this one allowed does not execute; its verdict is <see cref="ToolVerdict.NeedsInput"/>, with the question and the schema of the
/// answer where the model gave one. The stage is the last of screening, so that the allow-list, validation, the policy, the guardrails and
/// the approval rules judge the call first, as they judge any other. A call is recognised by its function (<see cref="AskUserFunction"/>),
/// never by its name. The waiting and the answer are the run host's (WP-4.10).</summary>
internal sealed class AskUserStage : IToolScreeningStage
{
    public static AskUserStage Instance { get; } = new();

    public string Name => "the question to the user";

    public ValueTask<ToolVerdict> ScreenAsync(ToolScreeningCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (call.Binding?.Function is not AskUserFunction)
        {
            return ValueTask.FromResult<ToolVerdict>(ToolVerdict.Allow.Unchanged);
        }

        // Validation has run: the question is a string. A schema of the answer is kept only where it is an object.
        var question = call.Arguments.TryGetProperty("question", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
        if (string.IsNullOrWhiteSpace(question))
        {
            return ValueTask.FromResult<ToolVerdict>(new ToolVerdict.Invalid(["$.question: the question is empty."]));
        }

        JsonElement? schema = call.Arguments.TryGetProperty("answer_schema", out var value) && value.ValueKind == JsonValueKind.Object ? value.Clone() : null;
        return ValueTask.FromResult<ToolVerdict>(new ToolVerdict.NeedsInput(new InputRequestSpec(question, schema)));
    }
}
