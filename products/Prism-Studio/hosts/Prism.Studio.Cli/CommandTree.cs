using System.CommandLine;
using System.Net;
using System.Text.Json;
using Prism.Studio.Client;

namespace Prism.Studio.Cli;

/// <summary>The exit codes of the command line, as Prism-RAG's, with one more for a pipeline: the deployment judged the content and said no.</summary>
internal static class CliExitCodes
{
    public const int Success = 0;

    /// <summary>The deployment refused the request, or could not be reached.</summary>
    public const int Failed = 1;

    /// <summary>The command line was wrong.</summary>
    public const int Usage = 2;

    /// <summary>There is no deployment or key to call with, or the deployment did not accept the key.</summary>
    public const int NotSignedIn = 3;

    /// <summary>The content did not pass: a design with errors, a package that needs what the target lacks, an evaluation that failed, plans the
    /// next release drops.</summary>
    public const int Rejected = 4;
}

/// <summary>A failure the command line explains itself, with the exit code it ends with.</summary>
internal sealed class CliException : Exception
{
    public CliException()
    {
    }

    public CliException(string message)
        : base(message)
    {
    }

    public CliException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public CliException(string message, int exitCode)
        : base(message) => ExitCode = exitCode;

    public int ExitCode { get; } = CliExitCodes.Failed;
}

/// <summary>The command tree of <c>prism-studio</c> (T12.1): <c>login</c>, <c>solution</c>, <c>design</c>, <c>flow</c>, <c>release</c>, <c>app</c>, <c>eval</c>,
/// <c>migrate</c> and <c>admin</c>, with <c>--profile</c>, <c>--output</c>, <c>--server</c> and <c>--workspace</c> on every command. A pipeline needs
/// no profile: <c>PRISM_STUDIO_SERVER</c>, <c>PRISM_STUDIO_WORKSPACE</c> and <c>PRISM_STUDIO_KEY</c> give the deployment, the workspace and the key.</summary>
internal static class CommandTree
{
    /// <summary>The problem codes that say the content did not pass, which end with <see cref="CliExitCodes.Rejected"/>.</summary>
    private static readonly HashSet<string> Rejections = new(StringComparer.Ordinal)
    {
        "studio.design.invalid", "studio.import.unmapped", "studio.publish.unresolved", "studio.app.gate_failed", "studio.mcp.tools_changed",
    };

    public static readonly Option<string?> ProfileOption = new("--profile")
    {
        Description = "The profile to use; PRISM_STUDIO_PROFILE, or the one last signed in with, when not given.",
        Recursive = true,
    };

    public static readonly Option<OutputFormat> OutputOption = new("--output", "-o")
    {
        Description = "text for a person, json for a program.",
        DefaultValueFactory = _ => OutputFormat.Text,
        Recursive = true,
    };

    public static readonly Option<Uri?> ServerOption = new("--server")
    {
        Description = "The deployment's address; PRISM_STUDIO_SERVER, or the profile's, when not given.",
        Recursive = true,
        CustomParser = result =>
        {
            var text = result.Tokens.Count == 1 ? result.Tokens[0].Value : string.Empty;
            if (Uri.TryCreate(text, UriKind.Absolute, out var address) && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp))
            {
                return address;
            }

            result.AddError($"'{text}' is not the address of a deployment, such as https://studio.example.com.");
            return null;
        },
    };

    public static readonly Option<string?> WorkspaceOption = new("--workspace", "-w")
    {
        Description = "The workspace's slug; PRISM_STUDIO_WORKSPACE, or the profile's, when not given.",
        Recursive = true,
    };

    /// <summary>Parses and runs a command line.</summary>
    public static async Task<int> RunAsync(string[] args, CliEnvironment environment, CancellationToken ct)
    {
        var root = Build(environment);
        var parsed = root.Parse(args);
        if (parsed.Errors.Count > 0 && !args.Any(a => a is "--help" or "-h" or "-?"))
        {
            // A command line that does not parse is a usage error (2), as Prism-RAG's command line says it.
            foreach (var error in parsed.Errors)
            {
                environment.Error.WriteLine(error.Message);
            }

            environment.Error.WriteLine("See prism-studio --help.");
            return CliExitCodes.Usage;
        }

        return await parsed.InvokeAsync(new InvocationConfiguration { Output = environment.Out, Error = environment.Error, EnableDefaultExceptionHandler = false }, ct);
    }

    /// <summary>Builds the command tree for an environment.</summary>
    public static RootCommand Build(CliEnvironment environment)
    {
        var root = new RootCommand("The command line of Prism AI Studio: move solutions between workspaces and deployments as files, and validate, publish, evaluate and release them from a pipeline.")
        {
            ProfileOption,
            OutputOption,
            ServerOption,
            WorkspaceOption,
            Commands.Login(environment),
            Commands.Solution(environment),
            Commands.Design(environment),
            Commands.Flow(environment),
            Commands.Release(environment),
            Commands.App(environment),
            Commands.Eval(environment),
            AdminCommands.Migrate(environment),
            AdminCommands.Admin(environment)
        };
        return root;
    }

    /// <summary>Wraps a command's work: a failure becomes a message and an exit code rather than a stack trace, a problem described with its code
    /// and trace.</summary>
    public static Func<ParseResult, CancellationToken, Task<int>> Run(CliEnvironment environment, Func<CommandContext, CancellationToken, Task<int>> work) =>
        async (parsed, ct) =>
        {
            var context = new CommandContext(environment, parsed);
            try
            {
                return await work(context, ct);
            }
            catch (CliException failure)
            {
                context.Output.Message(failure.Message);
                return failure.ExitCode;
            }
            catch (StudioApiException problem) when (problem.Status == HttpStatusCode.Unauthorized)
            {
                context.Output.Message($"{problem.Describe()}{Environment.NewLine}Sign in again: prism-studio login{context.ProfileArgument}, or set {CliEnvironment.KeyVariable}.");
                return CliExitCodes.NotSignedIn;
            }
            catch (StudioApiException problem)
            {
                context.Output.Message(problem.Describe());
                foreach (var error in problem.Errors)
                {
                    context.Output.Message($"  {error.Field}: {error.Message}");
                }

                if (context.Output.Format == OutputFormat.Json && problem.Body.ValueKind == JsonValueKind.Object)
                {
                    context.Output.Result(problem.Body);
                }

                return Rejections.Contains(problem.Code) ? CliExitCodes.Rejected : CliExitCodes.Failed;
            }
            catch (HttpRequestException failure)
            {
                context.Output.Message($"The deployment could not be reached: {failure.Message}");
                return CliExitCodes.Failed;
            }
        };
}

