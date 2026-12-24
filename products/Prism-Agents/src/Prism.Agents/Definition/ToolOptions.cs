using Prism.Agents.Tools;

namespace Prism.Agents.Definition;

/// <summary>The settings of a tool as it is added to an agent (design 06, section 1), such as <c>tool =&gt; tool.Timeout = TimeSpan.FromSeconds(20)</c>.</summary>
public sealed class ToolOptions
{
    /// <summary>How long one call may take. Default: 60 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>How a call is retried on a transient failure; by the risk class when null (<see cref="ToolRetryPolicy.For"/>).</summary>
    public ToolRetryPolicy? Retry { get; set; }

    /// <summary>Whether a failure of the tool ends the run. Default: false.</summary>
    public bool ErrorsEndRun { get; set; }

    /// <summary>The largest result the model receives, in bytes. Default: 64 KiB.</summary>
    public int MaxResultBytes { get; set; } = 64 * 1024;

    /// <summary>What happens to a larger result. Default: <see cref="ResultOverflow.Truncate"/>.</summary>
    public ResultOverflow OnOverflow { get; set; } = ResultOverflow.Truncate;

    /// <summary>Whether calls may run beside other calls; by the risk class when null.</summary>
    public bool? ParallelSafe { get; set; }

    /// <summary>Whether the tool executes code, and so needs a sandbox.</summary>
    public bool RequiresSandbox { get; set; }

    /// <summary>The kinds of credential the tool needs.</summary>
    public IList<string> CredentialKinds { get; } = [];
}
