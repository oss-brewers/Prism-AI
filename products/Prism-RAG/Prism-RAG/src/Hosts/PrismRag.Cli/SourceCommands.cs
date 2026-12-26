using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PrismRag.Cli;

/// <summary>
/// <c>source list|add|test|remove</c> and <c>source link add|sync|logs</c> (WP-8.5): the workspace's data sources, their
/// links to datasets, a sync, resume, rebuild or prune asked for, and the sync log. Managing them needs an owner or admin.
/// </summary>
internal static class SourceCommands
{
    public static Command Build(CliEnvironment environment)
    {
        var source = new Command("source", "Manage the workspace's data sources: the connections that keep datasets up to date from other systems.");
        source.Add(List(environment));
        source.Add(Add(environment));
        source.Add(Test(environment));
        source.Add(Remove(environment));
        var link = new Command("link", "Link data sources to datasets, sync them and read their logs.");
        link.Add(LinkAdd(environment));
        link.Add(LinkSync(environment));
        link.Add(LinkLogs(environment));
        source.Add(link);
        return source;
    }

    private static string? Text(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var found) && found.ValueKind is not JsonValueKind.Null ? found.ToString() : null;

    private static string? When(JsonElement value, string name) =>
        Text(value, name) is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : null;

    // Settings given as name=value: a value that is JSON (a number, true, an object) is kept as JSON, any other as text.
    private static JsonObject Settings(IEnumerable<string> pairs, FileInfo? file)
    {
        var settings = file is null ? [] : JsonNode.Parse(File.ReadAllText(file.FullName)) as JsonObject ?? throw new CliException("The settings file holds no JSON object.", CliExitCodes.Usage);
        foreach (var pair in pairs)
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                throw new CliException($"Write a setting as name=value, not {pair}.", CliExitCodes.Usage);
            }

            var value = pair[(equals + 1)..];
            JsonNode? node;
            try
            {
                node = value.Length > 0 && (value[0] is '{' or '[' or '"' || char.IsDigit(value[0]) || value is "true" or "false") ? JsonNode.Parse(value) : JsonValue.Create(value);
            }
            catch (JsonException)
            {
                node = JsonValue.Create(value);
            }

