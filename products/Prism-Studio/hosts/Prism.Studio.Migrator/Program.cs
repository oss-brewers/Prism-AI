using Microsoft.Extensions.Configuration;
using Prism.Studio.Migrator;

// prism-studio migrate --all [--connection <owner connection string>] [--allow-insecure-transport] [--app-login <name>]
// --app-login creates the hosts' login when it is missing and grants it every component's application role; its password, when set, is
// Prism:Studio:Stores:PostgreSql:AppPassword (from the environment, never the command line).
// The owner's connection string comes from --connection, or Prism:Studio:Stores:PostgreSql:OwnerConnectionString, or
// Prism:Studio:Stores:PostgreSql:ConnectionString (appsettings.json beside the tool, then the environment, e.g.
// Prism__Studio__Stores__PostgreSql__OwnerConnectionString).
if (args is not ["migrate", "--all", ..])
{
    await Console.Error.WriteLineAsync("usage: prism-studio migrate --all [--connection <owner connection string>] [--allow-insecure-transport] [--app-login <name>]");
    return 2;
}

var configuration = new ConfigurationBuilder()
    .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: true)
    .AddEnvironmentVariables()
    .Build();
var index = Array.IndexOf(args, "--connection");
var connection = index >= 0 && index + 1 < args.Length
    ? args[index + 1]
    : configuration["Prism:Studio:Stores:PostgreSql:OwnerConnectionString"] ?? configuration["Prism:Studio:Stores:PostgreSql:ConnectionString"];
if (string.IsNullOrWhiteSpace(connection))
{
    await Console.Error.WriteLineAsync("No connection string: pass --connection, or set Prism:Studio:Stores:PostgreSql:OwnerConnectionString.");
    return 2;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
var migrator = new SuiteMigrator(TimeProvider.System) { AllowInsecureTransport = args.Contains("--allow-insecure-transport") };
var results = await migrator.MigrateAllAsync(connection, cancellation.Token);
foreach (var result in results)
{
    await Console.Out.WriteLineAsync($"{result.Component} ({result.Schema}): {(result.Applied.Count == 0 ? "up to date" : string.Join(", ", result.Applied))}");
}

var login = Array.IndexOf(args, "--app-login");
if (login >= 0 && login + 1 < args.Length)
{
    await SuiteMigrator.GrantApplicationRolesAsync(connection, args[login + 1], configuration["Prism:Studio:Stores:PostgreSql:AppPassword"], cancellation.Token);
    await Console.Out.WriteLineAsync($"{args[login + 1]}: granted {string.Join(", ", SuiteMigrator.ApplicationRoles)} where they exist");
}

return 0;
