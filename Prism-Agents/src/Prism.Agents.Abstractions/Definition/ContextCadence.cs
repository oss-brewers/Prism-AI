namespace Prism.Agents;

/// <summary>When a context provider is asked for context (design 07, section 4).</summary>
public enum ContextCadence
{
    /// <summary>Once per run, at its first step, for the run's input. Later steps and a resumed run read the item that was recorded, so the model
    /// sees the same context at every step and nothing is retrieved twice. The default.</summary>
    Run,

    /// <summary>Before every model call. A replayed step reads its own item.</summary>
    Step,
}
