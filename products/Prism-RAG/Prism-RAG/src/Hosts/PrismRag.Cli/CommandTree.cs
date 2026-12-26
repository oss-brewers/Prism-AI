using System.CommandLine;
using System.Net;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;

namespace PrismRag.Cli;

/// <summary>The exit codes of the CLI.</summary>
internal static class CliExitCodes
{
    public const int Success = 0;

    /// <summary>The deployment refused the request, or could not be reached.</summary>
    public const int Failed = 1;

    /// <summary>The command line was wrong.</summary>
    public const int Usage = 2;

    /// <summary>There is no profile, or it is not signed in.</summary>
    public const int NotSignedIn = 3;
}

/// <summary>A failure the CLI explains itself, with the exit code it ends with.</summary>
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

/// <summary>
/// The command tree of <c>prismrag</c>: <c>auth</c>, <c>workspace</c>, <c>key</c>, <c>source</c>, <c>provider</c>, <c>model</c>, <c>dataset</c>,
/// <c>document</c>, <c>chunk</c>, <c>retrieve</c>, <c>assistant</c>, <c>agent</c>, <c>pipeline</c>, <c>admin</c> and <c>completion</c>
/// (product document 05, section 9), with <c>--profile</c> and <c>--output</c> on every command.
/// </summary>
internal static class CommandTree
{
    public static readonly Option<string?> ProfileOption = new("--profile")
    {
        Description = "The profile to use; PRISM_RAG_PROFILE, or the one last signed in with, when not given.",
        Recursive = true,
    };

    public static readonly Option<OutputFormat> OutputOption = new("--output", "-o")
    {
        Description = "table for a person, json for a program.",
        DefaultValueFactory = _ => OutputFormat.Table,
        Recursive = true,
    };

    /// <summary>Parses and runs a command line.</summary>
    public static async Task<int> RunAsync(string[] args, CliEnvironment environment, CancellationToken cancellationToken)
    {
        var root = Build(environment);
        var parsed = root.Parse(args);
        return await parsed.InvokeAsync(new InvocationConfiguration { Output = environment.Out, Error = environment.Error, EnableDefaultExceptionHandler = false }, cancellationToken);
    }

    /// <summary>Builds the command tree for an environment.</summary>
    public static RootCommand Build(CliEnvironment environment)
    {
        var root = new RootCommand("The command-line tool of Prism-RAG: sign in, choose a workspace, manage API keys and model providers, try models, manage datasets and their documents, retrieve, ask assistants, run agents, manage ingestion pipelines, and administer a deployment.")
        {
            ProfileOption,
            OutputOption,
        };
        root.Add(AuthCommands.Build(environment));
        root.Add(WorkspaceCommands.Build(environment));
        root.Add(KeyCommands.Build(environment));
        root.Add(SourceCommands.Build(environment));
        root.Add(ProviderCommands.Build(environment));
        root.Add(ModelCommands.Build(environment));
        foreach (var command in DatasetCommands.Build(environment))
        {
            root.Add(command);
        }

        root.Add(AssistantCommands.Build(environment));
        root.Add(AgentCommands.Build(environment));
        root.Add(PipelineCommands.Build(environment));
        root.Add(AdminCommands.Build(environment));
        root.Add(CompletionCommands.Build(environment));
        return root;
    }

    /// <summary>
    /// Wraps a command's work: it gets its context, and a failure becomes a message and an exit code rather than a
    /// stack trace. A problem document is described with its code and trace id.
    /// </summary>
    public static Func<ParseResult, CancellationToken, Task<int>> Run(CliEnvironment environment, Func<CommandContext, CancellationToken, Task<int>> work) =>
        async (parsed, cancellationToken) =>
        {
            var context = new CommandContext(environment, parsed);
            try
            {
                return await work(context, cancellationToken);
            }
            catch (CliException failure)
            {
                context.Output.Message(failure.Message);
                return failure.ExitCode;
            }
            catch (Problem problem) when (problem.ResponseStatusCode == (int)HttpStatusCode.Unauthorized)
            {
                context.Output.Message($"{problem.Describe()}{Environment.NewLine}Sign in again: prism-rag auth login{context.ProfileArgument}");
                return CliExitCodes.NotSignedIn;
            }
            catch (Problem problem)
            {
                context.Output.Message(problem.Describe());
                return CliExitCodes.Failed;
            }
            catch (HttpRequestException failure)
            {
                context.Output.Message($"The deployment could not be reached: {failure.Message}");
                return CliExitCodes.Failed;
            }
        };
}

