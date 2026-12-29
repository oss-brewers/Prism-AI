using System.CommandLine;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using YamlDotNet.RepresentationModel;
using Api = PrismRag.Cli.DatasetCommands.Api;

namespace PrismRag.Cli;

/// <summary>
/// <c>template</c>, <c>skill</c> and <c>dataset templates</c> (C4.9): templates written as files are validated, tested on
/// a sample, published, retired, compared, exported and imported; skills are pushed from a folder, shown and pulled; a
/// dataset's templates are set and its documents ingested again where their configuration changed.
/// </summary>
internal static class TemplateCommands
{
    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true };

    public static IEnumerable<Command> Build(CliEnvironment environment)
    {
        var template = new Command("template", "Write, validate, test, publish and share templates.");
        template.Add(List(environment));
        template.Add(Validate(environment));
        template.Add(Test(environment));
        template.Add(Publish(environment));
        template.Add(Retire(environment));
        template.Add(Export(environment));
        template.Add(Import(environment));
        template.Add(Diff(environment));
        yield return template;

        var skill = new Command("skill", "Push, show and pull skills.");
        skill.Add(ListSkills(environment));
        skill.Add(Push(environment));
        skill.Add(Show(environment));
        skill.Add(Pull(environment));
        yield return skill;
    }

    /// <summary><c>dataset templates</c> and <c>dataset reapply</c>, added to the <c>dataset</c> command.</summary>
    public static IEnumerable<Command> DatasetCommands(CliEnvironment environment)
    {
        var templates = new Command("templates", "Show or set the ingestion templates of a dataset.");
        templates.Add(ShowDatasetTemplates(environment));
        templates.Add(SetDatasetTemplates(environment));
        yield return templates;
        yield return Reapply(environment);
    }

    private static Argument<string> DatasetArgument() => new("dataset") { Description = "The dataset's id or name." };

    private static Command List(CliEnvironment environment)
    {
        var kind = new Option<string?>("--kind") { Description = "Only templates of this kind: ingestion, extraction, compilation, retrieval, ontology or profile." };
        var command = new Command("list", "List the tenant's templates and the built-in ones.") { kind };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var path = "rag/v1/templates" + (context.Parsed.GetValue(kind) is { } only ? "?kind=" + Uri.EscapeDataString(only) : string.Empty);
            var list = await api.SendAsync(HttpMethod.Get, path, cancellationToken: cancellationToken);
            context.Output.Rows(
                [.. list.EnumerateArray()],
                ("Kind", row => Text(row, "kind")),
                ("Name", row => Text(row, "name")),
                ("Latest", row => Number(row, "latestVersion")),
                ("Current", row => Number(row, "currentVersion")),
                ("Description", row => Text(row, "description")));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Validate(CliEnvironment environment)
    {
        var file = new Argument<FileInfo>("file") { Description = "The template, as YAML or JSON." };
        var command = new Command("validate", "Validate a template file as publishing would, and list what is found.") { file };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var document = await ReadDocumentAsync(context.Parsed.GetValue(file)!, cancellationToken);
            using var api = Api.Connect(context);
            var report = await api.SendAsync(HttpMethod.Post, "rag/v1/templates:validate", new { document }, cancellationToken: cancellationToken);
            var findings = report.GetProperty("findings").EnumerateArray().ToList();
            if (context.Output.Format == OutputFormat.Json)
            {
                context.Output.Result(report, string.Empty);
            }
            else if (findings.Count == 0)
            {
                context.Output.Message($"Valid; identity {Text(report, "identity")}.");
            }
            else
            {
                context.Output.Rows(findings, ("Severity", row => Text(row, "severity")), ("Code", row => Text(row, "code")), ("Where", row => Text(row, "pointer")), ("Message", row => Text(row, "message")));
            }

            return findings.Any(finding => Text(finding, "severity") == "error") ? CliExitCodes.Failed : CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Test(CliEnvironment environment)
    {
        var template = new Argument<string>("template") { Description = "A template file, or a reference such as supplier-contracts@3 with --kind." };
        var kind = new Option<string?>("--kind") { Description = "The kind of a referenced template." };
        var sample = new Option<FileInfo>("--sample") { Description = "The file to run the template on.", Required = true };
        var mediaType = new Option<string?>("--media-type") { Description = "The sample's media type; guessed from its extension when not given." };
        var stopAfter = new Option<string?>("--stop-after") { Description = "The last stage to run, such as chunk or extract." };
        var include = new Option<string[]>("--include") { Description = "Results to show: blocks, chunks, items, prompts.", AllowMultipleArgumentsPerToken = true };
        var command = new Command("test", "Run a template on a sample without touching a dataset, and show each stage.") { template, kind, sample, mediaType, stopAfter, include };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var named = context.Parsed.GetValue(template)!;
            object target = File.Exists(named)
                ? new { document = await ReadDocumentAsync(new FileInfo(named), cancellationToken), name = Path.GetFileNameWithoutExtension(named) }
                : new { reference = named, kind = context.Parsed.GetValue(kind) ?? throw new CliException("A referenced template is tested with --kind.") };
            var file = context.Parsed.GetValue(sample)!;
            var content = await File.ReadAllBytesAsync(file.FullName, cancellationToken);
            using var api = Api.Connect(context);
            var answer = await api.SendAsync(HttpMethod.Post, "rag/v1/templates:test", new
            {
                template = target,
                sample = new { content = Convert.ToBase64String(content), fileName = file.Name, mediaType = context.Parsed.GetValue(mediaType) ?? MediaTypeOf(file.Name) },
                stopAfter = context.Parsed.GetValue(stopAfter),
                include = context.Parsed.GetValue(include) ?? [],
            }, cancellationToken: cancellationToken);
            if (context.Output.Format == OutputFormat.Json)
            {
                context.Output.Result(answer, string.Empty);
            }
            else
            {
                var stages = answer.GetProperty("stages").EnumerateArray().ToList();
                context.Output.Rows(stages,
                    ("Stage", row => Text(row, "stage")),
                    ("Status", row => Text(row, "status")),
                    ("Ms", row => Number(row, "durationMs")),
                    ("Counters", row => row.TryGetProperty("counters", out var counters) && counters.ValueKind == JsonValueKind.Object ? string.Join(", ", counters.EnumerateObject().Select(counter => $"{counter.Name} {counter.Value}")) : string.Empty),
                    ("Warnings", row => row.TryGetProperty("warnings", out var warnings) && warnings.ValueKind == JsonValueKind.Array ? warnings.GetArrayLength().ToString(CultureInfo.InvariantCulture) : "0"),
                    ("Message", row => Text(row, "message")));
                foreach (var stage in stages.Where(stage => stage.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object))
                {
                    context.Output.Message($"{Text(stage, "stage")}:\n{JsonSerializer.Serialize(stage.GetProperty("result"), _indented)}");
                }
            }

            return answer.GetProperty("stages").EnumerateArray().Any(stage => Text(stage, "status") == "failed") ? CliExitCodes.Failed : CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Publish(CliEnvironment environment)
    {
        var file = new Argument<FileInfo>("file") { Description = "The template, as YAML or JSON." };
        var name = new Option<string?>("--name") { Description = "The template's name; the file's name without its extension when not given." };
        var notes = new Option<string?>("--notes") { Description = "Notes for the version." };
        var command = new Command("publish", "Save a template file as the draft and publish it; an unchanged template keeps its latest version.") { file, name, notes };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var source = context.Parsed.GetValue(file)!;
            var document = await ReadDocumentAsync(source, cancellationToken);
            var kind = document["kind"]?.GetValue<string>() ?? throw new CliException("The template names no kind.");
            var templateName = context.Parsed.GetValue(name) ?? Path.GetFileNameWithoutExtension(source.Name);
            var path = $"rag/v1/templates/{Uri.EscapeDataString(kind)}/{Uri.EscapeDataString(templateName)}";
            using var api = Api.Connect(context);
            string? baseHash = null;
            try
            {
                baseHash = Text(await api.SendAsync(HttpMethod.Get, path, cancellationToken: cancellationToken), "draftHash");
            }
            catch (CliException)
            {
                // A template saved for the first time has no draft to start from.
            }

            var draft = await api.SendAsync(HttpMethod.Put, path + "/draft", new { baseHash, document }, cancellationToken: cancellationToken);
            var published = await api.SendAsync(HttpMethod.Post, path + ":publish", new { draftHash = Text(draft, "draftHash"), notes = context.Parsed.GetValue(notes) }, cancellationToken: cancellationToken);
            context.Output.Result(published, published.GetProperty("unchanged").GetBoolean()
                ? $"{kind} {templateName} is unchanged: version {Number(published, "version")}."
                : $"Published {kind} {templateName} version {Number(published, "version")}, {Text(published, "identity")}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Retire(CliEnvironment environment)
    {
        var kind = new Argument<string>("kind") { Description = "The template's kind." };
        var name = new Argument<string>("name") { Description = "The template's name." };
        var version = new Argument<int>("version") { Description = "The version to retire." };
        var command = new Command("retire", "Retire a version: what pins it keeps it; nothing new may pin it.") { kind, name, version };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var retired = await api.SendAsync(HttpMethod.Post, $"rag/v1/templates/{Uri.EscapeDataString(context.Parsed.GetValue(kind)!)}/{Uri.EscapeDataString(context.Parsed.GetValue(name)!)}:retire", new { version = context.Parsed.GetValue(version) }, cancellationToken: cancellationToken);
            context.Output.Result(retired, $"Retired version {context.Parsed.GetValue(version)}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Export(CliEnvironment environment)
    {
        var templates = new Argument<string[]>("templates") { Description = "Templates as kind/name or kind/name@version.", Arity = ArgumentArity.OneOrMore };
        var output = new Option<FileInfo>("--out") { Description = "The archive to write.", Required = true };
        var command = new Command("export", "Write templates, with the tenant templates and skills they name, to one archive.") { templates, output };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var items = context.Parsed.GetValue(templates)!.Select(entry =>
            {
                var parts = entry.Split('/', 2);
                if (parts.Length != 2)
                {
                    throw new CliException($"'{entry}' is not kind/name or kind/name@version.");
                }

                var at = parts[1].AsSpan().LastIndexOf('@');
                return at < 0
                    ? new { kind = parts[0], name = parts[1], version = (int?)null }
                    : new { kind = parts[0], name = parts[1][..at], version = (int?)int.Parse(parts[1][(at + 1)..], CultureInfo.InvariantCulture) };
            }).ToList();
            using var api = Api.Connect(context);
            var target = context.Parsed.GetValue(output)!;
            var bytes = await api.PostForBytesAsync("rag/v1/templates:export", new { templates = items }, cancellationToken);
            await File.WriteAllBytesAsync(target.FullName, bytes, cancellationToken);
            context.Output.Message($"Wrote {target.FullName} ({bytes.Length:N0} bytes).");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Import(CliEnvironment environment)
    {
        var archive = new Argument<FileInfo>("archive") { Description = "An archive written by template export." };
        var command = new Command("import", "Import an archive's skills and templates, and report what each came to.") { archive };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var content = new ByteArrayContent(await File.ReadAllBytesAsync(context.Parsed.GetValue(archive)!.FullName, cancellationToken));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            using var api = Api.Connect(context);
            var report = await api.SendContentAsync(HttpMethod.Post, "rag/v1/templates:import", content, cancellationToken);
            if (context.Output.Format == OutputFormat.Json)
            {
                context.Output.Result(report, string.Empty);
                return CliExitCodes.Success;
            }

            var rows = report.GetProperty("skills").EnumerateArray().Concat(report.GetProperty("templates").EnumerateArray()).ToList();
            context.Output.Rows(rows,
                ("Kind", row => Text(row, "kind") ?? "skill"),
                ("Name", row => Text(row, "name")),
                ("Outcome", row => Text(row, "outcome")),
                ("Version", row => Text(row, "version")),
                ("Message", row => Text(row, "message")));
            return rows.Any(row => Text(row, "outcome") == "unresolved") ? CliExitCodes.Failed : CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Diff(CliEnvironment environment)
    {
        var kind = new Argument<string>("kind") { Description = "The template's kind." };
        var name = new Argument<string>("name") { Description = "The template's name." };
        var from = new Argument<int>("from") { Description = "The older version." };
        var to = new Argument<int>("to") { Description = "The newer version." };
        var command = new Command("diff", "Compare two versions of a template, resolved, line by line.") { kind, name, from, to };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var path = $"rag/v1/templates/{Uri.EscapeDataString(context.Parsed.GetValue(kind)!)}/{(context.Parsed.GetValue(name)!.StartsWith("builtin/", StringComparison.Ordinal) ? "builtin/" + Uri.EscapeDataString(context.Parsed.GetValue(name)!["builtin/".Length..]) : Uri.EscapeDataString(context.Parsed.GetValue(name)!))}/versions/";
            using var api = Api.Connect(context);
            var older = await api.SendAsync(HttpMethod.Get, path + context.Parsed.GetValue(from), cancellationToken: cancellationToken);
            var newer = await api.SendAsync(HttpMethod.Get, path + context.Parsed.GetValue(to), cancellationToken: cancellationToken);
            var lines = LineDiff(Lines(older.GetProperty("document")), Lines(newer.GetProperty("document")));
            context.Output.Message(lines.Count == 0 ? "The versions are the same." : string.Join('\n', lines));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command ListSkills(CliEnvironment environment)
    {
        var query = new Option<string?>("--query") { Description = "Words to find in the skills' names and descriptions." };
        var command = new Command("list", "List the tenant's skills and the built-in ones.") { query };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var list = await api.SendAsync(HttpMethod.Get, "rag/v1/skills" + (context.Parsed.GetValue(query) is { } q ? "?q=" + Uri.EscapeDataString(q) : string.Empty), cancellationToken: cancellationToken);
            context.Output.Rows([.. list.GetProperty("items").EnumerateArray()],
                ("Name", row => Text(row, "name")),
                ("Latest", row => Text(row, "latestVersion")),
                ("Built in", row => row.TryGetProperty("builtin", out var builtIn) && builtIn.ValueKind == JsonValueKind.True ? "yes" : "no"),
                ("Description", row => Text(row, "description")));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Push(CliEnvironment environment)
    {
        var folder = new Argument<DirectoryInfo>("folder") { Description = "The skill's folder, with its SKILL.md." };
        var name = new Option<string?>("--name") { Description = "The skill's name; the folder's name when not given." };
        var label = new Option<string?>("--label") { Description = "A label for the version." };
        var command = new Command("push", "Put a version of a skill from a folder; the same files give the same version.") { folder, name, label };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var source = context.Parsed.GetValue(folder)!;
            if (!File.Exists(Path.Combine(source.FullName, "SKILL.md")))
            {
                throw new CliException($"{source.FullName} has no SKILL.md.");
            }

            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var file in source.EnumerateFiles("*", SearchOption.AllDirectories).OrderBy(file => file.FullName, StringComparer.Ordinal))
                {
                    var entry = zip.CreateEntry(Path.GetRelativePath(source.FullName, file.FullName).Replace('\\', '/'));
                    await using var target = await entry.OpenAsync(cancellationToken);
                    await using var read = file.OpenRead();
                    await read.CopyToAsync(target, cancellationToken);
                }
            }

            using var content = new ByteArrayContent(buffer.ToArray());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            var skillName = context.Parsed.GetValue(name) ?? source.Name;
            var query = context.Parsed.GetValue(label) is { } text ? "?label=" + Uri.EscapeDataString(text) : string.Empty;
            using var api = Api.Connect(context);
            var put = await api.SendContentAsync(HttpMethod.Put, $"rag/v1/skills/{Uri.EscapeDataString(skillName)}/versions{query}", content, cancellationToken);
            context.Output.Result(put, put.GetProperty("created").GetBoolean() ? $"Pushed {skillName} {Text(put, "version")}." : $"{skillName} already has these files: {Text(put, "version")}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Show(CliEnvironment environment)
    {
        var name = new Argument<string>("name") { Description = "The skill's name." };
        var version = new Option<string?>("--version") { Description = "The version; the latest when not given." };
        var command = new Command("show", "Show a skill version's front matter and files.") { name, version };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var (path, _) = await SkillPathAsync(api, context.Parsed.GetValue(name)!, context.Parsed.GetValue(version), cancellationToken);
            var shown = await api.SendAsync(HttpMethod.Get, path, cancellationToken: cancellationToken);
            if (context.Output.Format == OutputFormat.Json)
            {
                context.Output.Result(shown, string.Empty);
            }
            else
            {
                context.Output.Message($"{Text(shown, "name")} {Text(shown, "version")} ({Number(shown, "instructionsTokens")} tokens of instructions)");
                context.Output.Rows([.. shown.GetProperty("files").EnumerateArray()], ("Path", row => Text(row, "path")), ("Role", row => Text(row, "role")), ("Bytes", row => Number(row, "sizeBytes")));
            }

            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Pull(CliEnvironment environment)
    {
        var name = new Argument<string>("name") { Description = "The skill's name." };
        var version = new Option<string?>("--version") { Description = "The version; the latest when not given." };
        var output = new Option<DirectoryInfo>("--out") { Description = "The folder to write the files to.", Required = true };
        var command = new Command("pull", "Write a skill version's files to a folder.") { name, version, output };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var (path, _) = await SkillPathAsync(api, context.Parsed.GetValue(name)!, context.Parsed.GetValue(version), cancellationToken);
            var shown = await api.SendAsync(HttpMethod.Get, path, cancellationToken: cancellationToken);
            var target = context.Parsed.GetValue(output)!;
            var root = Path.GetFullPath(target.FullName);
            foreach (var file in shown.GetProperty("files").EnumerateArray())
            {
                var relative = Text(file, "path")!;
                var local = Path.GetFullPath(Path.Combine(root, relative));
                if (!local.StartsWith(root, StringComparison.Ordinal))
                {
                    throw new CliException($"The skill names a file outside its folder: {relative}.");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                await api.DownloadAsync($"{path}/files/{relative}", new FileInfo(local), cancellationToken);
            }

            context.Output.Message($"Wrote {shown.GetProperty("files").GetArrayLength()} files to {root}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command ShowDatasetTemplates(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var command = new Command("show", "Show the ingestion templates a dataset's documents are matched against, in order.") { dataset };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            var pins = await api.SendAsync(HttpMethod.Get, $"rag/v1/datasets/{id}/templates", cancellationToken: cancellationToken);
            context.Output.Rows([.. pins.GetProperty("pins").EnumerateArray()], ("Position", row => Number(row, "position")), ("Name", row => Text(row, "name")), ("Version", row => Number(row, "version")), ("Identity", row => Text(row, "identity")));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command SetDatasetTemplates(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var templates = new Argument<string[]>("templates") { Description = "Ingestion template references, in the order documents are matched.", Arity = ArgumentArity.OneOrMore };
        var command = new Command("set", "Set the ingestion templates of a dataset, and report how many documents they change.") { dataset, templates };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            var set = await api.SendAsync(HttpMethod.Put, $"rag/v1/datasets/{id}/templates", new { templates = context.Parsed.GetValue(templates) }, cancellationToken: cancellationToken);
            context.Output.Result(set, $"Set {set.GetProperty("pins").GetArrayLength()} templates; {Number(set, "affectedDocuments")} documents ingest differently now (see prism-rag dataset reapply).");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Reapply(CliEnvironment environment)
    {
        var dataset = DatasetArgument();
        var dryRun = new Option<bool>("--dry-run") { Description = "Only count the documents whose configuration changed." };
        var command = new Command("reapply", "Ingest again the documents whose configuration changed since their last run.") { dataset, dryRun };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            var answer = await api.SendAsync(HttpMethod.Post, $"rag/v1/datasets/{id}/documents:reapply", new { dryRun = context.Parsed.GetValue(dryRun) }, cancellationToken: cancellationToken);
            var changed = answer.GetProperty("changed").GetArrayLength();
            context.Output.Result(answer, context.Parsed.GetValue(dryRun)
                ? $"{changed} documents would be ingested again; {Number(answer, "unchanged")} are unchanged."
                : $"Started {answer.GetProperty("runs").GetArrayLength()} runs for {changed} changed documents; {Number(answer, "unchanged")} are unchanged.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    // A skill version's route: the named version, or the latest the list gives.
    private static async Task<(string Path, string Version)> SkillPathAsync(Api api, string name, string? version, CancellationToken cancellationToken)
    {
        var builtIn = name.StartsWith("builtin/", StringComparison.Ordinal);
        var bare = builtIn ? name["builtin/".Length..] : name;
        if (version is null)
        {
            var list = await api.SendAsync(HttpMethod.Get, "rag/v1/skills?q=" + Uri.EscapeDataString(bare), cancellationToken: cancellationToken);
            version = list.GetProperty("items").EnumerateArray().Where(item => Text(item, "name") == name).Select(item => Text(item, "latestVersion")).FirstOrDefault()
                ?? throw new CliException($"There is no skill '{name}'; see prism-rag skill list.");
        }

        return ($"rag/v1/skills/{(builtIn ? "builtin/" : string.Empty)}{Uri.EscapeDataString(bare)}/versions/{Uri.EscapeDataString(version)}", version);
    }

    /// <summary>A template file's document: YAML or JSON, as JSON.</summary>
    internal static async Task<JsonObject> ReadDocumentAsync(FileInfo file, CancellationToken cancellationToken)
    {
        if (!file.Exists)
        {
            throw new CliException($"There is no file {file.FullName}.");
        }

        var text = await File.ReadAllTextAsync(file.FullName, cancellationToken);
        var node = file.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase) ? JsonNode.Parse(text) : FromYaml(text);
        return node as JsonObject ?? throw new CliException($"{file.Name} does not hold a template: its top level is not a mapping.");
    }

    /// <summary>A YAML document as JSON: mappings, sequences, and scalars typed as YAML 1.2's core schema types plain ones.</summary>
    internal static JsonNode? FromYaml(string text)
    {
        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(text));
        }
        catch (YamlDotNet.Core.YamlException exception)
        {
            throw new CliException($"The template is not YAML: {exception.Message}");
        }

        return stream.Documents.Count == 0 ? null : Convert(stream.Documents[0].RootNode);

        static JsonNode? Convert(YamlNode node) => node switch
        {
            YamlMappingNode mapping => new JsonObject(mapping.Children.Select(pair => KeyValuePair.Create(((YamlScalarNode)pair.Key).Value ?? string.Empty, Convert(pair.Value)))),
            YamlSequenceNode sequence => new JsonArray([.. sequence.Children.Select(Convert)]),
            YamlScalarNode scalar => Scalar(scalar),
            _ => null,
        };

        static JsonNode? Scalar(YamlScalarNode scalar)
        {
            var value = scalar.Value ?? string.Empty;
            if (scalar.Style is not YamlDotNet.Core.ScalarStyle.Plain)
            {
                return JsonValue.Create(value);
            }

            return value switch
            {
                "" or "~" or "null" or "Null" or "NULL" => null,
                "true" or "True" or "TRUE" => JsonValue.Create(true),
                "false" or "False" or "FALSE" => JsonValue.Create(false),
                _ when long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole) => JsonValue.Create(whole),
                _ when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && value.Any(char.IsDigit) => JsonValue.Create(number),
                _ => JsonValue.Create(value),
            };
        }
    }

    /// <summary>The lines that differ between two lists, as a unified listing of removed (-) and added (+) lines.</summary>
    internal static List<string> LineDiff(IReadOnlyList<string> older, IReadOnlyList<string> newer)
    {
        // The longest common subsequence, then a walk that writes what is not in it.
        var lengths = new int[older.Count + 1][];
        for (var row = 0; row <= older.Count; row++)
        {
            lengths[row] = new int[newer.Count + 1];
        }

        for (var i = older.Count - 1; i >= 0; i--)
        {
            for (var j = newer.Count - 1; j >= 0; j--)
            {
                lengths[i][j] = older[i] == newer[j] ? lengths[i + 1][j + 1] + 1 : Math.Max(lengths[i + 1][j], lengths[i][j + 1]);
            }
        }

        var lines = new List<string>();
        int a = 0, b = 0;
        while (a < older.Count || b < newer.Count)
        {
            if (a < older.Count && b < newer.Count && older[a] == newer[b])
            {
                a++;
                b++;
            }
            else if (b < newer.Count && (a == older.Count || lengths[a][b + 1] >= lengths[a + 1][b]))
            {
                lines.Add("+ " + newer[b++]);
            }
            else
            {
                lines.Add("- " + older[a++]);
            }
        }

        return lines;
    }

    private static List<string> Lines(JsonElement document) =>
        [.. JsonSerializer.Serialize(document, _indented).Split('\n').Select(line => line.TrimEnd('\r'))];

    private static string MediaTypeOf(string fileName) => Path.GetExtension(fileName).ToUpperInvariant() switch
    {
        ".TXT" => "text/plain",
        ".MD" => "text/markdown",
        ".HTML" or ".HTM" => "text/html",
        ".CSV" => "text/csv",
        ".JSON" => "application/json",
        ".PDF" => "application/pdf",
        ".DOCX" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".XLSX" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".PPTX" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        ".EML" => "message/rfc822",
        ".PNG" => "image/png",
        ".JPG" or ".JPEG" => "image/jpeg",
        _ => "application/octet-stream",
    };

    private static string? Text(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Number(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetRawText() : string.Empty;
}
