using System.CommandLine;

namespace PrismRag.Cli;

/// <summary><c>auth login</c>, <c>auth logout</c> and <c>auth status</c>.</summary>
internal static class AuthCommands
{
    public static readonly Option<Uri?> ServerOption = new("--server")
    {
        Description = "The deployment's address, such as https://rag.example.com; the profile's when not given.",
        CustomParser = result =>
        {
            var text = result.Tokens.Count == 1 ? result.Tokens[0].Value : string.Empty;
            if (Uri.TryCreate(text, UriKind.Absolute, out var address) && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp))
            {
                return address;
            }

            result.AddError($"'{text}' is not the address of a deployment, such as https://rag.example.com.");
            return null;
        },
    };

    public static Command Build(CliEnvironment environment)
    {
        var auth = new Command("auth", "Keep the credential the CLI calls a deployment with, forget it, and see it.");
        auth.Add(Login(environment));
        auth.Add(Logout(environment));
        auth.Add(Status(environment));
        return auth;
    }

    // Prism-RAG keeps no accounts (C3.4): the CLI calls with an API key, or with an access token of the deployment's
    // identity provider, and checks it with a call that needs one.
    private static Command Login(CliEnvironment environment)
    {
        var keyFromInput = new Option<bool>("--api-key-stdin") { Description = "Read an API key from standard input." };
        var tokenFromInput = new Option<bool>("--token-stdin") { Description = "Read an access token of the deployment's identity provider from standard input." };
        var command = new Command("login", "Keep an API key or an access token in the profile, once the deployment accepts it.")
        {
            ServerOption, keyFromInput, tokenFromInput,
        };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.ProfileOrNew();
            profile.Server = context.Parsed.GetValue(ServerOption) ?? profile.Server ?? throw new CliException("Give the deployment's address with --server.", CliExitCodes.Usage);
            var token = context.Parsed.GetValue(tokenFromInput);
            profile.ApiKey = token
                ? context.ReadSecret(fromStandardInput: true, "Access token", "access token", "--token-stdin")
                : context.ReadSecret(context.Parsed.GetValue(keyFromInput), "API key", "API key", "--api-key-stdin");
            using (var connected = context.Connect(profile))
            {
                using var response = await connected.Client.Http.GetAsync(new Uri("rag/v1/datasets?limit=1", UriKind.Relative), cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    throw new CliException($"{profile.Server} did not accept the {(token ? "access token" : "API key")}: {(int)response.StatusCode}.", CliExitCodes.NotSignedIn);
                }
            }

            context.Save(makeCurrent: true);
            context.Output.Result(new { server = profile.Server, credential = profile.Credential }, $"Calling {profile.Server} with {(token ? "an access token" : "an API key")}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Logout(CliEnvironment environment)
    {
        var command = new Command("logout", "Forget the credential; the profile keeps its server and workspace.");
        command.SetAction(CommandTree.Run(environment, (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            profile.SignOut();
            context.Save();
            context.Output.Result(new { server = profile.Server, signedIn = false }, $"Forgot the credential for {profile.Server}.");
            return Task.FromResult(CliExitCodes.Success);
        }));
        return command;
    }

    private static Command Status(CliEnvironment environment)
    {
        var command = new Command("status", "Show the deployment, the workspace and the kind of credential of the profile.");
        command.SetAction(CommandTree.Run(environment, (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            var status = new { profile = context.ProfileName, server = profile.Server, workspace = profile.Workspace ?? "the credential's", credential = profile.Credential };
            if (context.Output.Format == OutputFormat.Json)
            {
                context.Output.Result(status, string.Empty);
            }
            else
            {
                context.Output.Rows(
                    [status],
                    ("Profile", row => row.profile),
                    ("Server", row => row.server?.ToString()),
                    ("Workspace", row => row.workspace),
                    ("Credential", row => row.credential));
            }

            return Task.FromResult(CliExitCodes.Success);
        }));
        return command;
    }
}
