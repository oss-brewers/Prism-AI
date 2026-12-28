using System.CommandLine;
using System.Diagnostics;

namespace PrismRag.Cli;

/// <summary>
/// <c>admin migrate</c>, <c>admin bootstrap</c>, <c>admin status</c>, <c>admin config explain</c>, <c>admin compose init</c>,
/// <c>admin models</c>, <c>admin search</c>, <c>admin storage</c>, and the platform administrator's commands of
/// <see cref="PlatformCommands"/>.
/// </summary>
internal static class AdminCommands
{
    public static Command Build(CliEnvironment environment)
    {
        var admin = new Command("admin", "Administer a deployment: migrate its database, see its state, explain its configuration, install its layout models, maintain its search store and its blob store, and manage its settings, plugins, failed jobs and secret keys.");
        admin.Add(Migrate(environment));
        admin.Add(Bootstrap(environment));
        admin.Add(Status(environment));
        var config = new Command("config", "The configuration a host on this machine reads.");
        config.Add(Explain(environment));
        admin.Add(config);
        var compose = new Command("compose", "The Docker Compose deployment of this machine.");
        compose.Add(ComposeInit(environment));
        admin.Add(compose);
        admin.Add(ModelPackCommands.Build(environment));
        admin.Add(SearchCommands.Build(environment));
        admin.Add(StorageCommands.Build(environment));
        foreach (var command in PlatformCommands.Build(environment))
        {
            admin.Add(command);
        }

        return admin;
    }

