using System.CommandLine;
using System.Text;
using System.Text.Json;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using static PrismRag.Cli.DatasetCommands;

namespace PrismRag.Cli;

/// <summary>
/// <c>agent list</c>, <c>get</c>, <c>create</c>, <c>delete</c>, <c>export</c>, <c>import</c>, <c>publish</c>, <c>run</c>
/// and <c>runs list|get|cancel</c> (WP-9.4): the agents of the current workspace, their versions and their runs. An
/// agent is named by its id or its name.
/// </summary>
internal static class AgentCommands
{
    public static Command Build(CliEnvironment environment)
    {
        var agent = new Command("agent", "Manage the agents of the current workspace: export and import them, publish them, run them and follow their runs.");
        agent.Add(List(environment));
        agent.Add(Get(environment));
        agent.Add(Create(environment));
        agent.Add(Delete(environment));
        agent.Add(Export(environment));
        agent.Add(Import(environment));
        agent.Add(Publish(environment));
        agent.Add(Run(environment));
        var runs = new Command("runs", "The runs of an agent.");
        runs.Add(ListRuns(environment));
        runs.Add(GetRun(environment));
        runs.Add(CancelRun(environment));
        agent.Add(runs);
        return agent;
    }

    private static Argument<string> AgentArgument() => new("agent") { Description = "The agent's id or name." };

    private static Task<string> AgentIdAsync(Api api, string named, CancellationToken cancellationToken) =>
        api.IdOfAsync("api/v1/agents?limit=200", named, "agent", "prism-rag agent list", cancellationToken);

