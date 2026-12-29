using System.CommandLine;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace PrismRag.Cli;

/// <summary>
/// <c>dataset</c>, <c>document</c> and <c>chunk</c>: the datasets of the current workspace, their documents and the chunks
/// of a document (WP-3.13). A dataset is named by its id or its name.
/// </summary>
internal static class DatasetCommands
{
    private static readonly string[] _finished = ["succeeded", "failed", "cancelled"];

    public static IEnumerable<Command> Build(CliEnvironment environment)
    {
        var dataset = new Command("dataset", "Manage the datasets of the current workspace.");
        dataset.Add(ListDatasets(environment));
        dataset.Add(CreateDataset(environment));
        dataset.Add(GetDataset(environment));
        dataset.Add(UpdateDataset(environment));
        dataset.Add(DeleteDataset(environment));
        dataset.Add(Stats(environment));
        dataset.Add(SearchCommands.Reembed(environment, DatasetArgument()));
        foreach (var templates in TemplateCommands.DatasetCommands(environment))
        {
            dataset.Add(templates);
        }

        yield return dataset;

        var document = new Command("document", "Upload documents to a dataset, parse them, follow their progress, and remove them.");
        document.Add(ListDocuments(environment));
        document.Add(Upload(environment));
        document.Add(Parse(environment));
        document.Add(Cancel(environment));
        document.Add(Status(environment));
        document.Add(DeleteDocument(environment));
        document.Add(Download(environment));
        yield return document;

        var chunk = new Command("chunk", "Read the chunks of a document, change one by hand, or delete one.");
        chunk.Add(ListChunks(environment));
        chunk.Add(GetChunk(environment));
        chunk.Add(UpdateChunk(environment));
        chunk.Add(DeleteChunk(environment));
        yield return chunk;

        yield return Retrieve(environment);
    }

    private static Argument<string> DatasetArgument() => new("dataset") { Description = "The dataset's id or name." };