    /// <summary>The secrets of a Compose deployment (implementation document 13, section 1), with how each is made.</summary>
    public static IReadOnlyList<(string Name, Func<string> Make)> ComposeSecrets { get; } =
    [
        ("postgres_password", () => Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24))),
        ("key_encryption_key", () => Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))),

        // The S3-compatible object store's secret key, which the s3 profile's server and the hosts share (WP-8.11).
        ("s3_secret_key", () => Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24))),
    ];

    private static Command ComposeInit(CliEnvironment environment)
    {
        var folder = new Argument<string>("folder") { Description = "The deploy/compose folder.", DefaultValueFactory = _ => Path.Combine("deploy", "compose") };
        var command = new Command(
            "init",
            "Create the secret files of a Compose deployment with random values, and each profile's .env (and objectstore.env) from its example. A file that exists is kept: the key-encryption key in particular, without which the stored secrets cannot be read.")
        {
            folder,
        };
        command.SetAction(CommandTree.Run(environment, async (context, _) =>
        {
            var root = Path.GetFullPath(context.Parsed.GetValue(folder)!, context.Environment.WorkingDirectory);
            if (!Directory.Exists(root))
            {
                throw new CliException($"There is no folder {root}. Run the command from the root of the source, or name the deploy/compose folder.", CliExitCodes.Usage);
            }

            var (created, kept) = InitialiseCompose(root);
            context.Output.Result(
                new { created, kept },
                string.Join(Environment.NewLine, created.Select(path => $"Created {path}").Concat(kept.Select(path => $"Kept {path}"))));
            await Task.CompletedTask;
            return CliExitCodes.Success;
        }));
        return command;
    }

    /// <summary>
    /// Creates what <c>admin compose init</c> creates under a deploy/compose folder, keeping what exists, and answers the
    /// files created and kept. On Linux and macOS the secrets folder is its owner's alone; its files stay readable to the
    /// containers' users, which Compose gives them to as they are.
    /// </summary>
    public static (IReadOnlyList<string> Created, IReadOnlyList<string> Kept) InitialiseCompose(string root)
    {
        var created = new List<string>();
        var kept = new List<string>();
        var secrets = Directory.CreateDirectory(Path.Combine(root, "secrets"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(secrets.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        foreach (var (name, make) in ComposeSecrets)
        {
            var path = Path.Combine(secrets.FullName, name);
            if (File.Exists(path))
            {
                kept.Add(path);
                continue;
            }

            File.WriteAllText(path, make());
            created.Add(path);
        }

        // Each profile's .env, and the settings of a service of its own such as the object store's objectstore.env.
        foreach (var example in Directory.GetFiles(root, "*.env.example", SearchOption.AllDirectories))
        {
            var settings = example[..^".example".Length];
            if (File.Exists(settings))
            {
                kept.Add(settings);
                continue;
            }

            File.Copy(example, settings);
            created.Add(settings);
        }

        return (created, kept);
    }

    private static Command Migrate(CliEnvironment environment)
    {
        var dryRun = new Option<bool>("--dry-run") { Description = "List the pending migrations of each module without applying them." };
        var connection = new Option<string?>("--connection-string") { Description = "The database; the migrator's own configuration when not given." };
        var migrator = new Option<string?>("--migrator") { Description = "The migrator executable; PRISM_RAG_MIGRATOR, or the one beside this tool, when not given." };
        var command = new Command("migrate", "Migrate the database of a deployment on this machine with its migrator, then report each module.") { dryRun, connection, migrator };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var executable = FindMigrator(context.Parsed.GetValue(migrator) ?? context.Environment.Variable(CliEnvironment.MigratorVariable), context.Environment.ExecutableDirectory);
            var start = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            if (context.Parsed.GetValue(dryRun))
            {
                start.ArgumentList.Add("--dry-run");
            }

            if (context.Parsed.GetValue(connection) is { Length: > 0 } database)
            {
                start.Environment["ConnectionStrings__prismrag"] = database;
            }

            using var process = Process.Start(start) ?? throw new CliException($"The migrator {executable} did not start.");
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            await context.Environment.Out.WriteAsync(await output, cancellationToken);
            await context.Environment.Error.WriteAsync(await error, cancellationToken);
            return process.ExitCode;
        }));
        return command;
    }

    /// <summary>The line on which the migrator writes the key <c>--bootstrap</c> made.</summary>
    public const string BootstrapKeyLine = "Bootstrap key: ";

    // admin bootstrap (L09, section 2): the first API key of a tenant, made against the database by the migrator, which
    // migrates first. The key is shown once: in the output of this command, and nowhere else.
    private static Command Bootstrap(CliEnvironment environment)
    {
        var tenant = new Option<string>("--tenant") { Description = "The tenant whose first key is made.", Required = true };
        var name = new Option<string>("--name") { Description = "The key's name.", DefaultValueFactory = _ => "bootstrap" };
        var connection = new Option<string?>("--connection-string") { Description = "The database; the migrator's own configuration when not given." };
        var migrator = new Option<string?>("--migrator") { Description = "The migrator executable; PRISM_RAG_MIGRATOR, or the one beside this tool, when not given." };
        var command = new Command("bootstrap", "Make the first API key of a tenant against the database, one that administers the tenant (rag.admin.manage), after migrating it. The key is shown once; make every other key with it over the API.") { tenant, name, connection, migrator };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var executable = FindMigrator(context.Parsed.GetValue(migrator) ?? context.Environment.Variable(CliEnvironment.MigratorVariable), context.Environment.ExecutableDirectory);
            var start = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            start.ArgumentList.Add("--bootstrap");
            start.ArgumentList.Add(context.Parsed.GetValue(tenant)!);
            start.ArgumentList.Add("--key-name");
            start.ArgumentList.Add(context.Parsed.GetValue(name)!);
            if (context.Parsed.GetValue(connection) is { Length: > 0 } database)
            {
                start.Environment["ConnectionStrings__prismrag"] = database;
            }

            using var process = Process.Start(start) ?? throw new CliException($"The migrator {executable} did not start.");
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            await context.Environment.Error.WriteAsync(await error, cancellationToken);
            var key = ReadBootstrapKey(await output);
            if (process.ExitCode != 0 || key is null)
            {
                return process.ExitCode != 0 ? process.ExitCode : CliExitCodes.Failed;
            }

            context.Output.Result(new { tenant = context.Parsed.GetValue(tenant), value = key }, $"The first key of {context.Parsed.GetValue(tenant)}, shown this once:{Environment.NewLine}{key}");
            return CliExitCodes.Success;
        }));
        return command;
    }

    /// <summary>The key on the migrator's bootstrap line, or null when there is none.</summary>
    public static string? ReadBootstrapKey(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return output.Split('\n').Select(line => line.TrimEnd('\r')).LastOrDefault(line => line.StartsWith(BootstrapKeyLine, StringComparison.Ordinal)) is { } line
            ? line[BootstrapKeyLine.Length..].Trim()
            : null;
    }

    /// <summary>The migrator to run: the one named, or the one published beside this tool.</summary>
    public static string FindMigrator(string? named, string besideDirectory)
    {
        if (named is { Length: > 0 })
        {
            return File.Exists(named) ? named : throw new CliException($"There is no migrator at {named}.");
        }

        foreach (var name in new[] { "PrismRag.Migrator", "PrismRag.Migrator.exe" })
        {
            var path = Path.Combine(besideDirectory, name);
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new CliException($"No migrator was found beside this tool in {besideDirectory}. Name it with --migrator or {CliEnvironment.MigratorVariable}, or run the migrator container of the deployment.");
    }

    private static Command Status(CliEnvironment environment)
    {
        var command = new Command("status", "Show the deployment's version, environment, host roles and plugins; for a platform administrator also the health of its dependencies, its hosts and its queues.");
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.FindProfile() is { Server: not null } known
                ? known
                : throw new CliException($"There is no profile '{context.ProfileName}'. Sign in first: prism-rag auth login --server https://your-deployment{context.ProfileArgument}", CliExitCodes.NotSignedIn);
            using var api = new DatasetCommands.Api(context.Connect(profile));
            var info = await api.Client.V1.System.Info.GetAsync(cancellationToken: cancellationToken);

            // The system status is the platform administrators'; anyone else sees what the system information tells.
            System.Text.Json.JsonElement? system = null;
            if (profile.SignedIn)
            {
                try
                {
                    system = await api.SendAsync(HttpMethod.Get, "api/v1/admin/status", cancellationToken: cancellationToken);
                }
                catch (CliException failure) when (failure.ExitCode is CliExitCodes.Failed or CliExitCodes.NotSignedIn)
                {
                    context.Output.Message("The health of the dependencies, hosts and queues is shown to platform administrators only.");
                }
            }

            if (context.Output.Format == OutputFormat.Json)
            {
                context.Output.Result(new { info?.Product, info?.Version, info?.Environment, roles = info?.Roles ?? [], plugins = (info?.Plugins ?? []).Select(plugin => new { plugin.Id, plugin.Version, plugin.Status, plugin.Health }), status = system }, string.Empty);
                return CliExitCodes.Success;
            }

            context.Output.Result(new { }, $"{info?.Product} {info?.Version} ({info?.Environment}) at {profile.Server}; host roles: {string.Join(", ", info?.Roles ?? [])}");
            if (system is { } status)
            {
                context.Output.Result(new { }, $"State: {DatasetCommands.Text(status, "state")}");
                context.Output.Rows(
                    [.. DatasetCommands.Items(status.GetProperty("dependencies"))],
                    ("Dependency", row => DatasetCommands.Text(row, "name")),
                    ("Provider", row => DatasetCommands.Text(row, "provider")),
                    ("State", row => DatasetCommands.Text(row, "state")),
                    ("Description", row => DatasetCommands.Text(row, "description")));
                context.Output.Rows(
                    [.. DatasetCommands.Items(status.GetProperty("hosts"))],
                    ("Host", row => DatasetCommands.Text(row, "hostId")),
                    ("Kind", row => DatasetCommands.Text(row, "kind")),
                    ("Version", row => DatasetCommands.Text(row, "version")),
                    ("State", row => DatasetCommands.Text(row, "state")),
                    ("Last seen", row => DatasetCommands.Text(row, "lastSeenAt")));
                context.Output.Rows(
                    [.. DatasetCommands.Items(status.GetProperty("queues"))],
                    ("Queue", row => DatasetCommands.Text(row, "queue")),
                    ("Ready", row => DatasetCommands.Number(row, "ready")),
                    ("Leased", row => DatasetCommands.Number(row, "leased")),
                    ("Delayed", row => DatasetCommands.Number(row, "delayed")),
                    ("Dead", row => DatasetCommands.Number(row, "deadLettered")));
            }

            context.Output.Rows(
                info?.Plugins ?? [],
                ("Plugin", plugin => plugin.Id),
                ("Version", plugin => plugin.Version),
                ("Status", plugin => plugin.Status),
                ("Health", plugin => plugin.Health));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Explain(CliEnvironment environment)
    {
        var directory = new Option<string?>("--directory") { Description = "The folder the host runs in, with its appsettings files; the current folder when not given." };
        var environmentName = new Option<string?>("--environment") { Description = "The host's environment, such as Production; DOTNET_ENVIRONMENT or ASPNETCORE_ENVIRONMENT when not given." };
        var command = new Command("explain", "Show each setting a host started here would read, masked when secret, and where it comes from.") { directory, environmentName };
        command.SetAction(CommandTree.Run(environment, (context, _) =>
        {
            var folder = context.Parsed.GetValue(directory) ?? context.Environment.WorkingDirectory;
            if (!Directory.Exists(folder))
            {
                throw new CliException($"There is no folder {folder}.", CliExitCodes.Usage);
            }

            var settings = ConfigurationExplainer.Explain(folder, context.Parsed.GetValue(environmentName), context.Environment.Variables);
            context.Output.Rows(settings, ("Key", setting => setting.Key), ("Value", setting => setting.Value), ("Source", setting => setting.Source));
            return Task.FromResult(CliExitCodes.Success);
        }));
        return command;
    }
}
