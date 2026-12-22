namespace PrismRag.Plugins.Sdk;

/// <summary>
/// The tables a plugin keeps in the platform's relational database, as ordered SQL scripts. The migrator applies
/// the scripts it has not applied yet, in order, each once, and records them in a history table of the
/// component's own; the hosts never change the schema, because their database role cannot.
/// </summary>
/// <param name="Component">
/// The name the scripts are recorded under, a plain lower-case identifier such as <c>queue_postgres</c>. The
/// history table is <c>__migrations_&lt;component&gt;</c>.
/// </param>
/// <param name="Scripts">The scripts, oldest first. A released script is never changed; a change is a new script.</param>
public sealed record PluginSchema(string Component, IReadOnlyList<PluginSchemaScript> Scripts);

/// <summary>One step of a plugin's schema.</summary>
/// <param name="Id">The step's id, unique within the component and sortable, such as <c>20261125_initial</c>.</param>
/// <param name="Sql">The statements, run in one transaction.</param>
public sealed record PluginSchemaScript(string Id, string Sql);