    private static Command ListDatasets(CliEnvironment environment)
    {
        var command = new Command("list", "List the datasets you can see in the current workspace.");
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var page = await api.SendAsync(HttpMethod.Get, "rag/v1/datasets?limit=200", cancellationToken: cancellationToken);
            context.Output.Rows(
                [.. page.GetProperty("items").EnumerateArray()],
                ("Id", row => Text(row, "id")),
                ("Name", row => Text(row, "name")),
                ("Documents", row => Number(row.GetProperty("stats"), "documents")),
                ("Chunks", row => Number(row.GetProperty("stats"), "chunks")),
                ("Embedding model", row => Text(row, "embeddingModel")));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command CreateDataset(CliEnvironment environment)
    {
        var name = new Option<string>("--name") { Description = "The dataset's name.", Required = true };
        var description = new Option<string?>("--description") { Description = "What the dataset holds." };
        var model = new Option<string?>("--embedding-model") { Description = "A model target: route:<name>, default:embedding or connection/model; the deployment's default embedding model when not given." };
        var template = new Option<string[]>("--template") { Description = "An ingestion template to pin, such as builtin/general@1 (the default) or supplier-contracts@3; repeat it for several, the last taking every document. A bare built-in method such as one stands for builtin/one@1.", AllowMultipleArgumentsPerToken = false };
        var language = new Option<string?>("--language") { Description = "The language of the documents, such as English." };
        var command = new Command("create", "Create a dataset.") { name, description, model, template, language };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var body = new Dictionary<string, object?> { ["name"] = context.Parsed.GetValue(name) };
            Put(body, "description", context.Parsed.GetValue(description));
            Put(body, "embeddingModel", context.Parsed.GetValue(model));
            Put(body, "language", context.Parsed.GetValue(language));
            if (context.Parsed.GetValue(template) is { Length: > 0 } templates)
            {
                body["templates"] = templates.Select(TemplateReference).ToArray();
            }

            var created = await api.SendAsync(HttpMethod.Post, "rag/v1/datasets", body, cancellationToken: cancellationToken);
            context.Output.Result(created, $"Created the dataset {Text(created, "name")} ({Text(created, "id")}).");
            return CliExitCodes.Success;
        }));
        return command;
    }

    // A built-in method named alone, as the option was written before templates, stands for its built-in template.
    private static string TemplateReference(string name) => _builtInMethods.Contains(name) ? "builtin/" + name + "@1" : name;

    private static readonly HashSet<string> _builtInMethods = new(StringComparer.Ordinal)
    {
        "general", "qa", "manual", "table", "paper", "book", "laws", "presentation", "picture", "one", "audio", "email", "enriched",
    };

    private static string Templates(System.Text.Json.JsonElement dataset) =>
        dataset.TryGetProperty("templates", out var pins) && pins.ValueKind == System.Text.Json.JsonValueKind.Array
            ? string.Join(", ", pins.EnumerateArray().Select(pin => pin.GetString()))
            : "-";

    private static Command GetDataset(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var command = new Command("get", "Show a dataset and its settings.") { dataset };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var found = await api.SendAsync(HttpMethod.Get, $"rag/v1/datasets/{await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken)}", cancellationToken: cancellationToken);
            context.Output.Result(
                found,
                string.Join(
                    Environment.NewLine,
                    $"{Text(found, "name")} ({Text(found, "id")})",
                    $"  embedding model  {Text(found, "embeddingModel")}",
                    $"  templates        {Templates(found)}",
                    $"  documents        {Number(found.GetProperty("stats"), "documents")}",
                    $"  chunks           {Number(found.GetProperty("stats"), "chunks")}"));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command UpdateDataset(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var name = new Option<string?>("--name") { Description = "A new name." };
        var description = new Option<string?>("--description") { Description = "A new description." };
        var command = new Command("update", "Change a dataset's name or description.") { dataset, name, description };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            var change = new Dictionary<string, object?>();
            Put(change, "name", context.Parsed.GetValue(name));
            Put(change, "description", context.Parsed.GetValue(description));
            if (change.Count == 0)
            {
                throw new CliException("Give --name or --description.", CliExitCodes.Usage);
            }

            // A change carries the entity tag of the version it was made from.
            var (_, tag) = await api.SendWithTagAsync(HttpMethod.Get, $"rag/v1/datasets/{id}", cancellationToken);
            var updated = await api.SendAsync(HttpMethod.Patch, $"rag/v1/datasets/{id}", change, tag, cancellationToken);
            context.Output.Result(updated, $"Updated the dataset {Text(updated, "name")}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command DeleteDataset(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var yes = new Option<bool>("--yes", "-y") { Description = "Delete without asking; needed when no one is at the terminal." };
        var command = new Command("delete", "Delete a dataset with its documents and chunks.") { dataset, yes };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            if (!Confirmed(context, context.Parsed.GetValue(yes), $"Delete the dataset {id} with its documents and chunks?"))
            {
                return CliExitCodes.Success;
            }

            await api.SendAsync(HttpMethod.Delete, $"rag/v1/datasets/{id}", cancellationToken: cancellationToken);
            context.Output.Result(new { id, deleted = true }, $"Deleted the dataset {id}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Stats(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var command = new Command("stats", "Show a dataset's counts.") { dataset };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var stats = await api.SendAsync(HttpMethod.Get, $"rag/v1/datasets/{await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken)}/stats", cancellationToken: cancellationToken);
            context.Output.Result(stats, $"{Number(stats, "documents")} documents, {Number(stats, "chunks")} chunks, {Number(stats, "tokens")} tokens, {Number(stats, "bytes")} bytes.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command ListDocuments(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var status = new Option<string?>("--status") { Description = "Only documents in this state: pending, queued, running, succeeded, failed or cancelled." };
        var command = new Command("list", "List the documents of a dataset.") { dataset, status };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            var filter = context.Parsed.GetValue(status) is { } wanted ? $"&status={Uri.EscapeDataString(wanted)}" : string.Empty;
            var page = await api.SendAsync(HttpMethod.Get, $"rag/v1/datasets/{id}/documents?limit=200{filter}", cancellationToken: cancellationToken);
            context.Output.Rows(
                [.. page.GetProperty("items").EnumerateArray()],
                ("Id", row => Text(row, "id")),
                ("Name", row => Text(row, "name")),
                ("Status", row => Text(row, "status")),
                ("Chunks", row => Number(row.GetProperty("stats"), "chunks")),
                ("Size", row => Number(row, "sizeBytes")));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Upload(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var files = new Argument<FileInfo[]>("files") { Description = "The files to upload.", Arity = ArgumentArity.OneOrMore };
        var parse = new Option<bool>("--parse") { Description = "Parse the documents as soon as they are uploaded." };
        var wait = new Option<bool>("--wait") { Description = "Parse them, and follow their progress until each has finished." };
        var timeout = new Option<TimeSpan>("--timeout") { Description = "How long --wait waits, such as 00:10:00.", DefaultValueFactory = _ => TimeSpan.FromMinutes(10) };
        var command = new Command("upload", "Upload files to a dataset.") { dataset, files, parse, wait, timeout };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            var waiting = context.Parsed.GetValue(wait);
            var autoParse = waiting || context.Parsed.GetValue(parse);
            using var body = new MultipartFormDataContent();
            var streams = new List<Stream>();
            try
            {
                foreach (var file in context.Parsed.GetValue(files) ?? [])
                {
                    if (!file.Exists)
                    {
                        throw new CliException($"There is no file {file.FullName}.", CliExitCodes.Usage);
                    }

                    var stream = file.OpenRead();
                    streams.Add(stream);
                    body.Add(new StreamContent(stream), "files", file.Name);
                }

                var uploaded = await api.SendContentAsync(HttpMethod.Post, $"rag/v1/datasets/{id}/documents{(autoParse ? "?autoParse=true" : string.Empty)}", body, cancellationToken);
                var documents = uploaded.EnumerateArray().Select(document => (Id: Text(document, "id")!, Name: Text(document, "name")!)).ToList();
                if (!waiting)
                {
                    context.Output.Rows([.. uploaded.EnumerateArray()], ("Id", row => Text(row, "id")), ("Name", row => Text(row, "name")), ("Status", row => Text(row, "status")));
                    return CliExitCodes.Success;
                }

                var settled = await FollowAsync(context, api, id, documents, context.Parsed.GetValue(timeout), cancellationToken);
                context.Output.Rows(settled, ("Id", row => Text(row, "id")), ("Name", row => Text(row, "name")), ("Status", row => Text(row, "status")), ("Chunks", row => Number(row.GetProperty("stats"), "chunks")));
                return settled.All(document => Text(document, "status") == "succeeded") ? CliExitCodes.Success : CliExitCodes.Failed;
            }
            finally
            {
                foreach (var stream in streams)
                {
                    await stream.DisposeAsync();
                }
            }
        }));
        return command;
    }

    // Reads the documents until each has finished, and tells each change of state as it happens.
    private static async Task<List<JsonElement>> FollowAsync(CommandContext context, Api api, string dataset, List<(string Id, string Name)> documents, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var known = new Dictionary<string, string?>(StringComparer.Ordinal);
        var until = TimeProvider.System.GetUtcNow() + timeout;
        while (true)
        {
            var current = new List<JsonElement>();
            foreach (var (id, name) in documents)
            {
                var document = await api.SendAsync(HttpMethod.Get, $"rag/v1/datasets/{dataset}/documents/{id}", cancellationToken: cancellationToken);
                var status = Text(document, "status");
                if (known.GetValueOrDefault(id) != status)
                {
                    known[id] = status;
                    context.Output.Message($"{name}: {status}");
                }

                current.Add(document);
            }

            if (current.All(document => _finished.Contains(Text(document, "status"))))
            {
                return current;
            }

            if (TimeProvider.System.GetUtcNow() > until)
            {
                throw new CliException($"The documents had not finished after {timeout}; see prism-rag document list {dataset}.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
        }
    }

    private static Command Parse(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var documents = new Argument<string[]>("documents") { Description = "The documents' ids.", Arity = ArgumentArity.OneOrMore };
        var command = new Command("parse", "Parse documents again, or for the first time.") { dataset, documents };
        command.SetAction(Runs(environment, dataset, documents, "documents:parse", "Queued"));
        return command;
    }

    private static Command Cancel(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var documents = new Argument<string[]>("documents") { Description = "The documents' ids.", Arity = ArgumentArity.OneOrMore };
        var command = new Command("cancel", "Cancel the parsing of documents.") { dataset, documents };
        command.SetAction(Runs(environment, dataset, documents, "documents:cancel", "Asked to cancel"));
        return command;
    }

    private static Func<ParseResult, CancellationToken, Task<int>> Runs(CliEnvironment environment, Argument<string> dataset, Argument<string[]> documents, string action, string verb) =>
        CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            var named = context.Parsed.GetValue(documents) ?? [];
            var answer = await api.SendAsync(HttpMethod.Post, $"rag/v1/datasets/{id}/{action}", new { documentIds = named }, cancellationToken: cancellationToken);
            context.Output.Result(answer, $"{verb}: {string.Join(", ", named)}.");
            return CliExitCodes.Success;
        });

    private static Command Status(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var document = new Argument<string>("document") { Description = "The document's id." };
        var command = new Command("status", "Show a document's state and counts.") { dataset, document };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            var found = await api.SendAsync(HttpMethod.Get, $"rag/v1/datasets/{id}/documents/{context.Parsed.GetValue(document)}", cancellationToken: cancellationToken);
            context.Output.Result(found, $"{Text(found, "name")}: {Text(found, "status")}, {Number(found.GetProperty("stats"), "chunks")} chunks.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command DeleteDocument(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var document = new Argument<string>("document") { Description = "The document's id." };
        var yes = new Option<bool>("--yes", "-y") { Description = "Delete without asking; needed when no one is at the terminal." };
        var command = new Command("delete", "Delete a document with its chunks.") { dataset, document, yes };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            var documentId = context.Parsed.GetValue(document)!;
            if (!Confirmed(context, context.Parsed.GetValue(yes), $"Delete the document {documentId} with its chunks?"))
            {
                return CliExitCodes.Success;
            }

            await api.SendAsync(HttpMethod.Delete, $"rag/v1/datasets/{id}/documents/{documentId}", cancellationToken: cancellationToken);
            context.Output.Result(new { id = documentId, deleted = true }, $"Deleted the document {documentId}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Download(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var document = new Argument<string>("document") { Description = "The document's id." };
        var output = new Option<FileInfo>("--out") { Description = "The file to write.", Required = true };
        var command = new Command("download", "Download a document's original file.") { dataset, document, output };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            var target = context.Parsed.GetValue(output)!;
            var bytes = await api.DownloadAsync($"rag/v1/datasets/{id}/documents/{context.Parsed.GetValue(document)}/content", target, cancellationToken);
            context.Output.Result(new { path = target.FullName, bytes }, $"Wrote {bytes} bytes to {target.FullName}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command ListChunks(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var document = new Argument<string>("document") { Description = "The document's id." };
        var search = new Option<string?>("--search") { Description = "Only the chunks whose text holds this, case ignored." };
        var limit = new Option<int>("--limit") { Description = "How many chunks, at most 200.", DefaultValueFactory = _ => 50 };
        var command = new Command("list", "List a document's chunks in reading order.") { dataset, document, search, limit };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            var query = $"?limit={context.Parsed.GetValue(limit).ToString(CultureInfo.InvariantCulture)}{(context.Parsed.GetValue(search) is { } text ? $"&search={Uri.EscapeDataString(text)}" : string.Empty)}";
            var page = await api.SendAsync(HttpMethod.Get, $"rag/v1/datasets/{id}/documents/{context.Parsed.GetValue(document)}/chunks{query}", cancellationToken: cancellationToken);
            context.Output.Rows(
                [.. page.GetProperty("items").EnumerateArray()],
                ("#", row => Number(row, "ordinal")),
                ("Tokens", row => Number(row, "tokenCount")),
                ("Text", row => Text(row, "text") is { } chunk && chunk.Length > 80 ? chunk[..80] + "…" : Text(row, "text")));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Argument<string> ChunkArgument() => new("chunk") { Description = "The chunk's id, as chunk list -o json shows it." };

    private static Command GetChunk(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var document = new Argument<string>("document") { Description = "The document's id." };
        var chunk = ChunkArgument();
        var command = new Command("get", "Show a chunk: its text, pages, keywords, questions and tags.") { dataset, document, chunk };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            var wanted = context.Parsed.GetValue(chunk)!;
            var path = $"rag/v1/datasets/{id}/documents/{context.Parsed.GetValue(document)}/chunks?limit=200";
            for (string? cursor = null; ;)
            {
                var page = await api.SendAsync(HttpMethod.Get, cursor is null ? path : $"{path}&cursor={Uri.EscapeDataString(cursor)}", cancellationToken: cancellationToken);
                if (Items(page).FirstOrDefault(item => Text(item, "id") == wanted) is { ValueKind: JsonValueKind.Object } found)
                {
                    context.Output.Result(found, $"#{Number(found, "ordinal")} ({Number(found, "tokenCount")} tokens, {(found.GetProperty("available").GetBoolean() ? "available" : "not available")}){Environment.NewLine}{Text(found, "text")}");
                    return CliExitCodes.Success;
                }

                cursor = Text(page, "nextCursor");
                if (cursor is null)
                {
                    throw new CliException($"The document has no chunk {wanted}; see prismrag chunk list.");
                }
            }
        }));
        return command;
    }

    private static Command UpdateChunk(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var document = new Argument<string>("document") { Description = "The document's id." };
        var chunk = ChunkArgument();
        var text = new Option<string?>("--text") { Description = "The chunk's new text; it is embedded again." };
        var available = new Option<bool?>("--available") { Description = "true to let retrieval use the chunk, false to keep it out." };
        var keywords = new Option<string[]>("--keyword") { Description = "A keyword that finds the chunk; replaces the ones it has. Repeat for more.", AllowMultipleArgumentsPerToken = true };
        var questions = new Option<string[]>("--question") { Description = "A question the chunk answers; replaces the ones it has. Repeat for more.", AllowMultipleArgumentsPerToken = true };
        var tags = new Option<string[]>("--tag") { Description = "A tag of the chunk; replaces the ones it has. Repeat for more.", AllowMultipleArgumentsPerToken = true };
        var command = new Command("update", "Change a chunk by hand: its text, keywords, questions, tags or availability. A change by hand survives a new parse.") { dataset, document, chunk, text, available, keywords, questions, tags };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var change = new Dictionary<string, object?>(StringComparer.Ordinal);
            Put(change, "text", context.Parsed.GetValue(text));
            if (context.Parsed.GetValue(available) is { } flag)
            {
                change["available"] = flag;
            }

            foreach (var (name, option) in new[] { ("keywords", keywords), ("questions", questions), ("tags", tags) })
            {
                if (context.Parsed.GetValue(option) is { Length: > 0 } values)
                {
                    change[name] = values;
                }
            }

            if (change.Count == 0)
            {
                throw new CliException("Give --text, --available, --keyword, --question or --tag.", CliExitCodes.Usage);
            }

            using var api = Api.Connect(context);
            var id = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            var updated = await api.SendAsync(HttpMethod.Patch, $"rag/v1/datasets/{id}/documents/{context.Parsed.GetValue(document)}/chunks/{Uri.EscapeDataString(context.Parsed.GetValue(chunk)!)}", change, cancellationToken: cancellationToken);
            context.Output.Result(updated, $"Updated the chunk {context.Parsed.GetValue(chunk)}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command DeleteChunk(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var document = new Argument<string>("document") { Description = "The document's id." };
        var chunk = ChunkArgument();
        var yes = new Option<bool>("--yes", "-y") { Description = "Delete without asking; needed when no one is at the terminal." };
        var command = new Command("delete", "Delete a chunk; retrieval no longer finds it, and a new parse does not bring it back.") { dataset, document, chunk, yes };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            var chunkId = context.Parsed.GetValue(chunk)!;
            if (!Confirmed(context, context.Parsed.GetValue(yes), $"Delete the chunk {chunkId}?"))
            {
                return CliExitCodes.Success;
            }

            await api.SendAsync(HttpMethod.Delete, $"rag/v1/datasets/{id}/documents/{context.Parsed.GetValue(document)}/chunks/{Uri.EscapeDataString(chunkId)}", cancellationToken: cancellationToken);
            context.Output.Result(new { id = chunkId, deleted = true }, $"Deleted the chunk {chunkId}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    // retrieve (WP-4.4): a retrieval over datasets with every setting of design 06 section 1.1 the route takes, as a table
    // of the ranked chunks with their three scores, or the whole response as JSON; the trace goes to standard error.
    private static Command Retrieve(CliEnvironment environment)
    {
        var question = new Argument<string>("question") { Description = "What to look for." };
        var datasets = new Option<string[]>("--dataset", "-d") { Description = "A dataset to search, by id or name. Repeat for more; all must share an embedding model.", Required = true, AllowMultipleArgumentsPerToken = true };
        var documents = new Option<string[]>("--document") { Description = "Only these documents, by id. Repeat for more.", AllowMultipleArgumentsPerToken = true };
        var threshold = new Option<double?>("--threshold") { Description = "The relevance below which a result is dropped, from 0 to 1; 0.2 by default." };
        var weight = new Option<double?>("--keyword-weight") { Description = "The weight of keyword similarity, from 0 to 1; the vector weight is the rest. 0.7 by default." };
        var candidates = new Option<int?>("--candidates") { Description = "How many candidates are ranked, from 1 to 1024; 64 by default." };
        var top = new Option<int?>("--top-n") { Description = "How many results are returned, at most the candidates; 8 by default." };
        var fusion = new Option<string?>("--fusion") { Description = "weighted-sum (the default), rrf, or a plugin's fusion." };
        var offset = new Option<int?>("--offset") { Description = "How many ranked results to skip, for the next page." };
        var trace = new Option<bool>("--trace") { Description = "Show what every step of the pipeline did." };
        var command = new Command("retrieve", "Search datasets and show the ranked chunks with their scores.") { question, datasets, documents, threshold, weight, candidates, top, fusion, offset, trace };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var ids = new List<string>();
            foreach (var named in context.Parsed.GetValue(datasets) ?? [])
            {
                ids.Add(await api.DatasetIdAsync(named, cancellationToken));
            }

            var settings = new Dictionary<string, object?>(StringComparer.Ordinal);
            void Set(string name, object? value)
            {
                if (value is not null)
                {
                    settings[name] = value;
                }
            }

            Set("similarityThreshold", context.Parsed.GetValue(threshold));
            Set("keywordWeight", context.Parsed.GetValue(weight));
            Set("rerankCandidates", context.Parsed.GetValue(candidates));
            Set("topN", context.Parsed.GetValue(top));
            Set("fusion", context.Parsed.GetValue(fusion));
            var withTrace = context.Parsed.GetValue(trace);
            var body = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["question"] = context.Parsed.GetValue(question),
                ["datasets"] = ids,
                ["settings"] = settings,
                ["offset"] = context.Parsed.GetValue(offset) ?? 0,
                ["includeTrace"] = withTrace,
            };
            if (context.Parsed.GetValue(documents) is { Length: > 0 } only)
            {
                body["documents"] = only;
            }

            var response = await api.SendAsync(HttpMethod.Post, "rag/v1/retrieval", body, cancellationToken: cancellationToken);
            if (context.Output.Format == OutputFormat.Json)
            {
                context.Output.Result(response, string.Empty);
                return CliExitCodes.Success;
            }

            var chunks = response.GetProperty("chunks").EnumerateArray().ToList();
            if (chunks.Count == 0)
            {
                context.Output.Message("Nothing passed the threshold.");
            }
            else
            {
                context.Output.Rows(
                    chunks,
                    ("Relevance", row => Score(row, "relevance")),
                    ("Keyword", row => Score(row, "keywordSimilarity")),
                    ("Vector", row => Score(row, "semanticSimilarity")),
                    ("Document", row => Text(row, "documentName")),
                    ("Pages", row => string.Join(", ", row.GetProperty("pages").EnumerateArray().Select(page => page.GetRawText()))),
                    ("Text", row => Text(row, "text") is { } text && text.Length > 80 ? text[..80] + "…" : Text(row, "text")));
            }

            if (withTrace && response.TryGetProperty("trace", out var steps) && steps.ValueKind == JsonValueKind.Object)
            {
                context.Output.Message($"Query: {Text(steps, "query")}");
                foreach (var step in steps.GetProperty("steps").EnumerateArray())
                {
                    var notes = string.Join(" ", step.GetProperty("notes").EnumerateArray().Select(note => note.GetString()));
                    context.Output.Message($"{Number(step, "order")} {Text(step, "id")}: {Score(step, "durationMs")} ms, {Number(step, "candidates")} candidates{(notes.Length > 0 ? $". {notes}" : string.Empty)}");
                }
            }

            return CliExitCodes.Success;
        }));
        return command;
    }

    private static string? Score(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble().ToString("0.000", CultureInfo.InvariantCulture) : null;
    internal static bool Confirmed(CommandContext context, bool yes, string question)
    {
        if (yes)
        {
            return true;
        }

        if (!context.Environment.Interactive)
        {
            throw new CliException("Pass --yes to delete without a prompt.", CliExitCodes.Usage);
        }

        if (context.Output.Confirm(question))
        {
            return true;
        }

        context.Output.Message("Nothing was deleted.");
        return false;
    }

    internal static void Put(Dictionary<string, object?> body, string name, string? value)
    {
        if (value is { Length: > 0 })
        {
            body[name] = value;
        }
    }

    /// <summary>The items of a list: the array itself, or the <c>items</c> of a page.</summary>
    internal static IEnumerable<JsonElement> Items(JsonElement list) => list.ValueKind switch
    {
        JsonValueKind.Array => list.EnumerateArray(),
        JsonValueKind.Object when list.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array => items.EnumerateArray(),
        _ => [],
    };

    internal static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static string? Number(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetRawText() : null;

    /// <summary>The API's routes over the client's HTTP pipeline, which carries the credential, the workspace and the anti-forgery token.</summary>
    internal sealed class Api(ConnectedClient connected) : IDisposable
    {
#pragma warning disable CA2000 // The Api owns the connected client and disposes it with itself.
        public static Api Connect(CommandContext context) => new(context.Connect(context.SignedInProfile()));
#pragma warning restore CA2000

        /// <summary>The client underneath, for the convenience layer's streams.</summary>
        public PrismRag.Client.PrismRagClient Client => connected.Client;

        /// <summary>
        /// The id of a resource named by its id or by its name, from a list of them: an array, or a page with
        /// <c>items</c>. The name is matched without regard to case, and must name one resource.
        /// </summary>
        /// <param name="listPath">The list, such as <c>rag/v1/datasets?limit=200</c>.</param>
        /// <param name="named">The id or the name.</param>
        /// <param name="noun">The resource in a sentence, such as <c>agent</c>.</param>
        /// <param name="listCommand">The command that lists them, for the guidance.</param>
        /// <param name="nameProperty">The property that holds the name.</param>
        /// <param name="idProperty">The property that holds the id.</param>
        /// <param name="cancellationToken">Stops the request.</param>
        public async Task<string> IdOfAsync(string listPath, string named, string noun, string listCommand, CancellationToken cancellationToken, string nameProperty = "name", string idProperty = "id")
        {
            var list = await SendAsync(HttpMethod.Get, listPath, cancellationToken: cancellationToken);
            var items = Items(list).ToList();
            if (items.FirstOrDefault(item => Text(item, idProperty) == named) is { ValueKind: JsonValueKind.Object } byId)
            {
                return Text(byId, idProperty)!;
            }

            var byName = items.Where(item => string.Equals(Text(item, nameProperty), named, StringComparison.OrdinalIgnoreCase)).ToList();
            return byName.Count switch
            {
                1 => Text(byName[0], idProperty)!,
                0 => throw new CliException($"There is no {noun} '{named}' here; see {listCommand}."),
                _ => throw new CliException($"More than one {noun} is called '{named}'; name it by its id, as {listCommand} shows it."),
            };
        }

        /// <summary>Sends a request whose answer is a stream of server-sent events, and reads them to the end.</summary>
        public async IAsyncEnumerable<PrismRag.Client.ServerEvent> StreamAsync(HttpMethod method, string path, HttpContent? content, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = content };
            request.Headers.Accept.ParseAdd("text/event-stream");
            using var response = await connected.Client.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                await FailAsync(response, cancellationToken);
            }

            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using (stream)
            {
                await foreach (var item in new PrismRag.Client.ServerSentEventReader(stream).ReadAsync(cancellationToken))
                {
                    yield return item;
                }
            }
        }

        /// <summary>The id of a dataset named by its id or by its name.</summary>
        public async Task<string> DatasetIdAsync(string named, CancellationToken cancellationToken)
        {
            var page = await SendAsync(HttpMethod.Get, "rag/v1/datasets?limit=200", cancellationToken: cancellationToken);
            var datasets = page.GetProperty("items").EnumerateArray().ToList();
            var found = datasets.FirstOrDefault(dataset => Text(dataset, "id") == named);
            if (found.ValueKind == JsonValueKind.Undefined)
            {
                found = datasets.FirstOrDefault(dataset => string.Equals(Text(dataset, "name"), named, StringComparison.OrdinalIgnoreCase));
            }

            return Text(found, "id") ?? throw new CliException($"There is no dataset '{named}' in the current workspace; see prism-rag dataset list.");
        }

        public async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body = null, EntityTagHeaderValue? ifMatch = null, CancellationToken cancellationToken = default)
        {
            using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
            if (ifMatch is not null)
            {
                request.Headers.IfMatch.Add(ifMatch);
            }

            return (await ReadAsync(request, cancellationToken)).Body;
        }

        public async Task<(JsonElement Body, EntityTagHeaderValue? Tag)> SendWithTagAsync(HttpMethod method, string path, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            return await ReadAsync(request, cancellationToken);
        }

        public async Task<JsonElement> SendContentAsync(HttpMethod method, string path, HttpContent content, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = content };
            return (await ReadAsync(request, cancellationToken)).Body;
        }

        public async Task<byte[]> PostForBytesAsync(string path, object body, CancellationToken cancellationToken)
        {
            using var response = await connected.Client.Http.PostAsJsonAsync(new Uri(path, UriKind.Relative), body, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                await FailAsync(response, cancellationToken);
            }

            return await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }

        public async Task<long> DownloadAsync(string path, FileInfo target, CancellationToken cancellationToken)
        {
            using var response = await connected.Client.Http.GetAsync(new Uri(path, UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                await FailAsync(response, cancellationToken);
            }

            var file = target.Create();
            await using (file)
            {
                await response.Content.CopyToAsync(file, cancellationToken);
                return file.Length;
            }
        }

        public void Dispose() => connected.Dispose();

        private async Task<(JsonElement Body, EntityTagHeaderValue? Tag)> ReadAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var response = await connected.Client.Http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                await FailAsync(response, cancellationToken);
            }

            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            using var document = text.Length == 0 ? null : JsonDocument.Parse(text);
            return (document?.RootElement.Clone() ?? default, response.Headers.ETag);
        }

        // A refusal becomes the CLI's message: the problem's detail and code, with the guidance to sign in again for a 401.
        private static async Task FailAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            string? detail = null;
            string? code = null;
            try
            {
                using var problem = JsonDocument.Parse(text);
                detail = Text(problem.RootElement, "detail") ?? Text(problem.RootElement, "title");
                code = Text(problem.RootElement, "code");
            }
            catch (JsonException)
            {
                // Not a problem document: the status says enough.
            }

            var message = $"{detail ?? $"The request failed with {(int)response.StatusCode}."}{(code is null ? string.Empty : $" ({code})")}";
            throw response.StatusCode == HttpStatusCode.Unauthorized
                ? new CliException($"{message}{Environment.NewLine}Sign in again: prism-rag auth login", CliExitCodes.NotSignedIn)
                : new CliException(message);
        }
    }
}
