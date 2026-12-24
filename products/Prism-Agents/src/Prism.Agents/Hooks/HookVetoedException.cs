namespace Prism.Agents.Hooks;

/// <summary>A hook vetoed a model call, or failed on one (design 04, section 8): thrown out of the model chain, before anything of the call is
/// recorded, and turned by the stepper into the end of the run with <c>hook.vetoed</c>.</summary>
internal sealed class HookVetoedException : Exception
{
    public HookVetoedException(string reason)
        : base(reason)
    {
    }
}
