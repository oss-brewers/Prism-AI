namespace Prism.Agents.PrismWorkflow;

/// <summary>What a process of the Prism AI Workflow host does (design 08, section 3.1), so that a deployment can start runs in one process and
/// execute them in another.</summary>
[Flags]
public enum RunHostRole
{
    /// <summary>Starts runs, reads them and controls them; runs no dispatcher. On shutdown it asks the runs it claimed directly to yield at
    /// their next step boundary and waits for them (design 08, section 3.8; finding N21).</summary>
    Starter = 1,

    /// <summary>Executes runs: Prism AI Workflow's dispatcher, its drain and its approval expiry, and the projection of runs onto their records.</summary>
    Worker = 2,

    /// <summary>Both: one process that starts and executes runs.</summary>
    All = Starter | Worker,
}
