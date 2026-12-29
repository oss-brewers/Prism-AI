using Microsoft.Extensions.Configuration;
using Prism.Studio.Migrator;

// prism-studio migrate --all [--connection <owner connection string>] [--allow-insecure-transport] [--app-login <name>] [--management-login <name>]
// --app-login creates the hosts' login when it is missing and grants it every component's application role; its password, when set, is
// Prism:Studio:Stores:PostgreSql:AppPassword, or the content of the file Prism:Studio:Stores:PostgreSql:AppPasswordFile (from the environment,
// never the command line). --management-login does the same for Prism-Agents' management login (prism_agents_management: reads across tenants,
// for its retention pass and a workspace's deletion), with ManagementPassword or ManagementPasswordFile (T12.4).
// The owner's connection string comes from --connection, or Prism:Studio:Stores:PostgreSql:OwnerConnectionString, or
// Prism:Studio:Stores:PostgreSql:ConnectionString (appsettings.json beside the tool, then the environment, e.g.
// Prism__Studio__Stores__PostgreSql__OwnerConnectionString).
// prism-studio dev publish-plan <file> --workspace <slug> [--app <slug>] [--connection <connection string>]
// writes a hand-written agent plan to the store and makes it the live entry of an API app (T3.1), for tests and the first milestone; a workspace
// that does not exist is created through the lifecycle, in the state provisioning, for a host's saga to make active (T4.5).
if (args is not ["migrate", "--all", ..] and not ["dev", "publish-plan", _, ..])
{
    await Console.Error.WriteLineAsync("usage: prism-studio migrate --all [--connection <owner connection string>] [--allow-insecure-transport] [--app-login <name>] [--management-login <name>]");
    await Console.Error.WriteLineAsync("       prism-studio dev publish-plan <file> --workspace <slug> [--app <slug>] [--connection <connection string>]");
    return 2;
}

var configuration = new ConfigurationBuilder()
    .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: true)
    .AddEnvironmentVariables()
    .Build();
string? Option(string name) => Array.IndexOf(args, name) is var at and >= 0 && at + 1 < args.Length ? args[at + 1] : null;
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
if (args is ["dev", "publish-plan", var file, ..])
{
    if (!Prism.Studio.WorkspaceId.TryParse(Option("--workspace"), out var workspace))
    {
        await Console.Error.WriteLineAsync("dev publish-plan needs --workspace <slug>.");
        return 2;
    }

    // The plan is checked against the policy in force: the deployment's (Prism:Studio:Policy, as the hosts read it) and the workspace's (T4.4).
    var (deployment, problems) = Prism.Studio.Workspaces.Policy.PolicyValidation.Read(configuration);
    if (problems.Count > 0)
    {
        await Console.Error.WriteLineAsync(string.Join(Environment.NewLine, problems));
        return 2;
    }

    try
    {
        var published = await DevPublisher.PublishPlanAsync(connection, workspace, file, Option("--app"), TimeProvider.System, cancellation.Token, deployment);
        await Console.Out.WriteLineAsync($"{published.Artefact.Name}@{published.Artefact.Version}: live as version {published.App.LiveVersion} of the API app '{published.App.Slug}' ({published.App.Id})");
        return 0;
    }
    catch (PolicyCheckException exception)
    {
        foreach (var finding in exception.Findings)
        {
            await Console.Error.WriteLineAsync(DevPublisher.Describe(finding));
        }

        return 1;
    }
    catch (Prism.Studio.Plans.PlanFormatException exception)
    {
        foreach (var error in exception.Errors)
        {
            await Console.Error.WriteLineAsync($"{error.Path}: {error.Message}");
        }

        return 1;
    }
}

var migrator = new SuiteMigrator(TimeProvider.System) { AllowInsecureTransport = args.Contains("--allow-insecure-transport") };
var results = await migrator.MigrateAllAsync(connection, cancellation.Token);
foreach (var result in results)
{
    await Console.Out.WriteLineAsync($"{result.Component} ({result.Schema}): {(result.Applied.Count == 0 ? "up to date" : string.Join(", ", result.Applied))}");
}

if (Option("--app-login") is { } login)
{
    await SuiteMigrator.GrantApplicationRolesAsync(connection, login, SuiteMigrator.Password(configuration, "AppPassword"), cancellation.Token);
    await Console.Out.WriteLineAsync($"{login}: granted {string.Join(", ", SuiteMigrator.ApplicationRoles)} where they exist");
}

if (Option("--management-login") is { } management)
{
    await SuiteMigrator.GrantRolesAsync(connection, management, SuiteMigrator.Password(configuration, "ManagementPassword"), SuiteMigrator.ManagementRoles, cancellation.Token);
    await Console.Out.WriteLineAsync($"{management}: granted {string.Join(", ", SuiteMigrator.ManagementRoles)}");
}

return 0;
