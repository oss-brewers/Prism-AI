using System.Collections;
using System.CommandLine;
using System.Net;
using System.Text;
using Microsoft.Kiota.Abstractions;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Migration.Execution;
using PrismRag.Migration.Export;
using PrismRag.Migration.Planning;
using PrismRag.Migration.Reporting;

namespace PrismRag.Migration;

/// <summary>The exit codes of the tool.</summary>
internal static class MigrationExitCodes
{
    public const int Success = 0;

    /// <summary>A step failed or was blocked; the report lists them, and a second run tries them again.</summary>
    public const int StepsFailed = 1;

    /// <summary>The command line or the export is wrong.</summary>
    public const int Usage = 2;

    /// <summary>The account could not sign in, or is not a platform administrator.</summary>
    public const int NotSignedIn = 3;
}

/// <summary>What the tool reads and writes outside itself: the console, the environment and the network.</summary>
internal sealed class MigrationEnvironment
{
    /// <summary>The variable that holds an API key, when <c>--api-key-stdin</c> and <c>--email</c> are not given.</summary>
    public const string ApiKeyVariable = "PRISM_RAG_API_KEY";

    public required TextWriter Out { get; init; }

    public required TextWriter Error { get; init; }

    public required TextReader In { get; init; }

    /// <summary>The environment variables.</summary>
    public IReadOnlyDictionary<string, string> Variables { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Makes the handler that sends requests; the client's default when null.</summary>
    public Func<HttpMessageHandler>? Transport { get; init; }

    /// <summary>The clock the ledger's times come from.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>The environment of this process.</summary>
    public static MigrationEnvironment FromProcess()
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            variables[(string)entry.Key] = entry.Value as string ?? string.Empty;
        }

        return new MigrationEnvironment { Out = Console.Out, Error = Console.Error, In = Console.In, Variables = variables };
    }
}

/// <summary>
/// The command line of <c>prismrag-migrate</c>: <c>plan</c> reads an export and writes what an import would do, with
/// every unmapped element, without a deployment; <c>import</c> does it, through the API of a deployment, as a platform
/// administrator. Both write the report as Markdown and as JSON.
/// </summary>
internal static class MigrationCommand
{
    private static readonly Option<DirectoryInfo> _export = new("--export") { Description = "The export's folder: manifest.json, tables/ and objects/ (MAPPING.md).", Required = true, Recursive = true };
    private static readonly Option<FileInfo?> _options = new("--options") { Description = "A JSON file of provider ids and API keys by source provider (MAPPING.md, section 8).", Recursive = true };
    private static readonly Option<FileInfo?> _report = new("--report") { Description = "Where the report goes, as Markdown and beside it as JSON; prismrag-migration-report.md in the export's folder by default.", Recursive = true };
    private static readonly Option<FileInfo?> _ledger = new("--ledger") { Description = "The import ledger; prismrag-migration-ledger.json in the export's folder by default.", Recursive = true };

