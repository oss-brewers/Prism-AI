using System.CommandLine;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using static PrismRag.Cli.DatasetCommands;

namespace PrismRag.Cli;

/// <summary>
/// The platform administrator's commands of WP-9.4 under <c>admin</c>:
/// <c>settings</c>, <c>plugins</c>, <c>jobs</c>, <c>secrets rotate</c> and <c>diagnostics</c> (design document 07,
/// section 11), each over the administration routes of the API.
/// </summary>
internal static class PlatformCommands
{
    private static readonly JsonSerializerOptions _indented = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static IEnumerable<Command> Build(CliEnvironment environment)
    {
        yield return Settings(environment);
        yield return Plugins(environment);
        yield return Jobs(environment);
        yield return Secrets(environment);
        yield return Diagnostics(environment);
    }

    private static Option<bool> Yes(string verb) => new("--yes", "-y") { Description = $"{verb} without asking; needed when no one is at the terminal." };

    // Asks a person to confirm an action that cannot be undone, or refuses without --yes when no one is there.
    private static bool Confirm(CommandContext context, bool yes, string question)
    {
        if (yes)
        {
            return true;
        }

        if (!context.Environment.Interactive)
        {
            throw new CliException("Pass --yes to go ahead without a prompt.", CliExitCodes.Usage);
        }

        if (context.Output.Confirm(question))
        {
            return true;
        }

        context.Output.Message("Nothing was changed.");
        return false;
    }

