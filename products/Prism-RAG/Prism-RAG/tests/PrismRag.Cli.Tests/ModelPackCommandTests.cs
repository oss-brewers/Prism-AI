using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismRag.Plugins.Parsing.Layout.Onnx;

namespace PrismRag.Cli.Tests;

/// <summary><c>admin models install|list|verify</c> on a small pack whose files are text standing for models.</summary>
[Trait("Category", "Unit")]
public sealed class ModelPackCommandTests : IDisposable
{
    private static readonly Dictionary<string, string> _files = new(StringComparer.Ordinal)
    {
        ["layout.onnx"] = "layout",
        ["det.onnx"] = "detection",
        ["rec.onnx"] = "recognition",
        ["table.onnx"] = "table",
    };

    private readonly string _root = Directory.CreateTempSubdirectory("prismrag-cli-models-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static ModelFileEntry Entry(string file) => new()
    {
        File = file,
        Name = file,
        Source = $"https://models.example/{file}",
        Licence = "Apache-2.0",
        Sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(_files[file]))),
    };

    private string WriteManifest()
    {
        var manifest = new ModelPackManifest
        {
            Id = "tiny",
            Layout = new LayoutModelSpec { Kind = "detr", Model = Entry("layout.onnx"), InputHeight = 640, InputWidth = 640, Labels = ["text"], ClassMap = new Dictionary<string, string> { ["text"] = "text" } },
            TextDetection = new TextDetectionSpec { Model = Entry("det.onnx"), LimitSide = 1280, Threshold = 0.3, BoxThreshold = 0.6, UnclipRatio = 1.5 },
            TextRecognition = [new TextRecognitionSpec { Languages = ["*"], Model = Entry("rec.onnx") }],
            TableStructure = new TableStructureSpec { Kind = "objects", Model = Entry("table.onnx") },
        };
        var path = Path.Combine(_root, "tiny.json");
        using var stream = File.Create(path);
        manifest.Write(stream);
        return path;
    }

    private string WriteBundle()
    {
        var bundle = Directory.CreateDirectory(Path.Combine(_root, "bundle")).FullName;
        foreach (var (file, content) in _files)
        {
            File.WriteAllText(Path.Combine(bundle, file), content);
        }

        return bundle;
    }

    [Fact]
    public async Task A_pack__is_installed_from_a_bundle__listed__and_verified()
    {
        var manifest = WriteManifest();
        var bundle = WriteBundle();
        using var cli = new CliRunner() { WorkingDirectory = _root };

        var install = await cli.RunAsync($"admin models install tiny --manifest {manifest} --bundle {bundle} --dir models -o json");
        var list = await cli.RunAsync("admin models list --dir models");
        var verify = await cli.RunAsync("admin models verify tiny --dir models");

        install.ExitCode.Should().Be(0, install.Error);
        using (var result = JsonDocument.Parse(install.Output))
        {
            result.RootElement.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("action").GetString()).Should().OnlyContain(action => action == "Copied");
        }

        install.Error.Should().Contain("Copied\tlayout.onnx");
        list.ExitCode.Should().Be(0);
        list.Output.Should().Contain("tiny\tcomplete").And.Contain($"{ModelPackManifest.DefaultPack}\tnot installed\t(comes with the platform)");
        verify.ExitCode.Should().Be(0);
        verify.Output.Should().Contain("The pack tiny is complete.");
    }

    [Fact]
    public async Task A_pack__is_downloaded_from_its_sources__into_the_folder_the_variable_names()
    {
        var manifest = WriteManifest();
        using var cli = new CliRunner(() => new Downloads(), new Dictionary<string, string> { [ModelPackCommands.DirectoryVariable] = Path.Combine(_root, "shared") }) { WorkingDirectory = _root };

        var install = await cli.RunAsync($"admin models install tiny --manifest {manifest}");

        install.ExitCode.Should().Be(0, install.Error);
        install.Output.Should().Contain("4 downloaded, 0 copied, 0 kept");
        File.Exists(Path.Combine(_root, "shared", "tiny", "layout.onnx")).Should().BeTrue();
    }

    [Fact]
    public async Task A_damaged_file__fails_the_verification__and_an_incomplete_pack_is_listed_as_such()
    {
        var manifest = WriteManifest();
        using var cli = new CliRunner() { WorkingDirectory = _root };
        await cli.RunAsync($"admin models install tiny --manifest {manifest} --bundle {WriteBundle()} --dir models");
        await File.WriteAllTextAsync(Path.Combine(_root, "models", "tiny", "rec.onnx"), "damaged", TestContext.Current.CancellationToken);
        Directory.CreateDirectory(Path.Combine(_root, "models", "stray"));

        var verify = await cli.RunAsync("admin models verify tiny --dir models");
        var list = await cli.RunAsync("admin models list --dir models");

        verify.ExitCode.Should().Be(CliExitCodes.Failed);
        verify.Output.Should().Contain("ChecksumMismatch\trec.onnx").And.Contain("install it with 'prism-rag admin models install tiny'");
        list.Output.Should().Contain("tiny\tincomplete").And.Contain("stray\tno manifest");
    }

    [Fact]
    public async Task A_bundle_or_manifest_that_is_not_there__and_a_file_that_cannot_be_had__are_refused()
    {
        var manifest = WriteManifest();
        var emptyBundle = Directory.CreateDirectory(Path.Combine(_root, "empty")).FullName;
        using var cli = new CliRunner() { WorkingDirectory = _root };

        var noBundle = await cli.RunAsync($"admin models install tiny --manifest {manifest} --bundle {Path.Combine(_root, "none")}");
        var noManifest = await cli.RunAsync($"admin models install tiny --manifest {Path.Combine(_root, "none.json")}");
        var unknown = await cli.RunAsync("admin models install no-such-pack");
        var lacking = await cli.RunAsync($"admin models install tiny --manifest {manifest} --bundle {emptyBundle}");
        var unverifiable = await cli.RunAsync("admin models verify no-such-pack");

        noBundle.ExitCode.Should().Be(CliExitCodes.Usage);
        noBundle.Error.Should().Contain("There is no bundle folder");
        noManifest.ExitCode.Should().Be(CliExitCodes.Usage);
        unknown.ExitCode.Should().Be(CliExitCodes.Usage);
        unknown.Error.Should().Contain("No pack 'no-such-pack'");
        lacking.ExitCode.Should().Be(CliExitCodes.Failed);
        lacking.Error.Should().Contain("has no file 'layout.onnx'");
        unverifiable.ExitCode.Should().Be(CliExitCodes.Failed);
    }

    private sealed class Downloads : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_files[request.RequestUri!.AbsolutePath.TrimStart('/')]) });
    }
}
