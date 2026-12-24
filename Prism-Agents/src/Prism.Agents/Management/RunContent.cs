using System.Text.Json;
using Prism.Agents.Events;
using Prism.Agents.Runs;
using Prism.Agents.Storage;

namespace Prism.Agents.Management;

/// <summary>The content rule of design 04, section 11 and design 09, section 6: reading the content of a run (its output, its messages, the
/// model's responses, the arguments and results of its tool calls, text deltas and the questions it asks) needs <c>runs.read_content</c>,
/// apart from reading its metadata. These methods leave the content out of what a caller without it reads, and keep the hashes, the
/// identifiers, the usage and the times.</summary>
internal static class RunContent
{
    /// <summary>What stands for content that is left out, where a value is required: JSON <c>null</c>.</summary>
    public static readonly JsonElement Withheld = JsonElement.Parse("null");

    public static RunRecord Strip(RunRecord run) => run with { Output = null, StructuredOutput = null };

    public static RunResult Strip(RunResult result) => result with { Output = null, StructuredOutput = null, Messages = [] };

    public static StepRecord Strip(StepRecord step) => step with
    {
        Response = step.Response with { Response = Withheld, RequestManifest = null },
        Calls = [.. step.Calls.Select(Strip)],
    };

    public static ToolCallView Strip(ToolCallView call) => call with { Arguments = Withheld, EffectiveArguments = null, Result = null };

    /// <summary>The event as a caller without the content permission reads it; null for one that is content only (a delta).</summary>
    public static RunEvent? Strip(RunEvent runEvent) => runEvent switch
    {
        ContentDeltaEvent or ReasoningDeltaEvent => null,
        InputRequestedEvent asked => asked with { Question = null },
        _ => runEvent,
    };
}
