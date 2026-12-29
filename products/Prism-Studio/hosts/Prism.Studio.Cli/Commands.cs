using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using Prism.Studio.Client;

namespace Prism.Studio.Cli;

/// <summary>The commands that call a deployment: <c>login</c>, <c>solution export</c> and <c>import</c>, <c>design validate</c> and <c>publish</c>,
/// <c>flow export</c>, <c>release create</c>, <c>app set-live</c> and <c>eval run</c>.</summary>
internal static class Commands
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static Command Login(CliEnvironment environment)
    {
        var keyFromInput = new Option<bool>("--api-key-stdin") { Description = $"Read the key from standard input; {CliEnvironment.KeyVariable} when not given." };
        var command = new Command("login", "Keep a deployment, a workspace and a key in the profile, once the deployment accepts them.") { keyFromInput };
        command.SetAction(CommandTree.Run(environment, async (context, ct) =>
        {
            var profile = context.ProfileOrNew();
            profile.Server = context.Parsed.GetValue(CommandTree.ServerOption) ?? profile.Server
                ?? throw new CliException("Give the deployment's address with --server.", CliExitCodes.Usage);
            profile.Workspace = context.Parsed.GetValue(CommandTree.WorkspaceOption) ?? profile.Workspace
                ?? throw new CliException("Give the workspace with --workspace.", CliExitCodes.Usage);
            profile.ApiKey = context.Parsed.GetValue(keyFromInput) ? context.ReadSecret("key", "--api-key-stdin")
                : environment.Variable(CliEnvironment.KeyVariable) ?? throw new CliException($"Pass the key on standard input with --api-key-stdin, or set {CliEnvironment.KeyVariable}.", CliExitCodes.Usage);
            using (var client = StudioClient.Create(new StudioClientOptions { BaseAddress = profile.Server, ApiKey = profile.ApiKey, Workspace = profile.Workspace, Transport = environment.Transport?.Invoke() }))
            {
                try
                {
                    await client.SendJsonAsync(HttpMethod.Get, client.WorkspacePath("solutions?limit=1"), null, ct);
                }
                catch (StudioApiException refused) when ((int)refused.Status is 401 or 403 or 404)
                {
                    throw new CliException($"{profile.Server} did not accept the key for the workspace '{profile.Workspace}': {refused.Describe()}", CliExitCodes.NotSignedIn);
                }
            }

            context.Save();
            context.Output.Result(new { profile = context.ProfileName, server = profile.Server, workspace = profile.Workspace }, $"Calling {profile.Server} in the workspace '{profile.Workspace}'.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    public static Command Solution(CliEnvironment environment)
    {
        var solution = new Command("solution", "Move a solution between workspaces and deployments as a file.");

        var slug = new Argument<string>("solution") { Description = "The solution's slug." };
        var designs = new Option<string[]>("--design") { Description = "A design to export; every design of the solution when none is given.", AllowMultipleArgumentsPerToken = false };
        var file = new Option<string?>("--file", "-f") { Description = "Where to write the package; the file name the deployment gives, here, when not given." };
        var export = new Command("export", "Export a solution as a package: its designs' drafts, the catalogue items they use without any secret, and what a target needs.") { slug, designs, file };
        export.SetAction(CommandTree.Run(environment, async (context, ct) =>
        {
            using var client = context.Connect();
            var chosen = context.Parsed.GetValue(designs) ?? [];
            var operation = await client.SendJsonAsync(HttpMethod.Post, client.WorkspacePath($"solutions/{Uri.EscapeDataString(context.Parsed.GetValue(slug)!)}:export"),
                chosen.Length > 0 ? new { designs = chosen } : new { }, ct);
            var result = operation.GetProperty("result");
            var path = environment.PathOf(context.Parsed.GetValue(file) ?? result.GetProperty("fileName").GetString()!);
            var bytes = Convert.FromBase64String(result.GetProperty("blob").GetString()!);
            await File.WriteAllBytesAsync(path, bytes, ct);
            var requires = result.GetProperty("requires");
            context.Output.Result(new { file = path, sizeBytes = bytes.Length, requires }, $"Wrote {path} ({bytes.Length:N0} bytes).", $"It needs: {Describe(requires)}");
            return CliExitCodes.Success;
        }));

        var package = new Argument<string>("file") { Description = "The package." };
        var maps = new Option<string[]>("--map", "-m")
        {
            Description = "A name the package uses, mapped to the target's: model.<target>=<target>, credential.<name>=<name> or binding.<slug>=<slug>. Repeat for each.",
        };
        var mapFile = new Option<string?>("--map-file") { Description = "A JSON file of the mapping: { \"models\": {…}, \"credentials\": {…}, \"bindings\": {…} }." };
        var target = new Option<string?>("--solution") { Description = "The slug the imported solution gets; the package's when not given." };
        var name = new Option<string?>("--name") { Description = "The name the imported solution gets; the package's when not given." };
        var import = new Command("import", "Import a solution's package as drafts, with what the package names mapped to what the workspace has.") { package, maps, mapFile, target, name };
        import.SetAction(CommandTree.Run(environment, async (context, ct) =>
        {
            var path = environment.PathOf(context.Parsed.GetValue(package)!);
            if (!File.Exists(path))
            {
                throw new CliException($"There is no file {path}.", CliExitCodes.Usage);
            }

            var mapping = await MappingAsync(environment, context.Parsed.GetValue(maps) ?? [], context.Parsed.GetValue(mapFile), ct);
            using var client = context.Connect();
            var operation = await client.SendJsonAsync(HttpMethod.Post, client.WorkspacePath("solutions:import"), new
            {
                blob = Convert.ToBase64String(await File.ReadAllBytesAsync(path, ct)),
                mapping,
                solution = context.Parsed.GetValue(target),
                name = context.Parsed.GetValue(name),
            }, ct);
            var result = operation.GetProperty("result");
            context.Output.Result(result, $"Imported the solution '{result.GetProperty("solution").GetString()}' with {result.GetProperty("designs").GetArrayLength()} designs as drafts.");
            return CliExitCodes.Success;
        }));

        solution.Add(export);
        solution.Add(import);
        return solution;
    }

    public static Command Design(CliEnvironment environment)
    {
        var design = new Command("design", "Validate and publish a design.");
        var path = new Argument<string>("design") { Description = "The design, as <solution>/<design>." };
        var strict = new Option<bool>("--warnings-as-errors") { Description = "Fail on a warning as on an error." };
        var validate = new Command("validate", "Validate a design's draft; the exit code is 4 when it has an error (or a warning, with --warnings-as-errors).") { path, strict };
        validate.SetAction(CommandTree.Run(environment, async (context, ct) =>
        {
            var (solution, slug) = Split(context.Parsed.GetValue(path)!);
            using var client = context.Connect();
            var result = await client.SendJsonAsync(HttpMethod.Post, client.WorkspacePath($"solutions/{solution}/designs/{slug}/draft:validate"), new { }, ct);
            var counts = result.GetProperty("counts");
            var (errors, warnings) = (counts.GetProperty("error").GetInt32(), counts.GetProperty("warning").GetInt32());
            var lines = new List<string> { $"{solution}/{slug}: {errors} errors, {warnings} warnings." };
            lines.AddRange(result.GetProperty("findings").EnumerateArray().Select(f =>
                $"  {Text(f, "severity")} {Text(f, "code")}{(Text(f, "nodeId") is { } node ? $" at {node}" : string.Empty)}: {Text(f, "message")}"));
            context.Output.Result(result, [.. lines]);
            return errors > 0 || (warnings > 0 && context.Parsed.GetValue(strict)) ? CliExitCodes.Rejected : CliExitCodes.Success;
        }));

        var notes = new Option<string?>("--notes") { Description = "What the version brings." };
        var publish = new Command("publish", "Publish a design's draft as its next version.") { path, notes };
        publish.SetAction(CommandTree.Run(environment, async (context, ct) =>
        {
            var (solution, slug) = Split(context.Parsed.GetValue(path)!);
            using var client = context.Connect();
            var hash = await DraftHashAsync(client, solution, slug, ct);
            var version = await client.SendJsonAsync(HttpMethod.Post, client.WorkspacePath($"solutions/{solution}/designs/{slug}:publish"),
                new { draftHash = hash, notes = context.Parsed.GetValue(notes) }, ct);
            context.Output.Result(version, $"Published {solution}/{slug} as version {Number(version)}.");
            return CliExitCodes.Success;
        }));

        design.Add(validate);
        design.Add(publish);
        return design;
    }

    public static Command Flow(CliEnvironment environment)
    {
        var flow = new Command("flow", "Flows.");
        var path = new Argument<string>("design") { Description = "The flow, as <solution>/<design>." };
        var format = new Option<string>("--format") { Description = "The format to write: prism-workflow, a Prism AI Workflow document.", DefaultValueFactory = _ => "prism-workflow" };
        format.AcceptOnlyFromAmong("prism-workflow");
        var version = new Option<int?>("--version") { Description = "The version to export; the draft when not given." };
        var file = new Option<string?>("--file", "-f") { Description = "Where to write the document; <design>.workflow.json, here, when not given." };
        var export = new Command("export", "Write a flow as a Prism AI Workflow document where it uses only what that format expresses; otherwise list the nodes that prevent it, with exit code 4.")
        {
            path, format, version, file,
        };
        export.SetAction(CommandTree.Run(environment, async (context, ct) =>
        {
            var (solution, slug) = Split(context.Parsed.GetValue(path)!);
            using var client = context.Connect();
            var number = context.Parsed.GetValue(version);
            var result = await client.SendJsonAsync(HttpMethod.Post, client.WorkspacePath($"solutions/{solution}/designs/{slug}:export-workflow"),
                number is { } n ? new { version = n } : new { }, ct);
            if (!result.TryGetProperty("exportable", out var exportable) || exportable.ValueKind != JsonValueKind.True)
            {
                var lines = new List<string> { $"{Uri.UnescapeDataString(solution)}/{Uri.UnescapeDataString(slug)} cannot be written as a Prism AI Workflow document:" };
                lines.AddRange(result.GetProperty("blockers").EnumerateArray().Select(b => $"  {(Text(b, "node") is { } node ? node + ": " : string.Empty)}{Text(b, "reason")}"));
                context.Output.Result(result, [.. lines]);
                return CliExitCodes.Rejected;
            }

            var target = environment.PathOf(context.Parsed.GetValue(file) ?? Text(result, "fileName")!);
            var document = result.GetProperty("document");
            await File.WriteAllTextAsync(target, JsonSerializer.Serialize(document, Indented).ReplaceLineEndings("\n") + "\n", ct);
            context.Output.Result(new { file = target, version = Text(result, "version") }, $"Wrote {target} ({Text(result, "version")}).");
            return CliExitCodes.Success;
        }));
        flow.Add(export);
        return flow;
    }

    public static Command Release(CliEnvironment environment)
    {
        var release = new Command("release", "Publish several designs of a solution together.");
        var solution = new Argument<string>("solution") { Description = "The solution's slug." };
        var designs = new Option<string[]>("--design") { Description = "A design to publish; repeat for each.", Required = true };
        var notes = new Option<string?>("--notes") { Description = "What the release brings." };
        var create = new Command("create", "Publish the designs named in one release, each at its draft, in the order they name each other.") { solution, designs, notes };
        create.SetAction(CommandTree.Run(environment, async (context, ct) =>
        {
            var slug = context.Parsed.GetValue(solution)!;
            using var client = context.Connect();
            var items = new List<object>();
            foreach (var design in context.Parsed.GetValue(designs)!)
            {
                items.Add(new { design, draftHash = await DraftHashAsync(client, slug, design, ct) });
            }

            var view = await client.SendJsonAsync(HttpMethod.Post, client.WorkspacePath($"solutions/{Uri.EscapeDataString(slug)}/releases"), new { designs = items, notes = context.Parsed.GetValue(notes) }, ct);
            var count = view.TryGetProperty("publications", out var publications) ? publications.GetArrayLength() : 0;
            context.Output.Result(view, $"Released {count} designs of '{slug}'{(view.TryGetProperty("number", out var n) && n.ValueKind == JsonValueKind.Number ? $" as release {n.GetInt32()}" : string.Empty)}.");
            return CliExitCodes.Success;
        }));
        release.Add(create);
        return release;
    }

    public static Command App(CliEnvironment environment)
    {
        var app = new Command("app", "Apps.");
        var slug = new Argument<string>("app") { Description = "The app's slug." };
        var version = new Option<int>("--version") { Description = "The version of the app's design to make live.", Required = true };
        var reason = new Option<string?>("--reason") { Description = "Why, for the history and the audit trail." };
        var setLive = new Command("set-live", "Make a version of the app's design live.") { slug, version, reason };
        setLive.SetAction(CommandTree.Run(environment, async (context, ct) =>
        {
            using var client = context.Connect();
            var name = context.Parsed.GetValue(slug)!;
            var number = context.Parsed.GetValue(version);
            var view = await client.SendJsonAsync(HttpMethod.Put, client.WorkspacePath($"apps/{Uri.EscapeDataString(name)}/live"), new { version = number, reason = context.Parsed.GetValue(reason) ?? "Set live from the command line." }, ct);
            context.Output.Result(view, $"The app '{name}' runs version {number}.");
            return CliExitCodes.Success;
        }));
        app.Add(setLive);
        return app;
    }

    public static Command Eval(CliEnvironment environment)
    {
        var eval = new Command("eval", "Evaluation.");
        var set = new Argument<string>("set") { Description = "The evaluation set." };
        var version = new Option<int>("--version") { Description = "The version of the set's design to evaluate.", Required = true };
        var wait = new Option<bool>("--wait") { Description = "Wait for the result; the exit code is 0 when it passes and 4 when it does not." };
        var timeout = new Option<int>("--timeout") { Description = "How long to wait, in seconds.", DefaultValueFactory = _ => 1800 };
        var run = new Command("run", "Run an evaluation set against a version.") { set, version, wait, timeout };
        run.SetAction(CommandTree.Run(environment, async (context, ct) =>
        {
            using var client = context.Connect();
            var setSlug = Uri.EscapeDataString(context.Parsed.GetValue(set)!);
            var started = await client.SendJsonAsync(HttpMethod.Post, client.WorkspacePath($"evaluation-sets/{setSlug}/runs"), new { version = context.Parsed.GetValue(version) }, ct);
            if (!context.Parsed.GetValue(wait))
            {
                context.Output.Result(started, $"Started the evaluation run {Text(started, "id")}.");
                return CliExitCodes.Success;
            }

            var id = Text(started, "id") ?? throw new CliException("The deployment answered an evaluation run without an id.");
            var deadline = environment.Time.GetUtcNow().AddSeconds(context.Parsed.GetValue(timeout));
            var current = started;
            // A run ends passed or failed against the set's threshold (T11.5), or cancelled.
            while (Text(current, "state") is not ("passed" or "failed" or "cancelled"))
            {
                if (environment.Time.GetUtcNow() > deadline)
                {
                    throw new CliException($"The evaluation run {id} did not finish within {context.Parsed.GetValue(timeout)} seconds.");
                }

                await Task.Delay(environment.PollInterval, environment.Time, ct);
                current = await client.SendJsonAsync(HttpMethod.Get, client.WorkspacePath($"evaluation-sets/{setSlug}/runs/{Uri.EscapeDataString(id)}"), null, ct);
            }

            var failed = current.TryGetProperty("failed", out var f) && f.TryGetInt32(out var count) ? count : 0;
            var state = Text(current, "state");
            var passed = state == "passed";
            context.Output.Result(current, $"Evaluation run {id}: {state}, {Int(current, "passed")} passed, {failed} failed of {Int(current, "total")}; {(passed ? "it passes" : "it does not pass")}.");
            return state == "cancelled" ? CliExitCodes.Failed : passed ? CliExitCodes.Success : CliExitCodes.Rejected;
        }));
        eval.Add(run);
        return eval;
    }

    internal static async Task<object> MappingAsync(CliEnvironment environment, string[] maps, string? file, CancellationToken ct)
    {
        var models = new Dictionary<string, string>(StringComparer.Ordinal);
        var credentials = new Dictionary<string, string>(StringComparer.Ordinal);
        var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
        if (file is not null)
        {
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(environment.PathOf(file), ct));
            foreach (var (property, into) in new[] { ("models", models), ("credentials", credentials), ("bindings", bindings) })
            {
                if (document.RootElement.TryGetProperty(property, out var section) && section.ValueKind == JsonValueKind.Object)
                {
                    foreach (var entry in section.EnumerateObject())
                    {
                        into[entry.Name] = entry.Value.GetString() ?? string.Empty;
                    }
                }
            }
        }

        foreach (var map in maps)
        {
            var dot = map.IndexOf('.', StringComparison.Ordinal);
            var equals = map.IndexOf('=', StringComparison.Ordinal);
            if (dot <= 0 || equals <= dot + 1 || equals == map.Length - 1)
            {
                throw new CliException($"'{map}' is not a mapping: write model.<target>=<target>, credential.<name>=<name> or binding.<slug>=<slug>.", CliExitCodes.Usage);
            }

            var into = map[..dot] switch
            {
                "model" => models,
                "credential" => credentials,
                "binding" => bindings,
                var kind => throw new CliException($"'{kind}' is not a kind a mapping knows: model, credential or binding.", CliExitCodes.Usage),
            };
            into[map[(dot + 1)..equals]] = map[(equals + 1)..];
        }

        return new { models, credentials, bindings };
    }

    private static async Task<string> DraftHashAsync(StudioClient client, string solution, string design, CancellationToken ct) =>
        Text(await client.SendJsonAsync(HttpMethod.Get, client.WorkspacePath($"solutions/{Uri.EscapeDataString(solution)}/designs/{Uri.EscapeDataString(design)}/draft"), null, ct), "documentHash")
        ?? throw new CliException($"The design {solution}/{design} has no draft.");

    private static (string Solution, string Design) Split(string path) =>
        path.Split('/') is [var solution, var design] && solution.Length > 0 && design.Length > 0
            ? (Uri.EscapeDataString(solution), Uri.EscapeDataString(design))
            : throw new CliException($"'{path}' is not a design: write <solution>/<design>.", CliExitCodes.Usage);

    private static string Describe(JsonElement requires)
    {
        var parts = requires.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() > 0)
            .Select(p => $"{p.Name} {string.Join(", ", p.Value.EnumerateArray().Select(v => v.GetString()))}").ToList();
        return parts.Count == 0 ? "nothing of the target." : string.Join("; ", parts) + ".";
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Int(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number.ToString(CultureInfo.InvariantCulture) : "?";

    private static string Number(JsonElement version) =>
        version.TryGetProperty("version", out var inner) && inner.ValueKind == JsonValueKind.Object ? Int(inner, "number") : Int(version, "number");
}
