using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Tools;

/// <summary>The built-in tools that need the runtime (design 06, section 10; TOOL-10, HIL-4): <c>ask_user</c>, whose verdict is to wait for the
/// end user's answer, and the descriptor of <c>execute_code</c>, whose implementation is the sandbox's (design 10, section 11). The tools that
/// need no more than the abstractions, <c>http_fetch</c> and the file tools, are in the package <c>PrismAI.Agents.Tools</c>. No built-in tool
/// is on by default: an agent has one only when its definition adds it, as <c>AddTool(RuntimeTools.AskUser())</c>.</summary>
public static class RuntimeTools
{
    /// <summary>The name of the tool that asks the end user a question.</summary>
    public const string AskUserName = "ask_user";

    /// <summary>The name of the tool that runs code in a sandbox.</summary>
    public const string ExecuteCodeName = "execute_code";

    private const string AskUserDescription =
        "Asks the end user a question and waits for the answer, which becomes this call's result. Use it when you cannot go on without something only the user knows.";

    private const string ExecuteCodeDescription =
        "Runs a Python or JavaScript program in an isolated sandbox with no network, and returns its exit status, its output and the files it wrote.";

    /// <summary>The descriptor of <c>ask_user</c>: read-only; its arguments are the question and, optionally, a JSON schema for the answer.</summary>
    public static ToolDescriptor AskUserDescriptor { get; } = new()
    {
        Name = AskUserName,
        Description = AskUserDescription,
        ParameterSchema = JsonElement.Parse("""
            {"type":"object","properties":{"question":{"type":"string","description":"The question, as the user is to read it."},"answer_schema":{"type":"object","description":"A JSON schema the answer must match; free text when absent."}},"required":["question"],"additionalProperties":false}
            """),
        Risk = ToolRisk.ReadOnly,
    };

    /// <summary>The descriptor of <c>execute_code</c> (design 10, section 11): state-changing by default, so that approval and guardrails can be
    /// written against it, and needing a sandbox (SBX-11). The tool itself is the sandbox's work package (WP-6.8).</summary>
    public static ToolDescriptor ExecuteCodeDescriptor { get; } = new()
    {
        Name = ExecuteCodeName,
        Description = ExecuteCodeDescription,
        ParameterSchema = JsonElement.Parse("""
            {"type":"object","properties":{"language":{"type":"string","enum":["python","javascript"],"description":"The program's language."},"code":{"type":"string","description":"The program."},"files":{"type":"array","items":{"type":"string"},"description":"Identifiers of files of the run or the session to copy in."}},"required":["language","code"],"additionalProperties":false}
            """),
        Risk = ToolRisk.StateChanging,
        RequiresSandbox = true,
    };

    /// <summary>The function of <c>ask_user</c>, to add to an agent with <c>AddTool</c>; it declares its risk class. Screening gives its calls the
    /// verdict "needs input" with the question, and the run host waits for the answer (design 08, section 4.6). It is never executed.</summary>
    /// <returns>The function.</returns>
    public static AIFunction AskUser() => new AskUserFunction();
}

/// <summary>The function of <c>ask_user</c> (design 06, section 10). Screening recognises a call of it by this type, not by its name, so that a
/// host's own tool that happens to be called <c>ask_user</c> is screened like any other. It is not executed: the answer becomes its result.</summary>
internal sealed class AskUserFunction : AIFunction
{
    private static readonly IReadOnlyDictionary<string, object?> Properties = new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        [ToolDescriptor.RiskProperty] = ToolRisk.ReadOnly,
    };

    public override string Name => RuntimeTools.AskUserName;

    public override string Description => RuntimeTools.AskUserDescriptor.Description;

    public override JsonElement JsonSchema => RuntimeTools.AskUserDescriptor.ParameterSchema;

    public override IReadOnlyDictionary<string, object?> AdditionalProperties => Properties;

    protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("ask_user is answered by the end user through the run host; it is never executed.");
}
