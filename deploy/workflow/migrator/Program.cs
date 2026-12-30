using Prism.Workflows.Stores.PostgreSql;

// The connection string of the database's owner: the host's own setting, so the one Compose file names it once.
var connectionString = Environment.GetEnvironmentVariable("Prism__PostgreSql__ConnectionString");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("Set Prism__PostgreSql__ConnectionString to the database's owner connection.");
    return 2;
}

var result = await new WorkflowMigrator(connectionString).MigrateAsync();
Console.WriteLine(result.Applied.Count == 0
    ? $"Prism AI Workflow's schema is at version {result.ToVersion}; nothing to apply."
    : $"Prism AI Workflow's schema moved from version {result.FromVersion} to {result.ToVersion}: {string.Join(", ", result.Applied)}.");
return 0;
