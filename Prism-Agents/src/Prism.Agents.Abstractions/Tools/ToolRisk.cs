namespace Prism.Agents.Tools;

/// <summary>What a tool can do to the world (design 06, section 1; TOOL-6). Every tool declares one; there is no default, because a wrong
/// default is either unsafe or noisy.</summary>
public enum ToolRisk
{
    /// <summary>The tool reads and changes nothing. It may run twice without harm, and runs beside other calls by default.</summary>
    ReadOnly = 0,

    /// <summary>The tool changes state inside the deployment.</summary>
    StateChanging = 1,

    /// <summary>The tool is destructive, or what it does is visible outside the deployment.</summary>
    Destructive = 2,
}