    private static Command List(CliEnvironment environment)
    {
        var tag = new Option<string?>("--tag") { Description = "Only the agents with this tag." };
        var command = new Command("list", "List the agents you can see in the current workspace.") { tag };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var filter = context.Parsed.GetValue(tag) is { } wanted ? $"&tag={Uri.EscapeDataString(wanted)}" : string.Empty;
            var page = await api.SendAsync(HttpMethod.Get, $"api/v1/agents?limit=200{filter}", cancellationToken: cancellationToken);
            context.Output.Rows(
                [.. Items(page)],
                ("Id", row => Text(row, "id")),
                ("Name", row => Text(row, "name")),
                ("Published", row => Number(row, "publishedVersion") is { } version ? $"v{version}" : "draft only"),
                ("Sharing", row => Text(row, "sharingScope")),
                ("Tags", row => string.Join(", ", Items(row.GetProperty("tags")).Select(item => item.GetString()))));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Get(CliEnvironment environment)
    {
        var agent = AgentArgument();
        var command = new Command("get", "Show an agent and its published version.") { agent };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await AgentIdAsync(api, context.Parsed.GetValue(agent)!, cancellationToken);
            var found = await api.SendAsync(HttpMethod.Get, $"api/v1/agents/{id}", cancellationToken: cancellationToken);
            context.Output.Result(found, $"{Text(found, "name")} ({Text(found, "id")}): {(Number(found, "publishedVersion") is { } version ? $"version {version} published" : "not published")}, shared with {Text(found, "sharingScope")}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Create(CliEnvironment environment)
    {
        var name = new Option<string>("--name") { Description = "The agent's name.", Required = true };
        var description = new Option<string?>("--description") { Description = "What the agent does." };
        var template = new Option<string?>("--template") { Description = "A template to start from, such as customer-support; a blank canvas when not given." };
        var command = new Command("create", "Create an agent, blank or from a template.") { name, description, template };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var body = new Dictionary<string, object?> { ["name"] = context.Parsed.GetValue(name) };
            Put(body, "description", context.Parsed.GetValue(description));
            Put(body, "template", context.Parsed.GetValue(template));
            var created = await api.SendAsync(HttpMethod.Post, "api/v1/agents", body, cancellationToken: cancellationToken);
            context.Output.Result(created, $"Created the agent {Text(created, "name")} ({Text(created, "id")}). Edit its canvas in the web client, then publish it.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Delete(CliEnvironment environment)
    {
        var agent = AgentArgument();
        var yes = new Option<bool>("--yes", "-y") { Description = "Delete without asking; needed when no one is at the terminal." };
        var command = new Command("delete", "Delete an agent with its versions, sessions and runs.") { agent, yes };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await AgentIdAsync(api, context.Parsed.GetValue(agent)!, cancellationToken);
            if (!Confirmed(context, context.Parsed.GetValue(yes), $"Delete the agent {id} with its versions, sessions and runs?"))
            {
                return CliExitCodes.Success;
            }

            await api.SendAsync(HttpMethod.Delete, $"api/v1/agents/{id}", cancellationToken: cancellationToken);
            context.Output.Result(new { id, deleted = true }, $"Deleted the agent {id}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Export(CliEnvironment environment)
    {
        var agent = AgentArgument();
        var output = new Option<FileInfo?>("--out") { Description = "The file to write; standard output when not given." };
        var command = new Command("export", "Export an agent's draft as a JSON file that another workspace or deployment imports; credentials are left out.") { agent, output };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await AgentIdAsync(api, context.Parsed.GetValue(agent)!, cancellationToken);
            var exported = await api.SendAsync(HttpMethod.Get, $"api/v1/agents/{id}:export", cancellationToken: cancellationToken);
            return await WriteExportAsync(context, exported, context.Parsed.GetValue(output), cancellationToken);
        }));
        return command;
    }

    private static Command Import(CliEnvironment environment)
    {
        var file = new Argument<FileInfo>("file") { Description = "The file an export wrote." };
        var command = new Command("import", "Import an agent from a file an export wrote, and list what it refers to that this workspace lacks.") { file };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var exported = await ReadExportAsync(context.Parsed.GetValue(file)!, cancellationToken);
            using var api = Api.Connect(context);
            var imported = await api.SendAsync(HttpMethod.Post, "api/v1/agents:import", exported, cancellationToken: cancellationToken);
            var created = imported.GetProperty("agent");
            var missing = Items(imported.GetProperty("missing")).ToList();
            context.Output.Result(imported, $"Imported the agent {Text(created, "name")} ({Text(created, "id")}){(missing.Count == 0 ? "." : $"; {missing.Count} resource(s) it refers to are missing here: {string.Join(", ", missing.Select(item => Text(item, "name") ?? Text(item, "id")))}.")}");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Publish(CliEnvironment environment)
    {
        var agent = AgentArgument();
        var notes = new Option<string?>("--notes") { Description = "What changed in this version." };
        var command = new Command("publish", "Publish an agent's draft as its next version, which its runs, embeds and channels use from now on.") { agent, notes };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await AgentIdAsync(api, context.Parsed.GetValue(agent)!, cancellationToken);
            var version = await api.SendAsync(HttpMethod.Post, $"api/v1/agents/{id}:publish", new { notes = context.Parsed.GetValue(notes) }, cancellationToken: cancellationToken);
            context.Output.Result(version, $"Published version {Number(version, "number")} of the agent {id}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Run(CliEnvironment environment)
    {
        var agent = AgentArgument();
        var words = new Argument<string[]>("query") { Description = "The query the agent's Begin node receives; standard input when not given and Begin has no form.", Arity = ArgumentArity.ZeroOrMore };
        var inputs = new Option<string[]>("--input") { Description = "A value of Begin's form, as name=value. Repeat for more.", AllowMultipleArgumentsPerToken = true };
        var session = new Option<Guid?>("--session") { Description = "The session to continue; a new one when not given." };
        var test = new Option<bool>("--test") { Description = "Run the draft, not the published version (editors only)." };
        var command = new Command("run", "Run an agent and print its answer as it arrives; the steps go to standard error.") { agent, words, inputs, session, test };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var values = Inputs(context.Parsed.GetValue(inputs) ?? []);
            var query = context.Parsed.GetValue(words) is { Length: > 0 } given ? string.Join(' ', given) : values.Count > 0 ? null : await AssistantCommands.QuestionAsync(context, null, cancellationToken);
            using var api = Api.Connect(context);
            var id = await AgentIdAsync(api, context.Parsed.GetValue(agent)!, cancellationToken);
            var request = new StartRunRequest { Query = query, Session = context.Parsed.GetValue(session), Mode = context.Parsed.GetValue(test) ? "test" : null };
            if (values.Count > 0)
            {
                request.Inputs = new Microsoft.Kiota.Abstractions.Serialization.UntypedObject(values.ToDictionary(pair => pair.Key, pair => (Microsoft.Kiota.Abstractions.Serialization.UntypedNode)new Microsoft.Kiota.Abstractions.Serialization.UntypedString(pair.Value), StringComparer.Ordinal));
            }

            var json = context.Output.Format == OutputFormat.Json;
            var answer = new StringBuilder();
            var events = new List<object>();
            AgentRunEvent? last = null;
            await foreach (var item in api.Client.Agents.StartRunAsync(id, request, cancellationToken))
            {
                events.Add(new { @event = item.Name, data = item.Envelope });
                last = item;
                switch (item.Kind)
                {
                    case AgentRunEventKind.Content:
                        answer.Append(item.Text);
                        if (!json)
                        {
                            await context.Environment.Out.WriteAsync((item.Text ?? string.Empty).AsMemory(), cancellationToken);
                        }

                        break;
                    case AgentRunEventKind.NodeStarted or AgentRunEventKind.NodeFailed or AgentRunEventKind.ToolStarted or AgentRunEventKind.InputRequested or AgentRunEventKind.ApprovalRequested when !json:
                        context.Output.Message($"{item.Name} {item.NodeId}");
                        break;
                }
            }

            var runId = last?.RunId;
            if (json)
            {
                context.Output.Result(new { run = runId, status = last?.Name, answer = answer.ToString(), events }, string.Empty);
            }
            else
            {
                await context.Environment.Out.WriteLineAsync(cancellationToken);
                context.Output.Message($"Run {runId}: {last?.Name}. Its trace: prism-rag agent runs get {id} {runId}{context.ProfileArgument}");
            }

            return last?.Kind is AgentRunEventKind.Failed or AgentRunEventKind.Cancelled ? CliExitCodes.Failed : CliExitCodes.Success;
        }));
        return command;
    }

    private static Dictionary<string, string> Inputs(string[] pairs)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in pairs)
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                throw new CliException($"Give --input as name=value, not '{pair}'.", CliExitCodes.Usage);
            }

            values[pair[..equals]] = pair[(equals + 1)..];
        }

        return values;
    }

