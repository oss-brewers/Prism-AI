using System.CommandLine;
using System.Diagnostics;
using Npgsql;

namespace Prism.Studio.Cli;

/// <summary>The operator's commands, which work on the database rather than through the API: <c>migrate --all</c>, by the migrator, and
/// <c>admin plans</c>, which lists the plans live versions run on (L11, section 7.4).</summary>
internal static class AdminCommands
{
    /// <summary>The plan schemas the next release of Studio no longer builds (design 04, section 7: a pack supports the plans of its version and of
    /// the two minor releases before it, and a removal is announced one release ahead). None for this release: every schema written so far is
    /// still built.</summary>
    internal static readonly IReadOnlyList<string> DroppedInNext = [];

    private static readonly string[] MigratorNames = ["Prism.Studio.Migrator.exe", "Prism.Studio.Migrator", "Prism.Studio.Migrator.dll"];

    private static readonly Option<string?> ConnectionOption = new("--connection")
    {
        Description = "The owner's connection string; Prism:Studio:Stores:PostgreSql:OwnerConnectionString from the environment when not given.",
    };

    public static Command Migrate(CliEnvironment environment)
    {
        var all = new Option<bool>("--all") { Description = "Every component's migrations, then Studio's (required)." };
        var insecure = new Option<bool>("--allow-insecure-transport") { Description = "Allow a connection without TLS outside loopback." };
        var appLogin = new Option<string?>("--app-login") { Description = "Create the hosts' login when it is missing and grant it every component's application role." };
        var command = new Command("migrate", "Apply Prism Gateway's, Prism AI Workflow's and Prism-Agents' migrations, then Studio's, to a database, by the migrator.")
        {
            all, ConnectionOption, insecure, appLogin,
        };
        command.SetAction(CommandTree.Run(environment, async (context, ct) =>
        {
            if (!context.Parsed.GetValue(all))
            {
                throw new CliException("migrate applies every component's migrations, then Studio's: give --all.", CliExitCodes.Usage);
            }

            var arguments = new List<string> { "migrate", "--all" };
            if (context.Parsed.GetValue(ConnectionOption) is { } connection)
            {
                arguments.AddRange(["--connection", connection]);
            }

            if (context.Parsed.GetValue(insecure))
            {
                arguments.Add("--allow-insecure-transport");
            }

            if (context.Parsed.GetValue(appLogin) is { } login)
            {
                arguments.AddRange(["--app-login", login]);
            }

            var start = Migrator(environment);
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            start.UseShellExecute = false;
            foreach (var (name, value) in environment.Variables)
            {
                start.Environment[name] = value;
            }

            using var process = Process.Start(start) ?? throw new CliException("The migrator could not be started.");
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var error = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            var lines = (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if ((await error).Trim() is { Length: > 0 } message)
            {
                context.Output.Message(message);
            }

            context.Output.Result(new { exitCode = process.ExitCode, output = lines }, lines);
            return process.ExitCode == 0 ? CliExitCodes.Success : CliExitCodes.Failed;
        }));
        return command;
    }

    public static Command Admin(CliEnvironment environment)
    {
        var admin = new Command("admin", "The deployment's operator's commands.");
        var unsupported = new Option<bool>("--unsupported-in-next") { Description = "Only the live versions whose plan the next release no longer builds; the exit code is 4 when there is one." };
        var drops = new Option<string[]>("--drops") { Description = "A plan schema the next release drops, such as prism.studio/flow/1; the schemas this release knows of when none is given." };
        var plans = new Command("plans", "List the live versions of every workspace with the plan schema each runs on, so that those the next release drops are republished in time.")
        {
            ConnectionOption, unsupported, drops,
        };
        plans.SetAction(CommandTree.Run(environment, async (context, ct) =>
        {
            var connection = context.Parsed.GetValue(ConnectionOption)
                ?? environment.Variable("Prism__Studio__Stores__PostgreSql__OwnerConnectionString")
                ?? throw new CliException("Give the owner's connection string with --connection.", CliExitCodes.Usage);
            var dropped = context.Parsed.GetValue(drops) is { Length: > 0 } given ? given : [.. DroppedInNext];
            var rows = await LiveVersionsAsync(connection, ct);
            var listed = context.Parsed.GetValue(unsupported) ? rows.Where(r => dropped.Contains(r.Schema, StringComparer.Ordinal)).ToList() : rows;
            context.Output.Result(new { droppedInNext = dropped, versions = listed },
                [.. listed.Count == 0
                    ? [context.Parsed.GetValue(unsupported) ? "No live version runs on a plan the next release drops." : "No app has a live version."]
                    : listed.Select(r => $"{r.Workspace}/{r.App}: {r.Solution}/{r.Design} version {r.Version}, {r.Kind} {r.Name}@{r.ArtefactVersion}, {r.Schema}")]);
            return context.Parsed.GetValue(unsupported) && listed.Count > 0 ? CliExitCodes.Rejected : CliExitCodes.Success;
        }));
        admin.Add(plans);
        return admin;
    }

    /// <summary>A live version: the app that runs it, its design and version, and the plans it was published as.</summary>
    internal sealed record LiveVersion(string Workspace, string App, string Solution, string Design, int Version, string Kind, string Name, string ArtefactVersion, string Schema);

    private static async Task<List<LiveVersion>> LiveVersionsAsync(string connection, CancellationToken ct)
    {
        await using var source = NpgsqlDataSource.Create(connection);
        await using var open = await source.OpenConnectionAsync(ct);
        await using var tx = await open.BeginTransactionAsync(ct);
        // Every workspace's rows: the system scope of the owner's own connection, as the migrator's.
        await using (var scope = new NpgsqlCommand("SELECT set_config('prism.system_scope', 'on', true)", open, tx))
        {
            await scope.ExecuteNonQueryAsync(ct);
        }

        await using var read = new NpgsqlCommand("""
            SELECT a.workspace_id, a.slug, s.slug, d.slug, v.number, p.kind, p.name, p.version, p.schema
              FROM prism_studio.apps a
              JOIN prism_studio.designs d ON d.id = a.design_id
              JOIN prism_studio.solutions s ON s.id = d.solution_id
              JOIN prism_studio.design_versions v ON v.design_id = a.design_id AND v.number = a.live_version
              JOIN prism_studio.published_artefacts p ON p.design_version_id = v.id
             WHERE a.live_version IS NOT NULL
             ORDER BY a.workspace_id, a.slug, p.kind, p.name
            """, open, tx);
        await using var reader = await read.ExecuteReaderAsync(ct);
        var rows = new List<LiveVersion>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new LiveVersion(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt32(4), reader.GetString(5), reader.GetString(6),
                reader.GetString(7), reader.GetString(8)));
        }

        return rows;
    }

    // The migrator beside this tool, or where PRISM_STUDIO_MIGRATOR says: its executable, or its assembly run by dotnet.
    private static ProcessStartInfo Migrator(CliEnvironment environment)
    {
        var named = environment.Variable(CliEnvironment.MigratorVariable);
        var candidates = named is not null
            ? [named]
            : MigratorNames.Select(n => Path.Combine(environment.ExecutableDirectory, n));
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                if (candidate.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    var start = new ProcessStartInfo("dotnet");
                    start.ArgumentList.Add(candidate);
                    return start;
                }

                return new ProcessStartInfo(candidate);
            }
        }

        throw new CliException($"The migrator was not found beside the command line ({environment.ExecutableDirectory}): set {CliEnvironment.MigratorVariable} to its executable.", CliExitCodes.Usage);
    }
}
