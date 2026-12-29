// Applies the migrations of every module, the seed data, and the schema version, then exits (ADR-015).
// Deployments run it to completion before the API host and the worker start; the hosts refuse a schema
// they cannot run against.
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Migrator;
using PrismRag.ServiceDefaults;

var arguments = MigratorArguments.Parse(args);
if (arguments.Error is { } usage)
{
    await Console.Error.WriteLineAsync(usage);
    return MigratorExitCodes.Usage;
}

var builder = Host.CreateApplicationBuilder(arguments.HostArguments);
builder.Configuration.AddDeploymentSettings();
builder.AddServiceDefaults();

var connectionString = builder.Configuration.GetConnectionString(PersistenceOptions.ConnectionStringName);
if (string.IsNullOrWhiteSpace(connectionString))
{
    await Console.Error.WriteLineAsync($"No database is configured. Set the connection string ConnectionStrings:{PersistenceOptions.ConnectionStringName}, or Prism:Rag:Database:Host with its Name, OwnerUser and PasswordFile." + Environment.NewLine + Environment.NewLine + MigratorArguments.Usage);
    return MigratorExitCodes.NoDatabase;
}

// PostgreSQL, the only provider.
RelationalProvider provider;
try
{
    provider = PersistenceServiceCollectionExtensions.ProviderOf(builder.Configuration);
}
catch (InvalidOperationException exception)
{
    await Console.Error.WriteLineAsync(exception.Message);
    return MigratorExitCodes.Usage;
}

// --wait: change nothing, and wait for the schema a migrator run elsewhere records (a host's init container on Kubernetes).
if (arguments.Wait is { } wait)
{
    var guard = new SchemaVersionGuard(
        SchemaReaders.For(provider, connectionString),
        Microsoft.Extensions.Logging.Abstractions.NullLogger<SchemaVersionGuard>.Instance);
    var reason = await SchemaWait.WaitAsync(guard, wait, SchemaWait.Interval, TimeProvider.System, CancellationToken.None);
    if (reason is not null)
    {
        await Console.Error.WriteLineAsync($"The schema was not ready within {wait.TotalSeconds:0} seconds: {reason}");
        return MigratorExitCodes.Failed;
    }

    Console.WriteLine($"The database is at a schema this release runs against ({RelationalSchema.Current} or a later minor version).");
    return MigratorExitCodes.Success;
}

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ISeed, SearchCollectionsSeed>();
builder.Services.AddSingleton<ISeed>(services => new GatewaySchemaSeed(builder.Configuration, connectionString, services.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton(services => new MigrationRunner(
    connectionString,
    MigrationTargets.For(provider, connectionString),
    services.GetServices<ISeed>(),
    services.GetRequiredService<TimeProvider>(),
    services.GetRequiredService<ILogger<MigrationRunner>>(),
    provider));

using var host = builder.Build();
try
{
    var report = await host.Services.GetRequiredService<MigrationRunner>().RunAsync(arguments.Options, CancellationToken.None);
    foreach (var module in report.Modules)
    {
        var state = arguments.Options.DryRun
            ? $"{module.Pending.Count} pending: {string.Join(", ", module.Pending)}"
            : module.Applied ? $"applied {module.Pending.Count}" : "up to date";
        Console.WriteLine($"{module.Module}: {(module.Pending.Count == 0 && arguments.Options.DryRun ? "up to date" : state)}");
    }

    Console.WriteLine(
        report.RecordedVersion is { } version ? $"Schema version {version} recorded."
        : report.KeptVersion is { } kept ? $"The schema is at {kept}, from a newer release of this major version, which this release runs against; it is kept."
        : "No schema version recorded.");

    // --bootstrap: the first API key of a tenant, written on the last line for prism-rag admin bootstrap to read.
    if (arguments.BootstrapTenant is { } tenant)
    {
        var key = await PrismRag.Access.AccessModule.CreateFirstKeyAsync(connectionString, new PrismRag.SharedKernel.Ids.TenantId(tenant), arguments.BootstrapKeyName, TimeProvider.System, CancellationToken.None);
        if (key.IsFailure)
        {
            await Console.Error.WriteLineAsync($"No key was made: {key.Error.Message}");
            return MigratorExitCodes.Failed;
        }

        Console.WriteLine($"{BootstrapOutput.Prefix}{key.Value.Value}");
    }

    return MigratorExitCodes.Success;
}
catch (Exception exception) when (exception is not OperationCanceledException)
{
    await Console.Error.WriteLineAsync($"The migration failed: {exception.Message}");
    return MigratorExitCodes.Failed;
}
