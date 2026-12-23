namespace Prism.Agents.Hosting;

/// <summary>How the run host begins a run (design 08, section 1).</summary>
public enum RunStartMode
{
    /// <summary>At once, on the instance that accepted the start.</summary>
    Interactive,

    /// <summary>When an instance of the host takes it up.</summary>
    Detached,
}
