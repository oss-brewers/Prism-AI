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

    /// <summary>The call asks the end user a question (<c>ask_user</c>; design 08, section 4.6; WP-4.10): it does not execute, and the user's
    /// answer becomes its result.</summary>
    Input,
}
