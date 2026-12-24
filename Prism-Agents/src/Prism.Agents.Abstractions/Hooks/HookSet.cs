using Prism.Agents.Internal;

namespace Prism.Agents.Hooks;

/// <summary>The hooks of an agent (design 04, section 8; AGT-9), each list in registration order, and how long a hook may take. Hooks registered
/// for the deployment run before an agent's own. A hook is code: two sets are equal when they hold the same instances in the same order and
/// the same time limit, and hooks are not in the configuration hash.</summary>
public sealed record HookSet
{
    private readonly IReadOnlyList<IRunHook> _run = [];
    private readonly IReadOnlyList<IModelCallHook> _modelCalls = [];
    private readonly IReadOnlyList<IToolCallHook> _toolCalls = [];

    /// <summary>No hook.</summary>
    public static HookSet None { get; } = new();

    /// <summary>The default time limit of a hook: ten seconds, as a stage of screening (design 06, section 9).</summary>
    public static TimeSpan DefaultTimeout => TimeSpan.FromSeconds(10);

    /// <summary>The hooks before and after a run.</summary>
    public IReadOnlyList<IRunHook> Run { get => _run; init => _run = Frozen.List(value); }

    /// <summary>The hooks before and after a model call.</summary>
    public IReadOnlyList<IModelCallHook> ModelCalls { get => _modelCalls; init => _modelCalls = Frozen.List(value); }

    /// <summary>The hooks before and after a tool call.</summary>
    public IReadOnlyList<IToolCallHook> ToolCalls { get => _toolCalls; init => _toolCalls = Frozen.List(value); }

    /// <summary>How long one hook may take before it is taken to have vetoed. Default: <see cref="DefaultTimeout"/>.</summary>
    public TimeSpan Timeout { get; init; } = DefaultTimeout;

    /// <summary>Whether the set holds no hook.</summary>
    public bool IsEmpty => Run.Count == 0 && ModelCalls.Count == 0 && ToolCalls.Count == 0;

    /// <inheritdoc />
    public bool Equals(HookSet? other) =>
        other is not null && Timeout == other.Timeout && Run.SequenceEqual(other.Run, ReferenceEqualityComparer.Instance)
        && ModelCalls.SequenceEqual(other.ModelCalls, ReferenceEqualityComparer.Instance) && ToolCalls.SequenceEqual(other.ToolCalls, ReferenceEqualityComparer.Instance);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Run.Count, ModelCalls.Count, ToolCalls.Count, Timeout);
}
