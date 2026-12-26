using System.Text.Json;

namespace PrismRag.Cli.Tests;

[Trait("Category", "Unit")]
public sealed class CommandTreeTests
{
    private static CliEnvironment Environment => new()
    {
        Out = TextWriter.Null,
        Error = TextWriter.Null,
        In = TextReader.Null,
        ConfigurationDirectory = Path.GetTempPath(),
    };

    [Theory]
    [InlineData("auth login --server https://rag.example.com --email priya@example.com --password-stdin")]
    [InlineData("auth login --server https://rag.example.com --email priya@example.com --password-stdin --code 123456")]
    [InlineData("auth login --server https://rag.example.com --api-key-stdin")]
    [InlineData("auth logout")]
    [InlineData("auth status --output json")]
    [InlineData("--profile staging auth status")]
    [InlineData("workspace list -o json")]
    [InlineData("workspace use Team")]
    [InlineData("key list")]
    [InlineData("key create --name ci --scope datasets:read --scope chat:use --expires 2027-01-31")]
    [InlineData("key revoke 0198c8f5-1b2c-7000-8000-000000000001 --yes")]
    [InlineData("admin bootstrap --server https://rag.example.com --code abc --email a@example.com --display-name Admin --password-stdin")]
    [InlineData("admin migrate --dry-run --connection-string Host=db --migrator /opt/prismrag/PrismRag.Migrator")]
    [InlineData("admin status")]
    [InlineData("provider catalog")]
    [InlineData("provider instance list -o json")]
    [InlineData("provider instance add openai --name main --base-url https://api.example.com/v1 --region eu --setting organisation=acme --api-key-stdin")]
    [InlineData("provider instance check main")]
    [InlineData("provider instance remove main --yes")]
    [InlineData("provider models list main --refresh")]
    [InlineData("provider models enable main gpt-4o")]
    [InlineData("provider models disable main gpt-4o")]
    [InlineData("provider models add main my-model --capability chat --capability tools --context-window 8192 --max-output-tokens 1024")]
    [InlineData("provider models remove main my-model --yes")]
    [InlineData("provider default get")]
    [InlineData("provider default set chat gpt-4o@main@openai")]
    [InlineData("provider default reset chat")]
    [InlineData("model chat --model gpt-4o@main@openai --system Be-brief --max-output-tokens 100 What is RAG?")]
    [InlineData("model chat")]
    [InlineData("model embed --model e@main@openai --dimensions 256 one two")]
    [InlineData("admin config explain --directory /srv/prismrag --environment Production")]
    public void Every_command__parses_its_options(string commandLine)
    {
        var parsed = CommandTree.Build(Environment).Parse(commandLine.Split(' '));

        parsed.Errors.Should().BeEmpty();
        parsed.CommandResult.Command.Action.Should().NotBeNull("the command does something: {0}", commandLine);
    }

    [Theory]
    [InlineData("key create --scope datasets:read")]
    [InlineData("auth status --output yaml")]
    [InlineData("key revoke not-a-key-id --yes")]
    [InlineData("workspace use")]
    [InlineData("auth login --server not a url")]
    [InlineData("nonsense")]
    [InlineData("provider instance add openai")]
    [InlineData("provider models add main my-model --capability chat")]
    [InlineData("provider default set chat")]
    public void A_wrong_command_line__is_refused(string commandLine) =>
        CommandTree.Build(Environment).Parse(commandLine.Split(' ')).Errors.Should().NotBeEmpty();