/// <summary>What a command works with: the environment, its output, and the profile it names.</summary>
internal sealed class CommandContext
{
    private readonly ProfileStore _store;
    private ProfileDocument? _document;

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

    private ProfileDocument Document => _document ??= _store.Load();

    /// <summary>The named profile, if there is one.</summary>
    public Profile? FindProfile() => Document.Profiles.GetValueOrDefault(ProfileName);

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

    /// <summary>The named profile, signed in; otherwise the guidance to sign in.</summary>
    public Profile SignedInProfile()
    {
        var profile = FindProfile();
        if (profile?.Server is null)
        {
            throw new CliException($"There is no profile '{ProfileName}'. Sign in first: prism-rag auth login --server https://your-deployment{ProfileArgument}", CliExitCodes.NotSignedIn);
        }

        return profile.SignedIn
            ? profile
            : throw new CliException($"The profile '{ProfileName}' is not signed in. Sign in: prism-rag auth login{ProfileArgument}", CliExitCodes.NotSignedIn);
    }

    public void Save(bool makeCurrent = false)
    {
        if (makeCurrent)
        {
            Document.Current = ProfileName;
        }

        _store.Save(Document);
    }

    /// <summary>A client of the profile's deployment, with its credential and workspace.</summary>
    public ConnectedClient Connect(Profile profile, bool anonymous = false)
    {
        var cookies = anonymous ? new CookieContainer() : profile.CookieContainer();
        return new ConnectedClient(
            new PrismRagClientOptions
            {
                BaseAddress = profile.Server ?? throw new CliException("The profile names no server."),
                ApiKey = anonymous ? null : profile.ApiKey,
                Cookies = cookies,
                Workspace = anonymous ? null : profile.Workspace,
                Transport = Environment.Transport?.Invoke(),
            },
            cookies);
    }

    /// <summary>Reads a secret: one line of standard input when asked to, otherwise a prompt when a person is there.</summary>
    /// <param name="fromStandardInput">Whether the option to read it from standard input was given.</param>
    /// <param name="prompt">The prompt, such as <c>Password</c>.</param>
    /// <param name="noun">What it is in a sentence, such as <c>password</c>.</param>
    /// <param name="option">The option that reads it from standard input.</param>
    public string ReadSecret(bool fromStandardInput, string prompt, string noun, string option)
    {
        if (fromStandardInput)
        {
            return Environment.In.ReadLine()?.Trim() is { Length: > 0 } line ? line : throw new CliException($"Standard input held no {noun}.", CliExitCodes.Usage);
        }

        if (!Environment.Interactive)
        {
            throw new CliException($"Pass the {noun} on standard input with {option}.", CliExitCodes.Usage);
        }

        return Output.AskSecret(prompt);
    }

    /// <summary>Reads a value that is not secret: the option's, otherwise a prompt when a person is there.</summary>
    public string Require(string? value, string prompt, string option)
    {
        if (value is { Length: > 0 })
        {
            return value;
        }

        return Environment.Interactive ? Output.Ask(prompt) : throw new CliException($"Give {option}.", CliExitCodes.Usage);
    }
}

/// <summary>A client and the cookies of its session, to keep them in the profile afterwards.</summary>
internal sealed class ConnectedClient(PrismRagClientOptions options, CookieContainer cookies) : IDisposable
{
    public PrismRagClient Client { get; } = PrismRagClient.Create(options);

    public CookieContainer Cookies { get; } = cookies;

    public void Dispose() => Client.Dispose();
}