            settings[pair[..equals]] = node;
        }

        return settings;
    }

    private static Command List(CliEnvironment environment)
    {
        var command = new Command("list", "List the workspace's data sources.");
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = DatasetCommands.Api.Connect(context);
            var sources = await api.SendAsync(HttpMethod.Get, "api/v1/data-sources", cancellationToken: cancellationToken);
            context.Output.Rows(
                [.. sources.EnumerateArray()],
                ("Id", row => Text(row, "id")),
                ("Name", row => Text(row, "name")),
                ("Connector", row => Text(row, "connectorId")),
                ("Status", row => Text(row, "status")),
                ("Sign-in", row => Text(row, "authMethod") ?? "none"),
                ("Account", row => Text(row, "account")));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Add(CliEnvironment environment)
    {
        var connector = new Argument<string>("connector") { Description = "The connector's id, as the catalogue (GET /connectors) gives it: s3, sitemap, sharepoint, github…" };
        var name = new Option<string>("--name") { Description = "The data source's name.", Required = true };
        var setting = new Option<string[]>("--setting") { Description = "A setting of the connector as name=value; repeat for more. A JSON value is kept as JSON.", AllowMultipleArgumentsPerToken = true };
        var settingsFile = new Option<FileInfo?>("--settings-file") { Description = "A JSON file of the settings; --setting values are laid over it." };
        var keyStdin = new Option<bool>("--api-key-stdin") { Description = "Read a key or token from standard input." };
        var user = new Option<string?>("--username") { Description = "A user name; its password is read from standard input." };
        var keyFile = new Option<FileInfo?>("--key-file") { Description = "A service account's or app's key file (JSON)." };
        var command = new Command("add", "Add a data source. A key or password is read from standard input, never from the command line.") { connector, name, setting, settingsFile, keyStdin, user, keyFile };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            object? credential = null;
            if (context.Parsed.GetValue(keyStdin))
            {
                credential = new { method = "api_key", secret = context.ReadSecret(true, "Key or token", "key", "--api-key-stdin") };
            }
            else if (context.Parsed.GetValue(user) is { } username)
            {
                credential = new { method = "basic", username, password = context.ReadSecret(true, "Password", "password", "--username") };
            }
            else if (context.Parsed.GetValue(keyFile) is { } file)
            {
                credential = new { method = "service_account", secret = await File.ReadAllTextAsync(file.FullName, cancellationToken) };
            }

            var settings = Settings(context.Parsed.GetValue(setting) ?? [], context.Parsed.GetValue(settingsFile));
            using var api = DatasetCommands.Api.Connect(context);
            var created = await api.SendAsync(HttpMethod.Post, "api/v1/data-sources", new { name = context.Parsed.GetValue(name), connectorId = context.Parsed.GetValue(connector), settings, credential }, cancellationToken: cancellationToken);
            var id = Text(created, "id");
            context.Output.Result(created, $"Added the data source {Text(created, "name")} ({id}). Test it: prism-rag source test {id}"
                + (Text(created, "authMethod") is null && credential is null ? $"{Environment.NewLine}A source that signs in with OAuth is signed in from its page in the web client." : string.Empty));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Test(CliEnvironment environment)
    {
        var id = new Argument<Guid>("id") { Description = "The data source's id, as source list shows it." };
        var command = new Command("test", "Test a data source: its settings, its sign-in and that the source answers, within seven seconds.") { id };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = DatasetCommands.Api.Connect(context);
            var result = await api.SendAsync(HttpMethod.Post, $"api/v1/data-sources/{context.Parsed.GetValue(id)}:test", cancellationToken: cancellationToken);
            var valid = result.GetProperty("valid").GetBoolean();
            var problems = result.GetProperty("problems").EnumerateArray().Select(problem => problem.GetString()).ToList();
            context.Output.Result(result, valid ? "The source answered." : $"The test failed:{Environment.NewLine}{string.Join(Environment.NewLine, problems.Select(problem => $"- {problem}"))}");
            return valid ? CliExitCodes.Success : CliExitCodes.Failed;
        }));
        return command;
    }

    private static Command Remove(CliEnvironment environment)
    {
        var id = new Argument<Guid>("id") { Description = "The data source's id." };
        var yes = new Option<bool>("--yes", "-y") { Description = "Remove without asking; needed when no one is at the terminal." };
        var command = new Command("remove", "Remove a data source with its links and logs; the documents it brought in stay in their datasets.") { id, yes };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var sourceId = context.Parsed.GetValue(id);
            if (!context.Parsed.GetValue(yes))
            {
                if (!context.Environment.Interactive)
                {
                    throw new CliException("Pass --yes to remove the data source without a prompt.", CliExitCodes.Usage);
                }

                if (!context.Output.Confirm($"Remove the data source {sourceId} with its links and logs?"))
                {
                    context.Output.Message("Nothing was removed.");
                    return CliExitCodes.Success;
                }
            }

            using var api = DatasetCommands.Api.Connect(context);
            await api.SendAsync(HttpMethod.Delete, $"api/v1/data-sources/{sourceId}", cancellationToken: cancellationToken);
            context.Output.Result(new { id = sourceId, removed = true }, $"Removed the data source {sourceId}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command LinkAdd(CliEnvironment environment)
    {
        var source = new Argument<Guid>("source") { Description = "The data source's id." };
        var dataset = new Option<string>("--dataset") { Description = "The dataset's id or name.", Required = true };
        var schedule = new Option<string?>("--schedule") { Description = "How often it syncs: 30m, 2h, 1d, or a cron expression such as \"0 6 * * 1-5\"; every 30 minutes when not given." };
        var timeZone = new Option<string?>("--time-zone") { Description = "The time zone of a cron schedule, such as Europe/London; UTC when not given." };
        var noAutoParse = new Option<bool>("--no-auto-parse") { Description = "Bring documents in without parsing them at once." };
        var scope = new Option<string[]>("--scope") { Description = "A setting of the link's scope as name=value, such as prefix=docs/; repeat for more.", AllowMultipleArgumentsPerToken = true };
        var command = new Command("add", "Link a data source to a dataset; its first sync starts at once.") { source, dataset, schedule, timeZone, noAutoParse, scope };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = DatasetCommands.Api.Connect(context);
            var datasetId = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            var scopes = context.Parsed.GetValue(scope) ?? [];
            var created = await api.SendAsync(
                HttpMethod.Post,
                $"api/v1/data-sources/{context.Parsed.GetValue(source)}/links",
                new { dataset = datasetId, schedule = context.Parsed.GetValue(schedule), timeZone = context.Parsed.GetValue(timeZone), autoParse = !context.Parsed.GetValue(noAutoParse), scope = scopes.Length == 0 ? null : Settings(scopes, null) },
                cancellationToken: cancellationToken);
            context.Output.Result(created, $"Linked the dataset; its first sync has started. The link is {Text(created, "id")}, syncing every {Text(created, "schedule")}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command LinkSync(CliEnvironment environment)
    {
        var source = new Argument<Guid>("source") { Description = "The data source's id." };
        var link = new Argument<Guid>("link") { Description = "The link's id." };
        var action = new Option<string>("--action") { Description = "sync (the default), resume, rebuild, prune or confirm-prune.", DefaultValueFactory = _ => "sync" };
        action.AcceptOnlyFromAmong("sync", "resume", "rebuild", "prune", "confirm-prune");
        var command = new Command("sync", "Ask for a sync of a link now, or a resume, a rebuild, a prune, or the confirmation of a prune that waits.") { source, link, action };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = DatasetCommands.Api.Connect(context);
            var chosen = context.Parsed.GetValue(action)!;
            var answer = await api.SendAsync(HttpMethod.Post, $"api/v1/data-sources/{context.Parsed.GetValue(source)}/links/{context.Parsed.GetValue(link)}:{chosen}", cancellationToken: cancellationToken);
            context.Output.Result(answer, $"Asked for a {Text(answer, "kind")} of the link. Follow it: prism-rag source link logs {context.Parsed.GetValue(source)}");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command LinkLogs(CliEnvironment environment)
    {
        var source = new Argument<Guid>("source") { Description = "The data source's id." };
        var link = new Option<Guid?>("--link") { Description = "Only this link's runs." };
        var command = new Command("logs", "Show the sync log of a data source, or of one of its links: each run's kind, status, counts and error.") { source, link };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = DatasetCommands.Api.Connect(context);
            var path = context.Parsed.GetValue(link) is { } linkId
                ? $"api/v1/data-sources/{context.Parsed.GetValue(source)}/links/{linkId}/runs"
                : $"api/v1/data-sources/{context.Parsed.GetValue(source)}/runs";
            var runs = await api.SendAsync(HttpMethod.Get, path, cancellationToken: cancellationToken);
            context.Output.Rows(
                [.. runs.EnumerateArray()],
                ("Started", row => When(row, "startedAt")),
                ("Kind", row => Text(row, "kind")),
                ("Status", row => Text(row, "status")),
                ("Added", row => Text(row.GetProperty("counters"), "added")),
                ("Updated", row => Text(row.GetProperty("counters"), "updated")),
                ("Removed", row => Text(row.GetProperty("counters"), "removed")),
                ("Skipped", row => Text(row.GetProperty("counters"), "skipped")),
                ("Failed", row => Text(row.GetProperty("counters"), "failed")),
                ("Error", row => Text(row, "error")));
            return CliExitCodes.Success;
        }));
        return command;
    }
}
