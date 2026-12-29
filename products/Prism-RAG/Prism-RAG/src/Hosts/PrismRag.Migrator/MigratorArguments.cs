using System.Globalization;

namespace PrismRag.Migrator;

/// <summary>
/// The migrator's own arguments, taken out of the command line before the rest goes to the host as
/// configuration: <c>--dry-run</c>, <c>--target &lt;module&gt;:&lt;migration&gt;</c>, and <c>--wait &lt;seconds&gt;</c>.
/// </summary>
/// <param name="Options">What the run is asked to do.</param>
/// <param name="HostArguments">The arguments left for the host's configuration.</param>
/// <param name="Error">What is wrong with the command line, or null.</param>
internal sealed record MigratorArguments(MigrationRunOptions Options, string[] HostArguments, string? Error)
{
    /// <summary>How the migrator is used.</summary>
    public const string Usage =
        """
        Usage: PrismRag.Migrator [--dry-run] [--target <module>:<migration>] [--wait <seconds>] [--bootstrap <tenant> [--key-name <name>]] [configuration...]

          --dry-run                      List the pending migrations of every module and change nothing.
          --target <module>:<migration>  Move one module to the given migration, up or down; 0 undoes them all.
                                         For development only: no schema version is recorded afterwards.
          --wait <seconds>               Change nothing: wait up to the given seconds until the database is at a schema
                                         this release runs against, as a migrator run elsewhere records it, then exit.
                                         A host's init container runs it, so that the host starts after the migration.
          --bootstrap <tenant>           After migrating, make the first API key of the tenant, one that administers it,
                                         and write it on the last line (prism-rag admin bootstrap runs this). A tenant
                                         that has a usable key already is refused.
          --key-name <name>              The name of the key --bootstrap makes; "bootstrap" when not given.

        The database is the connection string ConnectionStrings:prismrag, from the environment
        (ConnectionStrings__prismrag) or the command line (--ConnectionStrings:prismrag "<connection string>").
        """;

    /// <summary>With <c>--wait</c>: how long to wait for the schema; null for a run that migrates.</summary>
    public TimeSpan? Wait { get; init; }

    /// <summary>With <c>--bootstrap</c>: the tenant whose first API key is made after the migration.</summary>
    public string? BootstrapTenant { get; init; }

    /// <summary>The name of the key <c>--bootstrap</c> makes.</summary>
    public string BootstrapKeyName { get; init; } = "bootstrap";

    /// <summary>Reads the command line.</summary>
    public static MigratorArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var dryRun = false;
        string? module = null;
        string? migration = null;
        TimeSpan? wait = null;
        string? bootstrap = null;
        string keyName = "bootstrap";
        var rest = new List<string>();

        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--target":
                    if (i + 1 >= args.Count)
                    {
                        return Failed("--target needs <module>:<migration>.");
                    }

                    var value = args[++i];
                    var colon = value.IndexOf(':', StringComparison.Ordinal);
                    if (colon <= 0 || colon == value.Length - 1)
                    {
                        return Failed($"'{value}' is not <module>:<migration>.");
                    }

                    module = value[..colon];
                    migration = value[(colon + 1)..];
                    break;
                case "--wait":
                    if (i + 1 >= args.Count || !int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
                    {
                        return Failed("--wait needs a number of seconds greater than 0.");
                    }

                    wait = TimeSpan.FromSeconds(seconds);
                    break;
                case "--bootstrap":
                    if (i + 1 >= args.Count || !PrismRag.SharedKernel.Ids.TenantId.IsValid(args[i + 1]))
                    {
                        return Failed("--bootstrap needs a tenant: 1 to 64 letters, digits, '.', '_' or '-'.");
                    }

                    bootstrap = args[++i];
                    break;
                case "--key-name":
                    if (i + 1 >= args.Count || string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        return Failed("--key-name needs a name.");
                    }

                    keyName = args[++i];
                    break;
                case "--help" or "-h" or "-?":
                    return Failed(null);
                default:
                    rest.Add(args[i]);
                    break;
            }
        }

        if (dryRun && module is not null)
        {
            return Failed("--dry-run and --target cannot be used together.");
        }

        if (wait is not null && (dryRun || module is not null))
        {
            return Failed("--wait changes nothing, and cannot be used with --dry-run or --target.");
        }

        if (bootstrap is not null && (dryRun || module is not null || wait is not null))
        {
            return Failed("--bootstrap migrates first, and cannot be used with --dry-run, --target or --wait.");
        }

        return new MigratorArguments(new MigrationRunOptions(dryRun, module, migration), [.. rest], Error: null) { Wait = wait, BootstrapTenant = bootstrap, BootstrapKeyName = keyName };

        static MigratorArguments Failed(string? message) =>
            new(new MigrationRunOptions(), [], message is null ? Usage : message + Environment.NewLine + Environment.NewLine + Usage);
    }
}

/// <summary>The exit codes of the migrator.</summary>
internal static class MigratorExitCodes
{
    /// <summary>Everything was applied, or the dry run listed it, or the schema awaited was found.</summary>
    public const int Success = 0;

    /// <summary>A migration or a seed failed, or the schema awaited was not found in time. The log says which.</summary>
    public const int Failed = 1;

    /// <summary>The command line was wrong, or help was asked for.</summary>
    public const int Usage = 2;

    /// <summary>No database is configured.</summary>
    public const int NoDatabase = 3;
}

/// <summary>How the migrator writes the key that <c>--bootstrap</c> made, for <c>prism-rag admin bootstrap</c> to read.</summary>
internal static class BootstrapOutput
{
    /// <summary>What the line of the key starts with; the key follows it.</summary>
    public const string Prefix = "Bootstrap key: ";
}
