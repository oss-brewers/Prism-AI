using PrismRag.Testing.ApiHost;

namespace PrismRag.Client.Tests;

/// <summary>
/// The packed TypeScript and Python clients as a reader installs them (FR-API-031, WP-9.4; release tier): the npm
/// package that <c>./build.ps1 pack</c> wrote installs into a clean Node.js project, and the wheel that
/// <c>./build.ps1 python-client</c> wrote into a clean virtual environment; each lists the datasets of a deployment on a
/// port of this machine, and runs its quick-start sample, which uploads a document and streams an assistant's answer.
/// The machine needs Node.js and npm, Python 3.9 or later, and the registries for the packages' own dependencies.
/// </summary>
[Trait("Category", "Release")]
public sealed class GeneratedClientSmokeTests
{
    private static readonly TimeSpan _install = TimeSpan.FromMinutes(10);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static string Packed(string folder, string pattern)
    {
        var directory = Path.Combine(SampleDeployment.SolutionRoot.FullName, "artifacts", "packages", folder);
        var found = Directory.Exists(directory) ? Directory.GetFiles(directory, pattern) : [];
        found.Should().ContainSingle($"./build.ps1 {(folder == "python" ? "python-client" : "pack")} writes one {pattern} into {directory}");
        return found[0];
    }

    private static string Npm => OperatingSystem.IsWindows() ? "npm.cmd" : "npm";

    private static async Task<(int ExitCode, string Output, string Error)> NpmAsync(string folder, string[] arguments, IReadOnlyDictionary<string, string> environment)
    {
        // npm.cmd is a batch file, which a process starts through the command interpreter.
        return OperatingSystem.IsWindows()
            ? await SampleDeployment.RunAsync("cmd.exe", ["/d", "/c", Npm, .. arguments], folder, environment, _install, Cancellation)
            : await SampleDeployment.RunAsync(Npm, arguments, folder, environment, _install, Cancellation);
    }

    [Fact]
    public async Task The_packed_npm_package__installs_into_a_clean_project__lists_datasets_and_streams_an_answer()
    {
        var tarball = Packed("npm", "prismrag-client-*.tgz");
        await using var deployment = await SampleDeployment.StartAsync(Cancellation);
        deployment.Script.Knowledge.Chunks = [ScriptedKnowledge.Chunk("c1", "Annual leave is twenty-five days.", "leave.txt")];
        deployment.Script.AnswerStreaming("Annual leave ", "is twenty-five days.");
        var folder = Directory.CreateTempSubdirectory("prismrag-npm-smoke-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "package.json"), """{ "name": "smoke", "private": true, "type": "module" }""", Cancellation);
            var (installed, installOutput, installError) = await NpmAsync(folder.FullName, ["install", "--no-audit", "--no-fund", tarball], deployment.SampleEnvironment);
            installed.Should().Be(0, $"{installOutput}{installError}");

            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "list.mjs"), """
                import { createPrismRag } from '@prismrag/client';
                const prism = createPrismRag({ baseUrl: process.env.PRISM_RAG_URL, apiKey: process.env.PRISM_RAG_API_KEY });
                const { data } = await prism.api.GET('/api/v1/datasets');
                console.log(data.items.map((dataset) => dataset.name).join(','));
                """, Cancellation);
            var (listed, listOutput, listError) = await SampleDeployment.RunAsync("node", ["list.mjs"], folder.FullName, deployment.SampleEnvironment, _install, Cancellation);
            listed.Should().Be(0, listError);
            listOutput.Trim().Should().Be("Policies");

            File.Copy(Path.Combine(SampleDeployment.SolutionRoot.FullName, "docs", "samples", "typescript", "quickstart.ts"), Path.Combine(folder.FullName, "quickstart.ts"));
            var document = Path.Combine(folder.FullName, "leave.txt");
            await File.WriteAllTextAsync(document, "Annual leave is twenty-five days.", Cancellation);
            var (ran, output, error) = await SampleDeployment.RunAsync("node", ["quickstart.ts", deployment.Dataset, deployment.Assistant, document], folder.FullName, deployment.SampleEnvironment, _install, Cancellation);
            ran.Should().Be(0, $"{output}{error}");
            output.Should().Contain("leave.txt: succeeded").And.Contain("Annual leave is twenty-five days.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task The_python_client__installs_into_a_clean_environment__lists_datasets_and_streams_an_answer()
    {
        var wheel = Packed("python", "prismrag_client-*.whl");
        await using var deployment = await SampleDeployment.StartAsync(Cancellation);
        deployment.Script.Knowledge.Chunks = [ScriptedKnowledge.Chunk("c1", "Annual leave is twenty-five days.", "leave.txt")];
        deployment.Script.AnswerStreaming("Annual leave ", "is twenty-five days.");
        var folder = Directory.CreateTempSubdirectory("prismrag-python-smoke-");
        try
        {
            var python = OperatingSystem.IsWindows() ? "python" : "python3";
            (await SampleDeployment.RunAsync(python, ["-m", "venv", "venv"], folder.FullName, deployment.SampleEnvironment, _install, Cancellation)).ExitCode.Should().Be(0);
            var interpreter = Path.Combine(folder.FullName, "venv", OperatingSystem.IsWindows() ? "Scripts" : "bin", OperatingSystem.IsWindows() ? "python.exe" : "python");
            var (installed, installOutput, installError) = await SampleDeployment.RunAsync(interpreter, ["-m", "pip", "install", "--quiet", wheel], folder.FullName, deployment.SampleEnvironment, _install, Cancellation);
            installed.Should().Be(0, $"{installOutput}{installError}");

            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "list.py"), """
                import os
                import prismrag_client as prism

                configuration = prism.Configuration(host=os.environ["PRISM_RAG_URL"], access_token=os.environ["PRISM_RAG_API_KEY"])
                with prism.ApiClient(configuration) as client:
                    print(",".join(dataset.name for dataset in prism.KnowledgeApi(client).list_datasets().items))
                """, Cancellation);
            var (listed, listOutput, listError) = await SampleDeployment.RunAsync(interpreter, ["-I", "list.py"], folder.FullName, deployment.SampleEnvironment, _install, Cancellation);
            listed.Should().Be(0, listError);
            listOutput.Trim().Should().Be("Policies");

            var sample = Path.Combine(SampleDeployment.SolutionRoot.FullName, "docs", "samples", "python", "quickstart.py");
            var document = Path.Combine(folder.FullName, "leave.txt");
            await File.WriteAllTextAsync(document, "Annual leave is twenty-five days.", Cancellation);
            var (ran, output, error) = await SampleDeployment.RunAsync(interpreter, ["-I", sample, deployment.Dataset, deployment.Assistant, document], folder.FullName, deployment.SampleEnvironment, _install, Cancellation);
            ran.Should().Be(0, $"{output}{error}");
            output.Should().Contain("leave.txt: succeeded").And.Contain("Annual leave is twenty-five days.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
