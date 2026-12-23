namespace Prism.Agents.Storage;

/// <summary>What screening decided for a call (design 06, section 3).</summary>
public enum ToolVerdict
{
    /// <summary>The call may run.</summary>
    Allow,

    /// <summary>The call is refused; the model receives the reason.</summary>
    Deny,

    /// <summary>The call needs a person's decision first.</summary>
    Approval,
}
