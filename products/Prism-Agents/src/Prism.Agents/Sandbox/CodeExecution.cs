using Microsoft.Extensions.AI;
using Prism.Agents.Definition;
using Prism.Agents.Tools;

namespace Prism.Agents.Sandbox;

/// <summary>The code execution tool, <c>execute_code</c> (design 10, section 11; SBX-12, SEC-5): the one way the runtime runs code that a model
/// wrote. Its descriptor is <see cref="RuntimeTools.ExecuteCodeDescriptor"/>; this is its implementation. Code execution is off unless a
/// definition adds the tool, and an agent that adds it is refused when the host starts unless a registered sandbox provider meets its policy
/// (SBX-11). Each call passes the tool pipeline like any other, state-changing by default, so approval, guardrails, limits and the result
/// policy apply; it runs in the sandbox of the run's session through the sandbox port alone, copies the files it names in from the file store,
/// stores what the program left as files of the run, and is audited as <c>sandbox.execution</c>.</summary>
public static class CodeExecution
{
    /// <summary>How long one call may take by default: the design's wall-clock limit of an execution, with room to copy files in and out.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(3);

    /// <summary>The tool's function, for <c>AgentBuilder.AddTool</c>; it declares its risk class, state-changing. Prefer
    /// <see cref="AddCodeExecution"/>, which also marks the tool as needing a sandbox and gives it its timeout.</summary>
    /// <returns>The function.</returns>
    public static AIFunction CreateTool() => new ExecuteCodeFunction();

    /// <summary>Adds <c>execute_code</c> to an agent: state-changing, needing a sandbox, with a timeout of <see cref="DefaultTimeout"/>. The
    /// agent's sandbox policy (<c>WithSandbox</c>) may tighten the deployment's and the tenant's.</summary>
    /// <param name="builder">The agent's builder.</param>
    /// <param name="configure">Changes to the tool's settings, such as a longer timeout or approval-friendly limits on its result.</param>
    /// <returns>The builder.</returns>
    public static AgentBuilder AddCodeExecution(this AgentBuilder builder, Action<ToolOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddTool(CreateTool(), ToolRisk.StateChanging, options =>
        {
            options.Timeout = DefaultTimeout;
            configure?.Invoke(options);
            options.RequiresSandbox = true;
        });
    }
}
