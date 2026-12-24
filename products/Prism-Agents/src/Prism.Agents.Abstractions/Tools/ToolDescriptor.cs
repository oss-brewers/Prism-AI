using System.Text.Json;
using Prism.Agents.Internal;

namespace Prism.Agents.Tools;

/// <summary>What Prism-Agents knows of a tool beyond the framework's <c>AIFunction</c> (design 06, section 1): its risk class, its timeout,
/// its result limits and whether it may run beside other calls. Equal by value: the schema is compared as JSON.</summary>
public sealed record ToolDescriptor
{
    /// <summary>The key in <c>AIFunction.AdditionalProperties</c> under which a tool package or an adapter declares a tool's risk class, as a
    /// <see cref="ToolRisk"/> or its name. A tool added without a risk class takes it from there, and is refused when it has none.</summary>
    public const string RiskProperty = "prism.tool.risk";

    private readonly IReadOnlyList<string> _credentialKinds = [];

    /// <summary>The tool's name, as the model sees it.</summary>
    public required string Name { get; init; }

    /// <summary>What the model is told the tool does.</summary>
    public required string Description { get; init; }

    /// <summary>The JSON schema of the tool's arguments.</summary>
    public required JsonElement ParameterSchema { get; init; }

    /// <summary>The tool's risk class. Required: a tool must say (TOOL-6).</summary>
    public required ToolRisk Risk { get; init; }

    /// <summary>How long one call may take. Default: 60 seconds.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How a call is retried on a transient failure; null leaves it to the risk class (<see cref="ToolRetryPolicy.For"/>).</summary>
    public ToolRetryPolicy? Retry { get; init; }

    /// <summary>Whether a failure of the tool ends the run with <c>tool.failed</c>, rather than being told to the model. Default: false.</summary>
    public bool ErrorsEndRun { get; init; }

    /// <summary>The largest result the model receives, in bytes. Default: 64 KiB.</summary>
    public int MaxResultBytes { get; init; } = 64 * 1024;

    /// <summary>What happens to a larger result. Default: <see cref="ResultOverflow.Truncate"/>.</summary>
    public ResultOverflow OnOverflow { get; init; } = ResultOverflow.Truncate;

    /// <summary>Whether calls of the tool may run beside other calls; null leaves it to the risk class.</summary>
    public bool? ParallelSafe { get; init; }

    /// <summary>Whether the tool executes code, and so needs a sandbox (SBX-11).</summary>
    public bool RequiresSandbox { get; init; }

    /// <summary>The kinds of credential the tool needs, such as <c>user-token:prism-rag</c>.</summary>
    public IReadOnlyList<string> CredentialKinds { get => _credentialKinds; init => _credentialKinds = Frozen.List(value); }

    /// <summary>Whether calls of the tool may run beside other calls: <see cref="ParallelSafe"/>, or true for a read-only tool and false
    /// otherwise.</summary>
    public bool IsParallelSafe => ParallelSafe ?? Risk == ToolRisk.ReadOnly;

    /// <inheritdoc />
    public bool Equals(ToolDescriptor? other) =>
        other is not null && string.Equals(Name, other.Name, StringComparison.Ordinal) && string.Equals(Description, other.Description, StringComparison.Ordinal)
        && JsonElement.DeepEquals(ParameterSchema, other.ParameterSchema) && Risk == other.Risk && Timeout == other.Timeout && Equals(Retry, other.Retry) && ErrorsEndRun == other.ErrorsEndRun
        && MaxResultBytes == other.MaxResultBytes && OnOverflow == other.OnOverflow && ParallelSafe == other.ParallelSafe && RequiresSandbox == other.RequiresSandbox
        && CredentialKinds.SequenceEqual(other.CredentialKinds, StringComparer.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Name, Risk, Timeout, MaxResultBytes, RequiresSandbox);
}
