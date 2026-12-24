namespace Prism.Agents.Tools;

/// <summary>What happens to a tool result that is larger than <see cref="ToolDescriptor.MaxResultBytes"/> (design 06, section 5).</summary>
public enum ResultOverflow
{
    /// <summary>The result is cut to the limit, and marked as cut.</summary>
    Truncate,

    /// <summary>The result is written to the file store, and the model receives a reference to it.</summary>
    Store,
}