    private static Command ListRuns(CliEnvironment environment)
    {
        var agent = AgentArgument();
        var status = new Option<string?>("--status") { Description = "Only runs in this state: queued, running, suspended, succeeded, failed or cancelled." };
        var command = new Command("list", "List an agent's runs, newest first.") { agent, status };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await AgentIdAsync(api, context.Parsed.GetValue(agent)!, cancellationToken);
            var filter = context.Parsed.GetValue(status) is { } wanted ? $"&status={Uri.EscapeDataString(wanted)}" : string.Empty;
            var page = await api.SendAsync(HttpMethod.Get, $"api/v1/agents/{id}/runs?limit=200{filter}", cancellationToken: cancellationToken);
            context.Output.Rows(
                [.. Items(page)],
                ("Id", row => Text(row, "id")),
                ("Status", row => Text(row, "status")),
                ("Mode", row => Text(row, "mode")),
                ("Steps", row => Number(row, "steps")),
                ("Started", row => Text(row, "createdAt")));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command GetRun(CliEnvironment environment)
    {
        var agent = AgentArgument();
        var run = new Argument<string>("run") { Description = "The run's id." };
        var command = new Command("get", "Show a run: its status, outputs, error and usage.") { agent, run };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await AgentIdAsync(api, context.Parsed.GetValue(agent)!, cancellationToken);
            var found = await api.SendAsync(HttpMethod.Get, $"api/v1/agents/{id}/runs/{Uri.EscapeDataString(context.Parsed.GetValue(run)!)}", cancellationToken: cancellationToken);
            context.Output.Result(found, $"{Text(found, "id")}: {Text(found, "status")}, {Number(found, "steps")} steps{(Text(found, "content") is { Length: > 0 } content ? $"{Environment.NewLine}{content}" : string.Empty)}");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command CancelRun(CliEnvironment environment)
    {
        var agent = AgentArgument();
        var run = new Argument<string>("run") { Description = "The run's id." };
        var command = new Command("cancel", "Cancel a run that is running or waits for a person.") { agent, run };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await AgentIdAsync(api, context.Parsed.GetValue(agent)!, cancellationToken);
            var cancelled = await api.SendAsync(HttpMethod.Post, $"api/v1/agents/{id}/runs/{Uri.EscapeDataString(context.Parsed.GetValue(run)!)}:cancel", cancellationToken: cancellationToken);
            context.Output.Result(cancelled, $"Asked to cancel the run {context.Parsed.GetValue(run)}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    /// <summary>Writes an export to a file, or to standard output.</summary>
    internal static async Task<int> WriteExportAsync(CommandContext context, JsonElement exported, FileInfo? output, CancellationToken cancellationToken)
    {
        var text = JsonSerializer.Serialize(exported, Indented);
        if (output is null)
        {
            await context.Environment.Out.WriteLineAsync(text.AsMemory(), cancellationToken);
            return CliExitCodes.Success;
        }

        await File.WriteAllTextAsync(output.FullName, text, cancellationToken);
        context.Output.Result(new { path = output.FullName, name = Text(exported, "name") }, $"Wrote {Text(exported, "name")} to {output.FullName}.");
        return CliExitCodes.Success;
    }

    /// <summary>Reads an export from a file.</summary>
    internal static async Task<JsonElement> ReadExportAsync(FileInfo file, CancellationToken cancellationToken)
    {
        if (!file.Exists)
        {
            throw new CliException($"There is no file {file.FullName}.", CliExitCodes.Usage);
        }

        try
        {
            var stream = file.OpenRead();
            await using (stream)
            {
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                return document.RootElement.Clone();
            }
        }
        catch (JsonException failure)
        {
            throw new CliException($"{file.FullName} is not JSON: {failure.Message}", CliExitCodes.Usage);
        }
    }

    private static JsonSerializerOptions Indented { get; } = new(JsonSerializerDefaults.Web) { WriteIndented = true };
}
