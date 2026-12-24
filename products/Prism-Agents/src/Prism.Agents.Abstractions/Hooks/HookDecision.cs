using System.Diagnostics.CodeAnalysis;

namespace Prism.Agents.Hooks;

/// <summary>What a hook decided (design 04, section 8; AGT-9).</summary>
public enum HookDecisionKind
{
    /// <summary>The operation proceeds as it is.</summary>
    Continue,

    /// <summary>The operation proceeds with the hook's change, which the next hook sees.</summary>
    Change,

    /// <summary>The operation does not proceed: a run or a model call ends the run with <c>hook.vetoed</c>; a tool call is not executed, or its
    /// result is not given, and the model reads the reason.</summary>
    Veto,
}

/// <summary>A hook's answer about one operation (design 04, section 8): continue, change it with an edit, or veto it with a reason.</summary>
/// <typeparam name="TEdit">The change the hook may make, such as <see cref="ToolCallEdit"/>.</typeparam>
public readonly record struct HookDecision<TEdit>
    where TEdit : class
{
    private HookDecision(HookDecisionKind kind, TEdit? edit, string? reason)
    {
        Kind = kind;
        Edit = edit;
        Reason = reason;
    }

    /// <summary>What the hook decided. The default value continues.</summary>
    public HookDecisionKind Kind { get; }

    /// <summary>The change, for <see cref="HookDecisionKind.Change"/>.</summary>
    public TEdit? Edit { get; }

    /// <summary>Why the hook vetoed, for <see cref="HookDecisionKind.Veto"/>: what the caller and, for a tool call, the model are told.</summary>
    public string? Reason { get; }

    /// <summary>The operation proceeds as it is.</summary>
    [SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "The decision's shape is the design's (design 04, section 8).")]
    public static HookDecision<TEdit> Continue => default;

    /// <summary>The operation proceeds with a change.</summary>
    /// <param name="edit">The change.</param>
    /// <returns>The decision.</returns>
    [SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "The decision's shape is the design's (design 04, section 8).")]
    public static HookDecision<TEdit> Change(TEdit edit) => new(HookDecisionKind.Change, edit ?? throw new ArgumentNullException(nameof(edit)), null);

    /// <summary>The operation does not proceed.</summary>
    /// <param name="reason">Why: what the caller, or the model for a tool call, is told. Say what is wrong, with no internal detail.</param>
    /// <returns>The decision.</returns>
    [SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "The decision's shape is the design's (design 04, section 8).")]
    public static HookDecision<TEdit> Veto(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new(HookDecisionKind.Veto, null, reason);
    }
}