    [Fact]
    public async Task Output_json__emits_valid_json()
    {
        var folder = Directory.CreateTempSubdirectory("prismrag-config-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "appsettings.json"), """
                {
                  "ConnectionStrings": { "prismrag": "Host=db;Username=prismrag;Password=hunter2" },
                  "Prism": { "Rag": { "Identity": { "Registration": "Invitation", "BootstrapCode": "one-time" }, "Hosts": [ "api", "worker" ] } }
                }
                """, TestContext.Current.CancellationToken);
            using var cli = new CliRunner(variables: new Dictionary<string, string>
            {
                ["Prism__Rag__Identity__Registration"] = "Open",
                ["PATH"] = "/usr/bin",
            })
            {
                WorkingDirectory = folder,
            };

            var result = await cli.RunAsync("admin config explain -o json");

            result.ExitCode.Should().Be(0, result.Error);
            using var document = JsonDocument.Parse(result.Output);
            var settings = document.RootElement.EnumerateArray().ToDictionary(item => item.GetProperty("key").GetString()!, item => (Value: item.GetProperty("value").GetString(), Source: item.GetProperty("source").GetString()));
            settings["Prism:Rag:Identity:Registration"].Should().Be(("Open", "environment variable Prism__Rag__Identity__Registration"), "an environment variable overrides the file");
            settings["ConnectionStrings:prismrag"].Value.Should().Be("Host=db;Username=prismrag;Password=********");
            settings["Prism:Rag:Identity:BootstrapCode"].Value.Should().Be("one-time", "a code is not named as a secret");
            settings["Prism:Rag:Hosts:1"].Should().Be(("worker", "appsettings.json"));
            settings.Should().NotContainKey("PATH", "the machine's own variables are not the host's configuration");
            result.Output.Should().NotContain("hunter2");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("Prism:Rag:Models:OpenAI:ApiKey", "sk-live", "********")]
    [InlineData("Prism:Rag:Email:Smtp:Password", "secret", "********")]
    [InlineData("Prism:Rag:Secrets:Token", "t", "********")]
    [InlineData("Prism:Rag:Secrets:Token", "", "")]
    [InlineData("Prism:Rag:Identity:Registration", "Open", "Open")]
    [InlineData("ConnectionStrings:prismrag", "Host=db;PWD=x;Port=5432", "Host=db;PWD=********;Port=5432")]
    public void A_secret__is_masked(string key, string value, string shown) => ConfigurationExplainer.Masked(key, value).Should().Be(shown);

    [Fact]
    public async Task Output_table__lists_the_settings_for_a_person()
    {
        var folder = Directory.CreateTempSubdirectory("prismrag-config-").FullName;
        try
        {
            using var cli = new CliRunner(variables: new Dictionary<string, string> { ["ConnectionStrings__prismrag"] = "Host=db;Password=hunter2" });

            var result = await cli.RunAsync($"admin config explain --directory {folder} --environment Staging");

            result.ExitCode.Should().Be(0, result.Error);
            result.Output.Should().Contain("ConnectionStrings:prismrag").And.Contain("Password=********").And.NotContain("hunter2");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_missing_profile__gives_guidance()
    {
        using var cli = new CliRunner();

        var status = await cli.RunAsync("auth status");
        var keys = await cli.RunAsync("key list --profile staging");

        status.ExitCode.Should().Be(3);
        status.Error.Should().Contain("There is no profile 'default'").And.Contain("prism-rag auth login --server");
        keys.ExitCode.Should().Be(3);
        keys.Error.Should().Contain("--profile staging", "the guidance repeats the profile named");
        status.Output.Should().BeEmpty("guidance goes to standard error");
    }

    [Theory]
    [InlineData("admin config explain --directory /no/such/folder", 2, "There is no folder")]
    [InlineData("admin migrate", 1, "No migrator was found")]
    [InlineData("admin migrate --migrator /no/such/migrator", 1, "There is no migrator at")]
    [InlineData("auth login", 2, "--server")]
    [InlineData("admin bootstrap --server https://rag.example.com", 2, "Give --code")]
    public async Task A_command_that_cannot_go_on__says_why(string commandLine, int exitCode, string message)
    {
        using var cli = new CliRunner { ExecutableDirectory = Path.GetTempPath() };

        var result = await cli.RunAsync(commandLine);

        result.ExitCode.Should().Be(exitCode, result.Error);
        result.Error.Should().Contain(message);
    }

    [Fact]
    public async Task Help__lists_the_commands()
    {
        using var cli = new CliRunner();

        var result = await cli.RunAsync("--help");

        result.ExitCode.Should().Be(0);
        result.Output.Should().Contain("auth").And.Contain("workspace").And.Contain("key").And.Contain("provider").And.Contain("model").And.Contain("admin");
    }

    [Theory]
    [InlineData("admin bootstrap --server https://rag.example.com --code c --email a@example.com --display-name A", "", "Pass the password on standard input with --password-stdin.")]
    [InlineData("admin bootstrap --server https://rag.example.com --code c --email a@example.com --display-name A --password-stdin", "", "Standard input held no password.")]
    [InlineData("auth login --server https://rag.example.com --api-key-stdin", "  ", "Standard input held no API key.")]
    [InlineData("auth login --server https://rag.example.com --password-stdin", "secret", "Give --email.")]
    public async Task Without_a_person_at_the_terminal__nothing_is_asked_for(string commandLine, string input, string message)
    {
        using var cli = new CliRunner();

        var result = await cli.RunAsync(commandLine, input);

        result.ExitCode.Should().Be(2);
        result.Error.Should().Contain(message);
    }

    [Fact]
    public async Task Revoking_without_a_person_at_the_terminal__needs_yes()
    {
        using var cli = new CliRunner();
        await File.WriteAllTextAsync(Path.Combine(cli.ConfigurationDirectory, "profiles.json"), """
            { "current": "default", "profiles": { "default": { "server": "https://rag.example.com", "apiKey": "prismrag_x" } } }
            """, TestContext.Current.CancellationToken);

        var result = await cli.RunAsync("key revoke 0198c8f5-1b2c-7000-8000-000000000001");

        result.ExitCode.Should().Be(2);
        result.Error.Should().Contain("Pass --yes");
    }

    [Fact]
    public async Task A_profile_without_a_credential__says_to_sign_in()
    {
        using var cli = new CliRunner();
        await File.WriteAllTextAsync(Path.Combine(cli.ConfigurationDirectory, "profiles.json"), """
            { "profiles": { "staging": { "server": "https://staging.example.com" } } }
            """, TestContext.Current.CancellationToken);

        var result = await cli.RunAsync("key list --profile staging");

        result.ExitCode.Should().Be(3);
        result.Error.Should().Be($"The profile 'staging' is not signed in. Sign in: prism-rag auth login --profile staging{System.Environment.NewLine}");
    }

    [Fact]
    public async Task Migrate__runs_the_migrator_it_is_given_and_ends_with_its_exit_code()
    {
        // The .NET host stands in for the migrator: it refuses the option, and the CLI passes its words and its code on.
        var root = Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
        var dotnet = Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        using var expected = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dotnet, "--dry-run") { RedirectStandardOutput = true, RedirectStandardError = true })!;
        await expected.WaitForExitAsync(TestContext.Current.CancellationToken);
        using var cli = new CliRunner();

        var result = await cli.RunAsync($"admin migrate --dry-run --connection-string Host=db --migrator {dotnet}");

        result.ExitCode.Should().Be(expected.ExitCode);
        (result.Output + result.Error).Should().NotBeEmpty();
    }

    [Fact]
    public void The_migrator__is_found_beside_the_tool()
    {
        var folder = Directory.CreateTempSubdirectory("prismrag-tool-").FullName;
        try
        {
            var migrator = Path.Combine(folder, "PrismRag.Migrator");
            File.WriteAllText(migrator, string.Empty);

            AdminCommands.FindMigrator(null, folder).Should().Be(migrator);
            AdminCommands.FindMigrator(migrator, Path.GetTempPath()).Should().Be(migrator);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Config_explain__reads_the_file_of_the_environment_the_variables_name()
    {
        var folder = Directory.CreateTempSubdirectory("prismrag-config-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "appsettings.json"), """{ "Prism": { "Rag": { "Mode": "base", "Empty": null } } }""", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(folder, "appsettings.Staging.json"), """{ "Prism": { "Rag": { "Mode": "staging", "Limit": 5, "On": true } } }""", TestContext.Current.CancellationToken);
            using var dotnet = new CliRunner(variables: new Dictionary<string, string> { ["DOTNET_ENVIRONMENT"] = "Staging" }) { WorkingDirectory = folder };
            using var aspnet = new CliRunner(variables: new Dictionary<string, string> { ["ASPNETCORE_ENVIRONMENT"] = "Staging" }) { WorkingDirectory = folder };

            foreach (var cli in new[] { dotnet, aspnet })
            {
                var result = await cli.RunAsync("admin config explain -o json");
                using var document = JsonDocument.Parse(result.Output);
                var settings = document.RootElement.EnumerateArray().ToDictionary(item => item.GetProperty("key").GetString()!, item => item.GetProperty("value").GetString());
                settings.Should().Contain(new KeyValuePair<string, string?>("Prism:Rag:Mode", "staging"))
                    .And.Contain(new KeyValuePair<string, string?>("Prism:Rag:Limit", "5"))
                    .And.Contain(new KeyValuePair<string, string?>("Prism:Rag:On", "true"))
                    .And.Contain(new KeyValuePair<string, string?>("Prism:Rag:Empty", string.Empty));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_process_environment__names_the_configuration_folder()
    {
        var before = System.Environment.GetEnvironmentVariable(CliEnvironment.ConfigurationDirectoryVariable);
        try
        {
            System.Environment.SetEnvironmentVariable(CliEnvironment.ConfigurationDirectoryVariable, Path.Combine(Path.GetTempPath(), "prismrag-elsewhere"));
            var named = CliEnvironment.FromProcess();
            System.Environment.SetEnvironmentVariable(CliEnvironment.ConfigurationDirectoryVariable, null);
            var standard = CliEnvironment.FromProcess();

            named.ConfigurationDirectory.Should().Be(Path.Combine(Path.GetTempPath(), "prismrag-elsewhere"));
            standard.ConfigurationDirectory.Should().EndWith("prism-rag");
            standard.Variable("PRISM_RAG_NO_SUCH_VARIABLE").Should().BeNull();
        }
        finally
        {
            System.Environment.SetEnvironmentVariable(CliEnvironment.ConfigurationDirectoryVariable, before);
        }
    }

    [Fact]
    public async Task Admin_compose_init__creates_the_secrets_and_the_settings__and_keeps_what_exists()
    {
        var root = Directory.CreateTempSubdirectory("prismrag-compose-init-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "minimal"));
            await File.WriteAllTextAsync(Path.Combine(root, "minimal", ".env.example"), "PRISM_RAG_VERSION=0.1.0\n", TestContext.Current.CancellationToken);
            Directory.CreateDirectory(Path.Combine(root, "standard"));
            await File.WriteAllTextAsync(Path.Combine(root, "standard", "objectstore.env.example"), "RUSTFS_ACCESS_KEY=prismrag\n", TestContext.Current.CancellationToken);
            using var cli = new CliRunner() { WorkingDirectory = root };

            var first = await cli.RunAsync("admin compose init . -o json");
            var key = await File.ReadAllTextAsync(Path.Combine(root, "secrets", "key_encryption_key"), TestContext.Current.CancellationToken);
            var second = await cli.RunAsync("admin compose init .");

            first.ExitCode.Should().Be(0, first.Error);
            using var created = System.Text.Json.JsonDocument.Parse(first.Output);
            created.RootElement.GetProperty("created").GetArrayLength().Should().Be(6, "four secrets, the profile's .env and the object store's settings");
            Convert.FromBase64String(key).Should().HaveCount(32, "the key-encryption key is 32 bytes, base64-encoded");
            (await File.ReadAllTextAsync(Path.Combine(root, "secrets", "bootstrap_token"), TestContext.Current.CancellationToken)).Should().MatchRegex("^[0-9a-f]{32}$");
            (await File.ReadAllTextAsync(Path.Combine(root, "minimal", ".env"), TestContext.Current.CancellationToken)).Should().Be("PRISM_RAG_VERSION=0.1.0\n");
            (await File.ReadAllTextAsync(Path.Combine(root, "standard", "objectstore.env"), TestContext.Current.CancellationToken)).Should().Be("RUSTFS_ACCESS_KEY=prismrag\n");
            (await File.ReadAllTextAsync(Path.Combine(root, "secrets", "s3_secret_key"), TestContext.Current.CancellationToken)).Should().MatchRegex("^[0-9a-f]{48}$");
            second.ExitCode.Should().Be(0);
            second.Output.Should().Contain("Kept").And.NotContain("Created");
            (await File.ReadAllTextAsync(Path.Combine(root, "secrets", "key_encryption_key"), TestContext.Current.CancellationToken)).Should().Be(key, "a key that exists is never replaced");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Admin_compose_init__refuses_a_folder_that_does_not_exist()
    {
        using var cli = new CliRunner();

        var result = await cli.RunAsync($"admin compose init {Path.Combine(Path.GetTempPath(), "prismrag-no-such-folder")}");

        result.ExitCode.Should().Be(CliExitCodes.Usage);
        result.Error.Should().Contain("There is no folder");
    }
}
