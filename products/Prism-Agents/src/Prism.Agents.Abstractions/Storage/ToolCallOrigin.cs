namespace Prism.Agents.Storage;

/// <summary>Where a tool call came from (design 02, section 4.5).</summary>
public enum ToolCallOrigin
{
    /// <summary>The model's response.</summary>
    Model,

    /// <summary>Code in a sandbox.</summary>
    Sandbox,

    /// <summary>A delegate's run.</summary>
    Delegate,

    /// <summary>A tool the provider runs itself.</summary>
    Provider,
}
