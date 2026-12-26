using System.CommandLine;
using PrismRag.Plugins.Parsing.Layout.Onnx;

namespace PrismRag.Cli;

/// <summary>
/// <c>admin models install|list|verify</c> (WP-5.2, design document 05, section 6.3): the layout model packs in a models folder
/// of this machine, which the parser host of a deployment reads (<c>Prism:Rag:Plugins:Catalogue:layout.onnx:ModelsDirectory</c>).
/// </summary>
internal static class ModelPackCommands
{
    /// <summary>The variable that names the models folder when <c>--dir</c> is not given.</summary>
    public const string DirectoryVariable = "PRISM_RAG_MODELS_DIR";

    public static Command Build(CliEnvironment environment)
    {
        var models = new Command("models", "The layout model packs of this machine: install one, list them, verify their checksums.");
        models.Add(Install(environment));
        models.Add(List(environment));
        models.Add(Verify(environment));
        return models;
    }

    private static Option<string?> DirectoryOption() => new("--dir") { Description = $"The models folder; {DirectoryVariable}, or ./models, when not given." };

    private static string DirectoryOf(CommandContext context, Option<string?> option) =>
        Path.GetFullPath(context.Parsed.GetValue(option) ?? context.Environment.Variable(DirectoryVariable) ?? "models", context.Environment.WorkingDirectory);

    private static Command Install(CliEnvironment environment)
    {
        var pack = new Argument<string>("pack") { Description = "The pack to install.", DefaultValueFactory = _ => ModelPackManifest.DefaultPack };
        var directory = DirectoryOption();
        var bundle = new Option<string?>("--bundle") { Description = "An offline bundle: a folder that holds the pack's files at their paths. Without it, each file is downloaded from its source." };
        var manifestFile = new Option<string?>("--manifest") { Description = "The manifest of a pack that does not come with the platform." };
        var command = new Command("install", "Download a model pack, or copy it from an offline bundle, checking every file against its SHA-256. A file already there with its checksum is kept.")
        {
            pack, directory, bundle, manifestFile,
        };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var manifest = ReadManifest(context, context.Parsed.GetValue(pack)!, context.Parsed.GetValue(manifestFile));
            var root = DirectoryOf(context, directory);
            var source = context.Parsed.GetValue(bundle) is { } given ? Path.GetFullPath(given, context.Environment.WorkingDirectory) : null;
            if (source is not null && !Directory.Exists(source))
            {
                throw new CliException($"There is no bundle folder {source}.", CliExitCodes.Usage);
            }

            using var transport = context.Environment.Transport?.Invoke() ?? new SocketsHttpHandler();
            using var http = new HttpMessageInvoker(transport);
            IReadOnlyList<(ModelFileEntry File, ModelFileAction Action)> done;
            try
            {
                done = await new ModelPackInstaller(http).InstallAsync(manifest, root, source, new Reporter(context.Environment.Error), cancellationToken);
            }
            catch (ModelPackException exception)
            {
                throw new CliException(exception.Message, CliExitCodes.Failed);
            }

            var folder = ModelPackLoader.DirectoryOf(root, manifest.Id);
            context.Output.Result(
                new { pack = manifest.Id, directory = folder, files = done.Select(file => new { file = file.File.File, action = file.Action.ToString(), licence = file.File.Licence }) },
                $"Installed the pack {manifest.Id} in {folder}: {done.Count(file => file.Action == ModelFileAction.Downloaded)} downloaded, {done.Count(file => file.Action == ModelFileAction.Copied)} copied, {done.Count(file => file.Action == ModelFileAction.Kept)} kept.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command List(CliEnvironment environment)
    {
        var directory = DirectoryOption();
        var command = new Command("list", "List the packs in the models folder and the packs that come with the platform, and whether each is complete.") { directory };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var root = DirectoryOf(context, directory);
            var installed = Directory.Exists(root) ? Directory.GetDirectories(root).Select(Path.GetFileName).OfType<string>() : [];
            var rows = new List<(string Pack, string State, bool BuiltIn)>();
            foreach (var name in installed.Concat(ModelPackManifest.BuiltIn).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                rows.Add((name, await StateAsync(root, name, cancellationToken), ModelPackManifest.BuiltIn.Contains(name)));
            }

            context.Output.Result(
                rows.Select(row => new { pack = row.Pack, state = row.State, builtIn = row.BuiltIn }),
                string.Join(Environment.NewLine, rows.Select(row => $"{row.Pack}\t{row.State}{(row.BuiltIn ? "\t(comes with the platform)" : string.Empty)}")));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Verify(CliEnvironment environment)
    {
        var pack = new Argument<string>("pack") { Description = "The pack to verify.", DefaultValueFactory = _ => ModelPackManifest.DefaultPack };
        var directory = DirectoryOption();
        var command = new Command("verify", "Check every file of an installed pack against the SHA-256 of its manifest; exits with 1 when one is missing or differs.") { pack, directory };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            ModelPackVerification verification;
            try
            {
                verification = await ModelPackLoader.VerifyAsync(DirectoryOf(context, directory), context.Parsed.GetValue(pack)!, cancellationToken);
            }
            catch (ModelPackException exception)
            {
                throw new CliException(exception.Message, CliExitCodes.Failed);
            }

            context.Output.Result(
                new { pack = verification.Manifest.Id, complete = verification.IsComplete, files = verification.Files.Select(file => new { file = file.File.File, state = file.State.ToString() }) },
                string.Join(Environment.NewLine, verification.Files.Select(file => $"{file.State}\t{file.File.File}").Append(verification.IsComplete ? $"The pack {verification.Manifest.Id} is complete." : $"The pack {verification.Manifest.Id} is not complete: install it with 'prism-rag admin models install {verification.Manifest.Id}'.")));
            return verification.IsComplete ? CliExitCodes.Success : CliExitCodes.Failed;
        }));
        return command;
    }

    private static ModelPackManifest ReadManifest(CommandContext context, string pack, string? file)
    {
        try
        {
            if (file is null)
            {
                return ModelPackManifest.OfBuiltIn(pack);
            }

            using var stream = File.OpenRead(Path.GetFullPath(file, context.Environment.WorkingDirectory));
            return ModelPackManifest.Read(stream);
        }
        catch (Exception exception) when (exception is ModelPackException or IOException)
        {
            throw new CliException(exception.Message, CliExitCodes.Usage);
        }
    }

    private static async Task<string> StateAsync(string root, string pack, CancellationToken cancellationToken)
    {
        try
        {
            var verification = await ModelPackLoader.VerifyAsync(root, pack, cancellationToken);
            return verification.IsComplete ? "complete"
                : verification.Files.All(file => file.State == ModelFileState.Missing) ? "not installed"
                : "incomplete";
        }
        catch (ModelPackException)
        {
            return "no manifest";
        }
    }

    private sealed class Reporter(TextWriter error) : IProgress<(ModelFileEntry File, ModelFileAction Action)>
    {
        public void Report((ModelFileEntry File, ModelFileAction Action) value) => error.WriteLine($"{value.Action}\t{value.File.File}");
    }
}