    private static Command Settings(CliEnvironment environment)
    {
        var settings = new Command("settings", "The runtime settings of the deployment, which apply on every host without a restart.");
        var list = new Command("list", "List every runtime setting with its value and default.");
        list.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var all = await api.SendAsync(HttpMethod.Get, "api/v1/admin/settings", cancellationToken: cancellationToken);
            context.Output.Rows(
                [.. Items(all)],
                ("Name", row => Text(row, "name")),
                ("Value", row => Text(row, "value") ?? $"{Text(row, "default")} (default)"),
                ("Scope", row => Text(row, "scope")),
                ("Description", row => Text(row, "description")));
            return CliExitCodes.Success;
        }));
        settings.Add(list);

        var name = new Argument<string>("name") { Description = "The setting's name, as settings list shows it." };
        var get = new Command("get", "Show one runtime setting.") { name };
        get.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var wanted = context.Parsed.GetValue(name)!;
            var all = await api.SendAsync(HttpMethod.Get, "api/v1/admin/settings", cancellationToken: cancellationToken);
            var found = Items(all).FirstOrDefault(item => string.Equals(Text(item, "name"), wanted, StringComparison.OrdinalIgnoreCase));
            if (found.ValueKind != JsonValueKind.Object)
            {
                throw new CliException($"There is no setting '{wanted}'; see prism-rag admin settings list.");
            }

            context.Output.Result(found, $"{Text(found, "name")} = {Text(found, "value") ?? $"{Text(found, "default")} (default)"}{Environment.NewLine}  {Text(found, "description")}");
            return CliExitCodes.Success;
        }));
        settings.Add(get);

        var setName = new Argument<string>("name") { Description = "The setting's name." };
        var value = new Argument<string>("value") { Description = "The value: a number, true or false, or text." };
        var set = new Command("set", "Change a runtime setting; every host applies it within seconds.") { setName, value };
        set.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var setting = context.Parsed.GetValue(setName)!;
            var answer = await api.SendAsync(HttpMethod.Put, $"api/v1/admin/settings/{Uri.EscapeDataString(setting)}", new { value = Value(context.Parsed.GetValue(value)!) }, cancellationToken: cancellationToken);
            context.Output.Result(answer.ValueKind == JsonValueKind.Undefined ? new { name = setting, value = context.Parsed.GetValue(value) } : answer, $"Set {setting} to {context.Parsed.GetValue(value)}.");
            return CliExitCodes.Success;
        }));
        settings.Add(set);

        var resetName = new Argument<string>("name") { Description = "The setting's name." };
        var reset = new Command("reset", "Reset a runtime setting to its default.") { resetName };
        reset.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var setting = context.Parsed.GetValue(resetName)!;
            await api.SendAsync(HttpMethod.Delete, $"api/v1/admin/settings/{Uri.EscapeDataString(setting)}", cancellationToken: cancellationToken);
            context.Output.Result(new { name = setting, reset = true }, $"Reset {setting} to its default.");
            return CliExitCodes.Success;
        }));
        settings.Add(reset);
        return settings;
    }

    /// <summary>A setting's value from the command line: a number or a Boolean as itself, anything else as text.</summary>
    internal static object Value(string text)
    {
        if (bool.TryParse(text, out var flag))
        {
            return flag;
        }

        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole))
        {
            return whole;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : text;
    }

    private static Command Plugins(CliEnvironment environment)
    {
        var plugins = new Command("plugins", "The plugins of the deployment.");
        var list = new Command("list", "List the plugins of the hosts with their version, health and the state of their settings.");
        list.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var all = await api.SendAsync(HttpMethod.Get, "api/v1/admin/plugins", cancellationToken: cancellationToken);
            context.Output.Rows(
                [.. Items(all)],
                ("Plugin", row => Text(row, "id")),
                ("Version", row => Text(row, "version")),
                ("Kind", row => Text(row, "kind")),
                ("Status", row => Text(row, "status")),
                ("Health", row => Text(row, "health")),
                ("Settings", row => Text(row, "configuration")));
            return CliExitCodes.Success;
        }));
        plugins.Add(list);
        return plugins;
    }

    private static Command Jobs(CliEnvironment environment)
    {
        var jobs = new Command("jobs", "The jobs the queue gave up on: list them with their errors, put one back on its queue, or discard it.");
        var queue = new Option<string?>("--queue") { Description = "Only the dead letters of this queue, such as ingestion." };
        var list = new Command("list", "List the dead letters, newest first, with their errors.") { queue };
        list.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var filter = context.Parsed.GetValue(queue) is { } named ? $"&queue={Uri.EscapeDataString(named)}" : string.Empty;
            var page = await api.SendAsync(HttpMethod.Get, $"api/v1/admin/jobs/dead-letters?limit=200{filter}", cancellationToken: cancellationToken);
            if (page.TryGetProperty("supported", out var supported) && supported.ValueKind == JsonValueKind.False)
            {
                context.Output.Message("The deployment's queue keeps no dead letters an operator can reach.");
            }

            context.Output.Rows(
                [.. Items(page)],
                ("Id", row => Text(row, "id")),
                ("Queue", row => Text(row, "queue")),
                ("Job", row => Text(row, "jobType")),
                ("Attempts", row => Number(row, "attempts")),
                ("Dead at", row => Text(row, "deadAt")),
                ("Error", row => Text(row, "error")));
            return CliExitCodes.Success;
        }));
        jobs.Add(list);

        var redriven = new Argument<string>("id") { Description = "The dead letter's id, as jobs list shows it." };
        var redrive = new Command("redrive", "Put a job the queue gave up on back on its queue.") { redriven };
        redrive.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = context.Parsed.GetValue(redriven)!;
            await api.SendAsync(HttpMethod.Post, $"api/v1/admin/jobs/dead-letters/{Uri.EscapeDataString(id)}/redrive", cancellationToken: cancellationToken);
            context.Output.Result(new { id, redriven = true }, $"Put {id} back on its queue.");
            return CliExitCodes.Success;
        }));
        jobs.Add(redrive);

        var discarded = new Argument<string>("id") { Description = "The dead letter's id, as jobs list shows it." };
        var yes = Yes("Discard");
        var discard = new Command("discard", "Remove a job the queue gave up on for good.") { discarded, yes };
        discard.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var id = context.Parsed.GetValue(discarded)!;
            if (!Confirm(context, context.Parsed.GetValue(yes), $"Discard the job {id} for good?"))
            {
                return CliExitCodes.Success;
            }

            using var api = Api.Connect(context);
            await api.SendAsync(HttpMethod.Delete, $"api/v1/admin/jobs/dead-letters/{Uri.EscapeDataString(id)}", cancellationToken: cancellationToken);
            context.Output.Result(new { id, discarded = true }, $"Discarded {id}.");
            return CliExitCodes.Success;
        }));
        jobs.Add(discard);
        return jobs;
    }

    private static Command Secrets(CliEnvironment environment)
    {
        var secrets = new Command("secrets", "The secret store of the deployment.");
        var yes = Yes("Rotate");
        var rotate = new Command("rotate", "Rotate the keys of the secret store: a new key at once, and every stored secret encrypted again with it. Back up the key ring afterwards.") { yes };
        rotate.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            if (!Confirm(context, context.Parsed.GetValue(yes), "Rotate the keys of the secret store now?"))
            {
                return CliExitCodes.Success;
            }

            using var api = Api.Connect(context);
            await api.SendAsync(HttpMethod.Post, "api/v1/admin/secrets/rotate", cancellationToken: cancellationToken);
            context.Output.Result(new { rotated = true }, "Rotated the keys of the secret store; every stored secret is encrypted with the new key. Back up the key ring.");
            return CliExitCodes.Success;
        }));
        secrets.Add(rotate);
        return secrets;
    }

    private static Command Diagnostics(CliEnvironment environment)
    {
        var output = new Option<FileInfo?>("--out") { Description = "The archive to write; prismrag-diagnostics-<time>.zip in the current folder when not given." };
        var directory = new Option<string?>("--directory") { Description = "A folder of a host's appsettings files to add the configuration it reads, masked; none when not given." };
        var command = new Command("diagnostics", "Write a diagnostics bundle for support: the deployment's version, status, plugins and runtime settings, the dead letters as its recent errors, and a host's configuration with its secrets masked.") { output, directory };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.FindProfile() is { Server: not null } known
                ? known
                : throw new CliException($"There is no profile '{context.ProfileName}'. Sign in first: prism-rag auth login --server https://your-deployment{context.ProfileArgument}", CliExitCodes.NotSignedIn);
            using var api = new Api(context.Connect(profile));
            var parts = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["cli.json"] = new { version = typeof(PlatformCommands).Assembly.GetName().Version?.ToString(), os = Environment.OSVersion.VersionString, runtime = Environment.Version.ToString(), server = profile.Server },
            };
            foreach (var (file, path) in new[]
            {
                ("info.json", "api/v1/system/info"),
                ("status.json", "api/v1/admin/status"),
                ("plugins.json", "api/v1/admin/plugins"),
                ("settings.json", "api/v1/admin/settings"),
                ("dead-letters.json", "api/v1/admin/jobs/dead-letters?limit=200"),
            })
            {
                try
                {
                    parts[file] = await api.SendAsync(HttpMethod.Get, path, cancellationToken: cancellationToken);
                }
                catch (CliException failure)
                {
                    // A part the credential may not read, or a deployment that does not answer it: the bundle says why.
                    parts[file] = new { error = failure.Message };
                }
            }

            if (context.Parsed.GetValue(directory) is { } folder)
            {
                parts["configuration.json"] = Directory.Exists(folder)
                    ? ConfigurationExplainer.Explain(folder, null, context.Environment.Variables)
                    : new { error = $"There is no folder {folder}." };
            }

            var target = context.Parsed.GetValue(output)
                ?? new FileInfo(Path.Combine(context.Environment.WorkingDirectory, $"prismrag-diagnostics-{TimeProvider.System.GetUtcNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.zip"));
            var archive = target.Create();
            await using (archive)
            {
                using var zip = new ZipArchive(archive, ZipArchiveMode.Create);
                foreach (var (file, content) in parts)
                {
                    var entry = zip.CreateEntry(file, CompressionLevel.Optimal);
                    var stream = await entry.OpenAsync(cancellationToken);
                    await using (stream)
                    {
                        await JsonSerializer.SerializeAsync(stream, content, _indented, cancellationToken);
                    }
                }
            }

            context.Output.Result(new { path = target.FullName, files = parts.Keys }, $"Wrote the diagnostics bundle {target.FullName} ({parts.Count} files). It holds no secret: the settings and configuration are masked.");
            return CliExitCodes.Success;
        }));
        return command;
    }
}
