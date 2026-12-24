namespace Prism.Agents.Hosting;

/// <summary>A migration set of a component beside Prism-Agents' own, in the same database (design 02, section 8; STO-6): the run host's schema
/// <c>prism_workflow</c> under the Prism AI Workflow host. <c>prism-agents migrate</c> applies every one that the host's composition registers,
/// after the schema <c>prism_agents</c>, with the owner's connection, so that one tool creates and upgrades the tables of Prism-Agents and of its
/// run host alike.</summary>
public interface ISchemaMigration
{
    /// <summary>The component whose schema it migrates, such as <c>prism_workflow</c>.</summary>
    string Component { get; }

    /// <summary>Applies every script of the set that the database has not had, in order.</summary>
    /// <param name="ownerConnectionString">The owner's connection, which alone may change the schema.</param>
    /// <param name="ct">Cancels the migration between scripts.</param>
    /// <returns>The names of the scripts applied; empty when the schema was current.</returns>
    ValueTask<IReadOnlyList<string>> MigrateAsync(string ownerConnectionString, CancellationToken ct);
}