    /// <summary>Parses and runs a command line.</summary>
    public static async Task<int> RunAsync(string[] args, MigrationEnvironment environment, CancellationToken cancellationToken)
    {
        var root = Build(environment);
        return await root.Parse(args).InvokeAsync(new InvocationConfiguration { Output = environment.Out, Error = environment.Error, EnableDefaultExceptionHandler = false }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Builds the command tree.</summary>
    public static RootCommand Build(MigrationEnvironment environment)
    {
        var root = new RootCommand("Imports an export of a deployment of the reference implementation into Prism-RAG: users, workspaces, model configuration without secrets, datasets with their documents (ingested again), chat assistants and agents. See MAPPING.md for the export it reads.")
        {
            _export,
            _options,
            _report,
            _ledger,
        };

        var plan = new Command("plan", "Reads the export and writes what an import would do, with every element that cannot be carried over. Needs no deployment.");
        plan.SetAction(async (parsed, cancellationToken) => await RunPlanAsync(parsed, environment, cancellationToken).ConfigureAwait(false));
        root.Add(plan);

        var server = new Option<string>("--server") { Description = "The deployment's address, such as https://rag.example.com.", Required = true };
        var keyFromInput = new Option<bool>("--api-key-stdin") { Description = "Read an API key of a platform administrator from standard input." };
        var email = new Option<string?>("--email") { Description = "Sign in as this platform administrator, with the password read from standard input (--password-stdin)." };
        var passwordFromInput = new Option<bool>("--password-stdin") { Description = "Read the password from standard input." };
        var import = new Command("import", "Imports the export into a deployment through its API. Run it again to carry on after a failure: what completed is not repeated.")
        {
            server,
            keyFromInput,
            email,
            passwordFromInput,
        };
        import.SetAction(async (parsed, cancellationToken) => await RunImportAsync(parsed, environment, parsed.GetValue(server)!, parsed.GetValue(keyFromInput), parsed.GetValue(email), parsed.GetValue(passwordFromInput), cancellationToken).ConfigureAwait(false));
        root.Add(import);
        return root;
    }

    private static Task<int> RunPlanAsync(ParseResult parsed, MigrationEnvironment environment, CancellationToken cancellationToken)
    {
        if (!Prepare(parsed, environment, out var plan, out var options, out var paths))
        {
            return Task.FromResult(MigrationExitCodes.Usage);
        }

        _ = options;
        cancellationToken.ThrowIfCancellationRequested();
        var ledger = File.Exists(paths.Ledger) ? ImportLedger.Open(paths.Ledger) : ImportLedger.InMemory();
        var report = ImportExecutor.Preview(plan!, ledger);
        Write(report, paths.Report, "Migration plan", environment);
        return Task.FromResult(MigrationExitCodes.Success);
    }

    private static async Task<int> RunImportAsync(ParseResult parsed, MigrationEnvironment environment, string server, bool keyFromInput, string? email, bool passwordFromInput, CancellationToken cancellationToken)
    {
        if (!Prepare(parsed, environment, out var plan, out var options, out var paths))
        {
            return MigrationExitCodes.Usage;
        }

        if (!Uri.TryCreate(server.TrimEnd('/') + "/", UriKind.Absolute, out var address) || (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp))
        {
            await environment.Error.WriteLineAsync($"'{server}' is not the address of a deployment, such as https://rag.example.com.", cancellationToken).ConfigureAwait(false);
            return MigrationExitCodes.Usage;
        }

        string? key = null;
        string? password = null;
        if (keyFromInput)
        {
            key = (await environment.In.ReadToEndAsync(cancellationToken).ConfigureAwait(false)).Trim();
        }
        else if (email is not null)
        {
            if (!passwordFromInput)
            {
                await environment.Error.WriteLineAsync("Give the password on standard input with --password-stdin.", cancellationToken).ConfigureAwait(false);
                return MigrationExitCodes.Usage;
            }

            password = (await environment.In.ReadToEndAsync(cancellationToken).ConfigureAwait(false)).TrimEnd('\r', '\n');
        }
        else
        {
            key = environment.Variables.GetValueOrDefault(MigrationEnvironment.ApiKeyVariable);
        }

        if (string.IsNullOrEmpty(key) && password is null)
        {
            await environment.Error.WriteLineAsync($"Sign in with --api-key-stdin, {MigrationEnvironment.ApiKeyVariable}, or --email with --password-stdin.", cancellationToken).ConfigureAwait(false);
            return MigrationExitCodes.Usage;
        }

        ImportLedger ledger;
        try
        {
            ledger = ImportLedger.Open(paths.Ledger);
        }
        catch (InvalidDataException failure)
        {
            await environment.Error.WriteLineAsync(failure.Message, cancellationToken).ConfigureAwait(false);
            return MigrationExitCodes.Usage;
        }

        using var client = PrismRagClient.Create(new PrismRagClientOptions
        {
            BaseAddress = address,
            ApiKey = string.IsNullOrEmpty(key) ? null : key,
            Cookies = key is null or "" ? new CookieContainer() : null,
            Transport = environment.Transport?.Invoke(),
            Timeout = TimeSpan.FromMinutes(10),
        });
        if (await SignInAsync(client, email, password, environment, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            await environment.Error.WriteLineAsync(refused, cancellationToken).ConfigureAwait(false);
            return MigrationExitCodes.NotSignedIn;
        }

        await environment.Error.WriteLineAsync($"Importing {plan!.Steps.Count} steps into {address}; the ledger is {paths.Ledger}.", cancellationToken).ConfigureAwait(false);
        var executor = new ImportExecutor(new ApiImportTarget(client), ledger, environment.TimeProvider);
        var report = await executor.RunAsync(plan, options!, cancellationToken).ConfigureAwait(false);
        Write(report, paths.Report, "Migration report", environment);
        return report.HasFailures ? MigrationExitCodes.StepsFailed : MigrationExitCodes.Success;
    }

    private static async Task<string?> SignInAsync(PrismRagClient client, string? email, string? password, MigrationEnvironment environment, CancellationToken cancellationToken)
    {
        try
        {
            if (password is not null)
            {
                await client.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = email, Password = password }, cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            // Listing users needs a platform administrator, as every step of the import does.
            await client.V1.Admin.Users.GetAsync(request => request.QueryParameters.Limit = 1, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (ApiException problem) when (problem.ResponseStatusCode is (int)HttpStatusCode.Unauthorized or (int)HttpStatusCode.Forbidden or (int)HttpStatusCode.BadRequest)
        {
            return problem.ResponseStatusCode == (int)HttpStatusCode.Forbidden
                ? "The account is not a platform administrator; the import needs one."
                : $"The deployment refused the sign-in: {(problem is Problem typed ? typed.Describe() : problem.Message)}";
        }
        catch (HttpRequestException failure)
        {
            await environment.Error.WriteLineAsync($"The deployment could not be reached: {failure.Message}", cancellationToken).ConfigureAwait(false);
            return "The import did not start.";
        }
    }

    private static bool Prepare(ParseResult parsed, MigrationEnvironment environment, out ImportPlan? plan, out ImportOptions? options, out (string Report, string Ledger) paths)
    {
        var folder = parsed.GetValue(_export)!.FullName;
        paths = (parsed.GetValue(_report)?.FullName ?? Path.Combine(folder, "prismrag-migration-report.md"), parsed.GetValue(_ledger)?.FullName ?? Path.Combine(folder, "prismrag-migration-ledger.json"));
        plan = null;
        options = null;
        try
        {
            options = parsed.GetValue(_options) is { } file ? ImportOptions.Read(file.FullName) : new ImportOptions();
            var export = ExportReader.Read(folder);
            plan = ImportPlanner.Plan(export, options);
            return true;
        }
        catch (Exception failure) when (failure is ExportFormatException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            environment.Error.WriteLine(failure.Message);
            return false;
        }
    }

    private static void Write(MigrationReport report, string path, string title, MigrationEnvironment environment)
    {
        var markdown = report.ToMarkdown(title);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, markdown, Encoding.UTF8);
        File.WriteAllText(Path.ChangeExtension(path, ".json"), report.ToJson(), Encoding.UTF8);
        var counts = report.Counts().Select(pair => $"{pair.Key}: " + string.Join(", ", pair.Value.OrderBy(outcome => outcome.Key).Select(outcome => $"{outcome.Value} {outcome.Key}")));
        environment.Out.WriteLine(string.Join(Environment.NewLine, counts));
        environment.Out.WriteLine($"{report.Unmapped.Count} elements were not carried over; {report.Findings.Count(finding => finding.Kind == FindingKind.Action)} things are left to do; {report.Findings.Count(finding => finding.Kind == FindingKind.Error)} failures.");
        environment.Out.WriteLine($"The report is {path}.");
    }
}
