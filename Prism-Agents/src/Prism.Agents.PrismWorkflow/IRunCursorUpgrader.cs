using Prism.Agents.Hosting;

namespace Prism.Agents.PrismWorkflow;

/// <summary>Upgrades a run's cursor from one format to the next (design 08, section 3.4; STA-5): a release reads what any earlier release of the
/// same major version wrote. Registered as many times as there are formats; a checkpoint is upgraded one format at a time, from its own to
/// <see cref="RunCursor.CurrentFormatVersion"/>.</summary>
public interface IRunCursorUpgrader
{
    /// <summary>The format this upgrader reads; it writes the next.</summary>
    int FromVersion { get; }

    /// <summary>Upgrades a cursor.</summary>
    /// <param name="cursor">A cursor of <see cref="FromVersion"/>.</param>
    /// <returns>The same position, in the next format.</returns>
    RunCursor Upgrade(RunCursor cursor);
}