/// <summary>What a command works with: the environment, its output, and the deployment, workspace and key it calls with.</summary>
internal sealed class CommandContext
{
    private readonly ProfileStore _store;

    public CommandContext(CliEnvironment environment, ParseResult parsed)
    {
        Environment = environment;
        Parsed = parsed;
        Output = new CliOutput(environment, parsed.GetValue(CommandTree.OutputOption));
        _store = new ProfileStore(environment.ConfigurationDirectory);
        ProfileName = parsed.GetValue(CommandTree.ProfileOption) ?? environment.Variable(CliEnvironment.ProfileVariable) ?? Document.Current ?? ProfileStore.DefaultProfile;
    }

    public CliEnvironment Environment { get; }

    public ParseResult Parsed { get; }

    public CliOutput Output { get; }

    public string ProfileName { get; }

    /// <summary>The <c>--profile</c> argument to repeat in guidance, empty for the default profile.</summary>
    public string ProfileArgument => ProfileName == ProfileStore.DefaultProfile ? string.Empty : $" --profile {ProfileName}";

    private ProfileDocument Document => field ??= _store.Load();

    /// <summary>The named profile, made when there is none.</summary>
    public Profile ProfileOrNew()
    {
        if (!Document.Profiles.TryGetValue(ProfileName, out var profile))
        {
            profile = new Profile();
            Document.Profiles[ProfileName] = profile;
        }

        return profile;
    }

    public void Save()
    {
        Document.Current = ProfileName;
        _store.Save(Document);
    }

    /// <summary>A client of the deployment: the options' server and workspace, then the environment's, then the profile's; the environment's key
    /// before the profile's.</summary>
    public StudioClient Connect()
    {
        var profile = Document.Profiles.GetValueOrDefault(ProfileName);
        var server = Parsed.GetValue(CommandTree.ServerOption)
            ?? (Environment.Variable(CliEnvironment.ServerVariable) is { } fromEnvironment ? new Uri(fromEnvironment) : null)
            ?? profile?.Server
            ?? throw new CliException($"No deployment to call: sign in with prism-studio login --server https://your-deployment{ProfileArgument}, or set {CliEnvironment.ServerVariable}.", CliExitCodes.NotSignedIn);
        var key = Environment.Variable(CliEnvironment.KeyVariable) ?? profile?.ApiKey
            ?? throw new CliException($"No key to call with: sign in with prism-studio login{ProfileArgument}, or set {CliEnvironment.KeyVariable}.", CliExitCodes.NotSignedIn);
        var workspace = Parsed.GetValue(CommandTree.WorkspaceOption) ?? Environment.Variable(CliEnvironment.WorkspaceVariable) ?? profile?.Workspace
            ?? throw new CliException($"No workspace: give --workspace, or set {CliEnvironment.WorkspaceVariable}.", CliExitCodes.Usage);
        return StudioClient.Create(new StudioClientOptions
        {
            BaseAddress = server,
            ApiKey = key,
            Workspace = workspace,
            Transport = Environment.Transport?.Invoke(),
        });
    }

    /// <summary>A secret read from one line of standard input.</summary>
    public string ReadSecret(string noun, string option) =>
        Environment.In.ReadLine()?.Trim() is { Length: > 0 } line ? line : throw new CliException($"Standard input held no {noun} ({option}).", CliExitCodes.Usage);
}
