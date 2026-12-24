using System.Diagnostics;

namespace PrismRag.Infrastructure.Tests.Plugins;

/// <summary>
/// Generates a plugin from the <c>prismrag-plugin</c> template for every kind and builds what it produced.
/// The template is installed into a hive of its own, so the machine's own templates are not touched, and the
/// generated projects reference the SDK and the conformance kits from this source tree.
/// </summary>
[Trait("Category", "Component")]
public sealed class TemplateTests : IDisposable
{
    private static readonly string[] _kinds =
        ["search-index", "blob", "queue", "model", "parser", "chunker", "connector", "channel", "tool", "node", "sandbox"];

    private readonly string _work = Directory.CreateTempSubdirectory("prismrag-template-").FullName;
    private readonly string _solutionRoot = FindSolutionRoot();

    private string Hive => Path.Combine(_work, "hive");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_work, recursive: true);
        }
        catch (IOException)
        {
            // A build server may still hold a file for a moment; the folder is in the temporary directory.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task Template__every_kind__produces_a_plugin_and_a_test_project_that_build()
    {
        var template = Path.Combine(_solutionRoot, "src", "BuildingBlocks", "PrismRag.Plugins.Sdk", "templates", "prismrag-plugin");
        var output = Path.Combine(_work, "out");
        Directory.CreateDirectory(output);
        await DotnetAsync(_work, "new", "install", template, "--debug:custom-hive", Hive);

        foreach (var kind in _kinds)
        {
            await DotnetAsync(
                _work,
                "new", "prismrag-plugin", "--kind", kind, "--name", NameOf(kind), "--output", Path.Combine(output, NameOf(kind)),
                "--sdk-source", _solutionRoot.Replace('\\', '/'), "--debug:custom-hive", Hive);
        }

        await DotnetAsync(output, "new", "sln", "--name", "All", "--format", "sln");
        // In the root of the solution and in a fixed order: the solution folders the command would otherwise make
        // collide with the project names, depending on the order the file system lists the files in.
        foreach (var project in Directory.EnumerateFiles(output, "*.csproj", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            await DotnetAsync(output, "sln", "All.sln", "add", "--in-root", project);
        }

        await DotnetAsync(output, "build", "All.sln", "--nologo", "-v", "q", "-nodeReuse:false", "--disable-build-servers");

        foreach (var kind in _kinds)
        {
            Directory.EnumerateFiles(Path.Combine(output, NameOf(kind)), $"{NameOf(kind)}.Tests.dll", SearchOption.AllDirectories)
                .Should().NotBeEmpty($"the test project of the kind '{kind}' was built");
        }

        // The kinds whose port has a conformance kit derive it; the id is the name in lower case.
        var blobTests = await File.ReadAllTextAsync(Path.Combine(output, "Acme.Blob", "Acme.Blob.Tests", "PluginTests.cs"), TestContext.Current.CancellationToken);
        var blobEntry = await File.ReadAllTextAsync(Path.Combine(output, "Acme.Blob", "Acme.Blob", "PluginEntry.cs"), TestContext.Current.CancellationToken);
        blobTests.Should().Contain("BlobStoreConformanceTests<BlobFixture>");
        blobEntry.Should().Contain("PluginId = \"acme.blob\"").And.Contain("PortId.BlobStore").And.NotContain("Company.Plugin");
        var toolTests = await File.ReadAllTextAsync(Path.Combine(output, "Acme.Tool", "Acme.Tool.Tests", "PluginTests.cs"), TestContext.Current.CancellationToken);
        toolTests.Should().Contain("AgentToolConformanceTests<ToolFixture>", "a tool plugin's tests derive TCK-TOOL, which its author runs before deploying it (journey J4)");
    }

    // "search-index" becomes "Acme.SearchIndex".
    private static string NameOf(string kind) => "Acme." + string.Concat(kind.Split('-').Select(word => char.ToUpperInvariant(word[0]) + word[1..]));

    private static async Task DotnetAsync(string workingDirectory, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // The build inside the test must not inherit the settings of the build that runs the test.
        foreach (var variable in new[] { "MSBuildSDKsPath", "MSBUILD_EXE_PATH", "MSBuildExtensionsPath", "MSBuildLoadMicrosoftTargetsReadOnly" })
        {
            start.Environment.Remove(variable);
        }

        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";

        using var process = Process.Start(start) ?? throw new InvalidOperationException("The dotnet command could not be started.");
        var standardOutput = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var standardError = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);

        process.ExitCode.Should().Be(
            0,
            $"'dotnet {string.Join(' ', arguments)}' must succeed, but it printed:\n{await standardOutput}\n{await standardError}");
    }

    private static string FindSolutionRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "PrismRag.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The solution root was not found above the test output directory.");
    }
}
