using System.CommandLine;
using PrismRag.Client.Generated.Models;

namespace PrismRag.Cli;

/// <summary><c>auth login</c>, <c>auth logout</c> and <c>auth status</c>.</summary>
internal static class AuthCommands
{
    /// <summary>The code with which the API says the password was right and a second factor is wanted.</summary>
    private const string SecondFactorRequired = "auth.second_factor_required";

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
        var auth = new Command("auth", "Sign in to a deployment, sign out, and see who you are signed in as.");
        auth.Add(Login(environment));
        auth.Add(Logout(environment));
        auth.Add(Status(environment));
        return auth;
    }

    private static Command Login(CliEnvironment environment)
    {
        var email = new Option<string?>("--email") { Description = "The address to sign in with; asked for when not given." };
        var passwordFromInput = new Option<bool>("--password-stdin") { Description = "Read the password from standard input." };
        var keyFromInput = new Option<bool>("--api-key-stdin") { Description = "Sign in with an API key read from standard input, instead of a password." };
        var code = new Option<string?>("--code") { Description = "For an account with a second factor: the authenticator app's code, or a recovery code; asked for when not given." };
        var command = new Command("login", "Sign in to a deployment with a password, or with an API key, and keep the credential in the profile.")
        {
            ServerOption, email, passwordFromInput, keyFromInput, code,
        };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.ProfileOrNew();
            profile.Server = context.Parsed.GetValue(ServerOption) ?? profile.Server ?? throw new CliException("Give the deployment's address with --server.", CliExitCodes.Usage);
            profile.SignOut();

            ProfileResponse? me;
            if (context.Parsed.GetValue(keyFromInput))
            {
                profile.ApiKey = context.ReadSecret(fromStandardInput: true, "API key", "API key", "--api-key-stdin");
                using var keyed = context.Connect(profile);
                me = await keyed.Client.V1.Me.GetAsync(cancellationToken: cancellationToken);
            }
            else
            {
                var address = context.Require(context.Parsed.GetValue(email), "Email", "--email");
                var password = context.ReadSecret(context.Parsed.GetValue(passwordFromInput), "Password", "password", "--password-stdin");
                using var session = context.Connect(profile, anonymous: true);
                try
                {
                    await session.Client.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = address, Password = password }, cancellationToken: cancellationToken);
                }
                catch (Problem problem) when (problem.Code == SecondFactorRequired)
                {
                    // An account with a second factor (FR-ID-005): the app's six digits, or a recovery code.
                    var given = context.Require(context.Parsed.GetValue(code), "Code from your authenticator app, or a recovery code", "--code").Trim();
                    var method = given.Length == 6 && given.All(char.IsAsciiDigit) ? "totp" : "recovery_code";
                    await session.Client.V1.Auth.SecondFactor.PostAsync(new SecondFactorRequest { Method = method, Code = given }, cancellationToken: cancellationToken);
                }

                me = await session.Client.V1.Me.GetAsync(cancellationToken: cancellationToken);
                profile.KeepCookies(session.Cookies);
            }

            context.Save(makeCurrent: true);
            context.Output.Result(
                new { server = profile.Server, email = me?.Email, displayName = me?.DisplayName, credential = profile.Credential },
                $"Signed in to {profile.Server} as {me?.Email} with {(profile.ApiKey is null ? "a session" : "an API key")}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Logout(CliEnvironment environment)
    {
        var command = new Command("logout", "End the session and forget the credential; the profile keeps its server and workspace.");
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            if (profile.ApiKey is null)
            {
                using var session = context.Connect(profile);
                try
                {
                    await session.Client.V1.Auth.SignOut.PostAsync(cancellationToken: cancellationToken);
                }
                catch (Problem)
                {
                    // A session that has already ended needs no ending.
                }
            }

            profile.SignOut();
            context.Save();
            context.Output.Result(new { server = profile.Server, signedIn = false }, $"Signed out of {profile.Server}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Status(CliEnvironment environment)
    {
        var command = new Command("status", "Show the deployment, the user, the workspace and the credential of the profile.");
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            using var connected = context.Connect(profile);
            var me = await connected.Client.V1.Me.GetAsync(cancellationToken: cancellationToken);
            if (profile.ApiKey is null)
            {
                profile.KeepCookies(connected.Cookies);
                context.Save();
            }

            var status = new { profile = context.ProfileName, server = profile.Server, email = me?.Email, displayName = me?.DisplayName, platformAdministrator = me?.IsPlatformAdmin ?? false, workspace = profile.Workspace ?? "personal", credential = profile.Credential };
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
                    ("User", row => $"{row.displayName} <{row.email}>{(row.platformAdministrator ? " (platform administrator)" : string.Empty)}"),
                    ("Workspace", row => row.workspace),
                    ("Credential", row => row.credential));
            }

            return CliExitCodes.Success;
        }));
        return command;
    }
}
