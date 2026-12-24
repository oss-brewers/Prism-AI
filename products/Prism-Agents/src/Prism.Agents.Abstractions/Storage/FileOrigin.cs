namespace Prism.Agents.Storage;

/// <summary>Where a file came from (design 02, section 4.8).</summary>
public enum FileOrigin
{
    /// <summary>A run's input.</summary>
    Input,

    /// <summary>A tool's result.</summary>
    Tool,

    /// <summary>Code in a sandbox.</summary>
    Sandbox,
}
