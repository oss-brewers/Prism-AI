using System.CommandLine;
using System.Net.Http.Headers;
using System.Text.Json;
using static PrismRag.Cli.DatasetCommands;

namespace PrismRag.Cli;

/// <summary>
/// <c>pipeline list</c>, <c>get</c>, <c>delete</c>, <c>export</c>, <c>import</c>, <c>publish</c> and <c>test</c> (WP-9.4):
/// the ingestion pipelines of the current workspace. A pipeline is named by its id or its name.
/// </summary>
internal static class PipelineCommands
{
    public static Command Build(CliEnvironment environment)
    {
        var pipeline = new Command("pipeline", "Manage the ingestion pipelines of the current workspace: export and import them, publish them and test them on a file.");
        pipeline.Add(List(environment));
        pipeline.Add(Get(environment));
        pipeline.Add(Delete(environment));
        pipeline.Add(Export(environment));
        pipeline.Add(Import(environment));
        pipeline.Add(Publish(environment));
        pipeline.Add(Test(environment));
        return pipeline;
    }

    private static Argument<string> PipelineArgument() => new("pipeline") { Description = "The pipeline's id or name." };

    private static Task<string> PipelineIdAsync(Api api, string named, CancellationToken cancellationToken) =>
        api.IdOfAsync("api/v1/pipelines", named, "pipeline", "prism-rag pipeline list", cancellationToken);

    private static Command List(CliEnvironment environment)
    {
        var command = new Command("list", "List the pipelines you can see in the current workspace.");
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var list = await api.SendAsync(HttpMethod.Get, "api/v1/pipelines", cancellationToken: cancellationToken);
            context.Output.Rows(
                [.. Items(list)],
                ("Id", row => Text(row, "id")),
                ("Name", row => Text(row, "name")),
                ("Kind", row => Text(row, "kind")),
                ("Latest version", row => Number(row, "latestVersion") ?? "draft only"));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Get(CliEnvironment environment)
    {
        var pipeline = PipelineArgument();
        var command = new Command("get", "Show a pipeline.") { pipeline };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await PipelineIdAsync(api, context.Parsed.GetValue(pipeline)!, cancellationToken);
            var found = await api.SendAsync(HttpMethod.Get, $"api/v1/pipelines/{id}", cancellationToken: cancellationToken);
            context.Output.Result(found, $"{Text(found, "name")} ({Text(found, "id")}): {(Number(found, "latestVersion") is { } version ? $"version {version} published" : "not published")}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Delete(CliEnvironment environment)
    {
        var pipeline = PipelineArgument();
        var yes = new Option<bool>("--yes", "-y") { Description = "Delete without asking; needed when no one is at the terminal." };
        var command = new Command("delete", "Delete a pipeline that no dataset uses.") { pipeline, yes };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await PipelineIdAsync(api, context.Parsed.GetValue(pipeline)!, cancellationToken);
            if (!Confirmed(context, context.Parsed.GetValue(yes), $"Delete the pipeline {id}?"))
            {
                return CliExitCodes.Success;
            }

            await api.SendAsync(HttpMethod.Delete, $"api/v1/pipelines/{id}", cancellationToken: cancellationToken);
            context.Output.Result(new { id, deleted = true }, $"Deleted the pipeline {id}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Export(CliEnvironment environment)
    {
        var pipeline = PipelineArgument();
        var version = new Option<int?>("--version") { Description = "A published version; the draft when not given." };
        var output = new Option<FileInfo?>("--out") { Description = "The file to write; standard output when not given." };
        var command = new Command("export", "Export a pipeline as a JSON file that another workspace or deployment imports.") { pipeline, version, output };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await PipelineIdAsync(api, context.Parsed.GetValue(pipeline)!, cancellationToken);
            var query = context.Parsed.GetValue(version) is { } number ? $"?version={number.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : string.Empty;
            var exported = await api.SendAsync(HttpMethod.Get, $"api/v1/pipelines/{id}/export{query}", cancellationToken: cancellationToken);
            return await AgentCommands.WriteExportAsync(context, exported, context.Parsed.GetValue(output), cancellationToken);
        }));
        return command;
    }

    private static Command Import(CliEnvironment environment)
    {
        var file = new Argument<FileInfo>("file") { Description = "The file an export wrote." };
        var command = new Command("import", "Import a pipeline from a file an export wrote, and list the models it names that this workspace lacks.") { file };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var exported = await AgentCommands.ReadExportAsync(context.Parsed.GetValue(file)!, cancellationToken);
            using var api = Api.Connect(context);
            var imported = await api.SendAsync(HttpMethod.Post, "api/v1/pipelines/import", exported, cancellationToken: cancellationToken);
            var created = imported.GetProperty("pipeline");
            var missing = Items(imported.GetProperty("missing")).ToList();
            context.Output.Result(imported, $"Imported the pipeline {Text(created, "name")} ({Text(created, "id")}){(missing.Count == 0 ? "." : $"; {missing.Count} model(s) it names are missing here.")}");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Publish(CliEnvironment environment)
    {
        var pipeline = PipelineArgument();
        var notes = new Option<string?>("--notes") { Description = "What changed in this version." };
        var command = new Command("publish", "Publish a pipeline's draft as its next version, which the datasets that use it parse with from now on.") { pipeline, notes };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await PipelineIdAsync(api, context.Parsed.GetValue(pipeline)!, cancellationToken);
            var version = await api.SendAsync(HttpMethod.Post, $"api/v1/pipelines/{id}:publish", new { notes = context.Parsed.GetValue(notes) }, cancellationToken: cancellationToken);
            context.Output.Result(version, $"Published version {Number(version, "number")} of the pipeline {id}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Test(CliEnvironment environment)
    {
        var pipeline = PipelineArgument();
        var file = new Argument<FileInfo>("file") { Description = "A sample file to run the pipeline on; nothing is stored." };
        var version = new Option<int?>("--version") { Description = "A published version; the draft when not given." };
        var command = new Command("test", "Run a pipeline on a sample file and show what each node made, without storing anything.") { pipeline, file, version };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var sample = context.Parsed.GetValue(file)!;
            if (!sample.Exists)
            {
                throw new CliException($"There is no file {sample.FullName}.", CliExitCodes.Usage);
            }

            using var api = Api.Connect(context);
            var id = await PipelineIdAsync(api, context.Parsed.GetValue(pipeline)!, cancellationToken);
            var query = $"?name={Uri.EscapeDataString(sample.Name)}{(context.Parsed.GetValue(version) is { } number ? $"&version={number.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : string.Empty)}";
            var events = new List<object>();
            var failed = false;
            var stream = sample.OpenRead();
            await using (stream)
            {
                using var content = new StreamContent(stream);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                await foreach (var item in api.StreamAsync(HttpMethod.Post, $"api/v1/pipelines/{id}:test{query}", content, cancellationToken))
                {
                    using var data = JsonDocument.Parse(item.Data.Length == 0 ? "{}" : item.Data);
                    events.Add(new { @event = item.Event, data = data.RootElement.Clone() });
                    failed |= item.Event.EndsWith(".failed", StringComparison.Ordinal);
                    if (context.Output.Format == OutputFormat.Table)
                    {
                        context.Output.Message($"{item.Event} {Text(data.RootElement, "nodeId")}");
                    }
                }
            }

            context.Output.Result(events, failed ? "The test failed; see the events above." : $"The test ran {events.Count} step(s).");
            return failed ? CliExitCodes.Failed : CliExitCodes.Success;
        }));
        return command;
    }
}
