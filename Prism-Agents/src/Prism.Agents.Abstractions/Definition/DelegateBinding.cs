using Prism.Agents.Tools;

namespace Prism.Agents;

/// <summary>An agent that another agent may call as a tool (design 04, section 10.2; ORC-2): the tool <c>delegate_to_&lt;agent&gt;</c>, whose one
/// argument is the task. A call runs the agent as a child run of the caller, through the tool pipeline like any call, under one budget with its
/// tree, and its final output, or its structured output, is the call's result.</summary>
public sealed record DelegateBinding
{
    /// <summary>The prefix of a delegation tool's name.</summary>
    public const string ToolPrefix = "delegate_to_";

    /// <summary>The agent the task is delegated to, by its name; its current version when the call starts it.</summary>
    public required string Agent { get; init; }

    /// <summary>What the calling model is told the agent does.</summary>
    public required string Description { get; init; }

    /// <summary>The risk class of the delegation tool. When null it is the class of the most dangerous tool the agent has, its own delegates
    /// included, where the catalogue can see the agent when the host starts, and <see cref="ToolRisk.Destructive"/> otherwise.</summary>
    public ToolRisk? Risk { get; init; }

    /// <summary>Whether the child is given the conversation of the caller's session (its text, without tool calls) before the task. Default:
    /// false; the child sees the task alone (design 04, section 10.2).</summary>
    public bool PassConversation { get; init; }

    /// <summary>Whether a child that does not complete ends the calling run, as a failed tool marked to end the run does. Default: false; the
    /// calling model reads why the child failed, and goes on.</summary>
    public bool FailureEndsRun { get; init; }

    /// <summary>The most bytes of the child's output that the calling model reads; a tool's default limit when null.</summary>
    public int? MaxResultBytes { get; init; }

    /// <summary>The name of the delegation tool: <c>delegate_to_&lt;agent&gt;</c>.</summary>
    public string ToolName => ToolPrefix + Agent;
}

/// <summary>What an agent that takes the conversation by a handoff sees of the tool calls made before it (design 04, section 10.3; ORC-1). The
/// messages themselves are always seen: the target continues the conversation.</summary>
public enum HandoffHistory
{
    /// <summary>The handoff calls and their results are left out; every other call is seen. The default.</summary>
    DropHandoffCalls,

    /// <summary>Every call is seen, the handoff calls included.</summary>
    KeepAll,

    /// <summary>The tool calls and results of the other agents are left out, and their messages are seen as text.</summary>
    DropOtherAgentsToolCalls,
}
