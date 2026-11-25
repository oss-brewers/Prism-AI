namespace PrismRag.Migrator;

/// <summary>
/// The migrator's own arguments, taken out of the command line before the rest goes to the host as
/// configuration: <c>--dry-run</c>, and <c>--target &lt;module&gt;:&lt;migration&gt;</c>.
/// </summary>
/// <param name="Options">What the run is asked to do.</param>
/// <param name="HostArguments">The arguments left for the host's configuration.</param>
/// <param name="Error">What is wrong with the command line, or null.</param>
internal sealed record MigratorArguments(MigrationRunOptions Options, string[] HostArguments, string? Error)
{
    /// <summary>How the migrator is used.</summary>
    public const string Usage =
        """
        Usage: PrismRag.Migrator [--dry-run] [--target <module>:<migration>] [configuration...]

          --dry-run                      List the pending migrations of every module and change nothing.
          --target <module>:<migration>  Move one module to the given migration, up or down; 0 undoes them all.
                                         For development only: no schema version is recorded afterwards.

        The database is the connection string ConnectionStrings:prismrag, from the environment
        (ConnectionStrings__prismrag) or the command line (--ConnectionStrings:prismrag "<connection string>").
        """;

    /// <summary>Reads the command line.</summary>
    public static MigratorArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var dryRun = false;
        string? module = null;
        string? migration = null;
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

        return new MigratorArguments(new MigrationRunOptions(dryRun, module, migration), [.. rest], Error: null);

        static MigratorArguments Failed(string? message) =>
            new(new MigrationRunOptions(), [], message is null ? Usage : message + Environment.NewLine + Environment.NewLine + Usage);
    }
}

/// <summary>The exit codes of the migrator.</summary>
internal static class MigratorExitCodes
{
    /// <summary>Everything was applied, or the dry run listed it.</summary>
    public const int Success = 0;

    /// <summary>A migration or a seed failed. The log says which.</summary>
    public const int Failed = 1;

    /// <summary>The command line was wrong, or help was asked for.</summary>
    public const int Usage = 2;

    /// <summary>No database is configured.</summary>
    public const int NoDatabase = 3;
}
