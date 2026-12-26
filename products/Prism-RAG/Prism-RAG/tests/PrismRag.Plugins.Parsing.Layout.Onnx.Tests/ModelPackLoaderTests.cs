using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace PrismRag.Plugins.Parsing.Layout.Onnx.Tests;

/// <summary>A pack of small text files standing for models, written to a folder, with the manifest that names them.</summary>
internal sealed class TinyPack : IDisposable
{
    public TinyPack()
    {
        Root = Directory.CreateTempSubdirectory("prismrag-models-").FullName;
        Contents = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["layout/model.onnx"] = Encoding.UTF8.GetBytes("layout"),
            ["det/model.onnx"] = Encoding.UTF8.GetBytes("detection"),
            ["rec/model.onnx"] = Encoding.UTF8.GetBytes("recognition"),
            ["rec/dict.txt"] = Encoding.UTF8.GetBytes("a\nb\n"),
            ["table/model.onnx"] = Encoding.UTF8.GetBytes("table"),
        };
        Manifest = Make("tiny");
    }

    public string Root { get; }

    public Dictionary<string, byte[]> Contents { get; }

    public ModelPackManifest Manifest { get; }

    public string PackDirectory => Path.Combine(Root, Manifest.Id);

    public ModelFileEntry Entry(string file, string? licence = "Apache-2.0", string? source = null, string? sha = null) => new()
    {
        File = file,
        Name = file,
        Source = source ?? $"https://models.example/{file}",
        Licence = licence!,
        Sha256 = sha ?? Convert.ToHexStringLower(SHA256.HashData(Contents.GetValueOrDefault(file, []))),
    };

    public ModelPackManifest Make(string id) => new()
    {
        Id = id,
        Layout = new LayoutModelSpec
        {
            Kind = "detr",
            Model = Entry("layout/model.onnx"),
            InputHeight = 640,
            InputWidth = 640,
            Labels = ["text", "table", "picture"],
            ClassMap = new Dictionary<string, string> { ["text"] = "text", ["table"] = "table", ["picture"] = "figure" },
        },
        TextDetection = new TextDetectionSpec { Model = Entry("det/model.onnx"), LimitSide = 1280, Threshold = 0.3, BoxThreshold = 0.6, UnclipRatio = 1.5 },
        TextRecognition = [new TextRecognitionSpec { Languages = ["en", "*"], Model = Entry("rec/model.onnx"), Dictionary = Entry("rec/dict.txt") }],
        TableStructure = new TableStructureSpec { Kind = "objects", Model = Entry("table/model.onnx") },
    };

    public void WriteFiles(string folder)
    {
        foreach (var (file, content) in Contents)
        {
            var path = Path.Combine(folder, file.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, content);
        }
    }

    public void Install()
    {
        WriteFiles(PackDirectory);
        using var stream = File.Create(Path.Combine(PackDirectory, ModelPackManifest.FileName));
        Manifest.Write(stream);
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}

/// <summary>Answers each download with the content of the pack's file of that path, or the status given for it.</summary>
internal sealed class PackServer(TinyPack pack) : HttpMessageHandler
{
    public Dictionary<string, HttpStatusCode> Failures { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, byte[]> Replaced { get; } = new(StringComparer.Ordinal);

    public List<string> Requested { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var file = request.RequestUri!.AbsolutePath.TrimStart('/');
        Requested.Add(file);
        if (Failures.TryGetValue(file, out var status))
        {
            return Task.FromResult(new HttpResponseMessage(status));
        }

        if (file == "unreachable")
        {
            throw new HttpRequestException("No route to host.");
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Replaced.GetValueOrDefault(file) ?? pack.Contents[file]) });
    }
}

[Trait("Category", "Unit")]
public sealed class ModelPackLoaderTests : IDisposable
{
    private readonly TinyPack _pack = new();

    public void Dispose() => _pack.Dispose();

    private static ModelPackManifest Reread(ModelPackManifest manifest)
    {
        using var stream = new MemoryStream();
        manifest.Write(stream);
        stream.Position = 0;
        return ModelPackManifest.Read(stream);
    }

    [Fact]
    public void The_default_pack__comes_with_the_plugin_and_is_valid()
    {
        var manifest = ModelPackManifest.OfBuiltIn(ModelPackManifest.DefaultPack);

        ModelPackManifest.BuiltIn.Should().Contain(ModelPackManifest.DefaultPack);
        manifest.Problems().Should().BeEmpty();
        manifest.Files().Should().HaveCount(7).And.OnlyContain(file => file.Sha256.Length == 64 && file.Licence.Length > 0);
        manifest.RecognitionFor("de").Model.File.Should().Be("ppocr5m/rec-latin.onnx");
        manifest.RecognitionFor("en-GB").Model.File.Should().Be("ppocr5m/rec-latin.onnx");
        manifest.RecognitionFor("ja").Model.File.Should().Be("ppocr5m/rec.onnx", "the recogniser of '*' serves a language no other names");
        manifest.RecognitionFor(null).Model.File.Should().Be("ppocr5m/rec.onnx");
        FluentActions.Invoking(() => ModelPackManifest.OfBuiltIn("no-such-pack")).Should().Throw<ModelPackException>().WithMessage("*c-balanced*");
    }

    [Fact]
    public async Task A_valid_manifest_with_its_files__loads()
    {
        _pack.Install();

        var (manifest, directory) = await ModelPackLoader.LoadAsync(_pack.Root, "tiny", TestContext.Current.CancellationToken);
        var verification = await ModelPackLoader.VerifyAsync(_pack.Root, "tiny", TestContext.Current.CancellationToken);

        manifest.Id.Should().Be("tiny");
        directory.Should().Be(_pack.PackDirectory);
        verification.IsComplete.Should().BeTrue();
        verification.Files.Should().HaveCount(5);
    }

    [Fact]
    public async Task A_file_whose_checksum_differs__is_refused()
    {
        _pack.Install();
        await File.WriteAllTextAsync(Path.Combine(_pack.PackDirectory, "det", "model.onnx"), "tampered", TestContext.Current.CancellationToken);

        var load = async () => await ModelPackLoader.LoadAsync(_pack.Root, "tiny", TestContext.Current.CancellationToken);
        var verification = await ModelPackLoader.VerifyAsync(_pack.Root, "tiny", TestContext.Current.CancellationToken);

        await load.Should().ThrowAsync<ModelPackException>().WithMessage("*'det/model.onnx' does not have the checksum*prism-rag admin models install tiny*");
        verification.IsComplete.Should().BeFalse();
        verification.Files.Single(file => file.File.File == "det/model.onnx").State.Should().Be(ModelFileState.ChecksumMismatch);
    }

    [Fact]
    public async Task A_missing_file__is_refused()
    {
        _pack.Install();
        File.Delete(Path.Combine(_pack.PackDirectory, "rec", "dict.txt"));

        var load = async () => await ModelPackLoader.LoadAsync(_pack.Root, "tiny", TestContext.Current.CancellationToken);

        await load.Should().ThrowAsync<ModelPackException>().WithMessage("*'rec/dict.txt' is missing*");
    }

    [Fact]
    public async Task A_pack_without_its_own_manifest__takes_the_built_in_one__and_a_folder_with_another_packs_manifest_is_refused()
    {
        var missing = await ModelPackLoader.VerifyAsync(_pack.Root, ModelPackManifest.DefaultPack, TestContext.Current.CancellationToken);
        _pack.Install();
        Directory.Move(_pack.PackDirectory, Path.Combine(_pack.Root, "renamed"));

        missing.Files.Should().OnlyContain(file => file.State == ModelFileState.Missing);
        FluentActions.Invoking(() => ModelPackLoader.ManifestOf(_pack.Root, "renamed")).Should().Throw<ModelPackException>().WithMessage("*is that of 'tiny'*");
    }

    [Fact]
    public void Every_file_needs_a_licence__an_https_source__a_checksum__and_a_path_inside_the_pack()
    {
        var manifest = _pack.Manifest with
        {
            Id = "bad id",
            Layout = _pack.Manifest.Layout with { Kind = "yolo", Model = _pack.Entry("layout/model.onnx", licence: " ") },
            TextDetection = _pack.Manifest.TextDetection with { Model = _pack.Entry("../outside.onnx", source: "http://insecure.example/x") },
            TableStructure = _pack.Manifest.TableStructure with { Kind = "grid", Model = _pack.Entry("table/model.onnx", sha: "abc") },
        };

        manifest.Problems().Should().BeEquivalentTo(
        [
            "The id 'bad id' must be letters, digits, '-', '_' and '.'.",
            "The file 'layout/model.onnx' names no licence.",
            "The file '../outside.onnx' must be a relative path inside the pack, with forward slashes.",
            "The file '../outside.onnx' names no https source.",
            "The file 'table/model.onnx' has no SHA-256 of 64 hexadecimal digits.",
            "The layout model's kind 'yolo' is not detr or gfl.",
            "The table model's kind 'grid' is not objects or sequence.",
        ]);
    }

    [Fact]
    public void The_class_map_names_region_kinds__and_one_recogniser_serves_every_other_language()
    {
        var manifest = _pack.Manifest with
        {
            Layout = _pack.Manifest.Layout with { ClassMap = new Dictionary<string, string> { ["picture"] = "image" } },
            TextRecognition = [_pack.Manifest.TextRecognition[0] with { Languages = ["en"] }],
        };

        manifest.Problems().Should().Equal(
            "The label 'picture' maps to 'image', which is not a region kind.",
            "No recogniser serves '*', the languages no other names.");
    }

    [Theory]
    [InlineData("not json", "*cannot be read*")]
    [InlineData("null", "*empty*")]
    [InlineData("""{"id":"x"}""", "*cannot be read*")]
    public void A_manifest_that_cannot_be_read__is_refused(string json, string message)
    {
        var read = () => ModelPackManifest.Read(new MemoryStream(Encoding.UTF8.GetBytes(json)));

        read.Should().Throw<ModelPackException>().WithMessage(message);
    }

    [Fact]
    public void An_invalid_manifest__is_refused_when_read__and_a_valid_one_reads_back_as_written()
    {
        var invalid = _pack.Manifest with { TableStructure = _pack.Manifest.TableStructure with { Kind = "grid" } };

        FluentActions.Invoking(() => Reread(invalid)).Should().Throw<ModelPackException>().WithMessage("The manifest of 'tiny' is not valid:*grid*");
        Reread(_pack.Manifest).Files().Select(file => file.Sha256).Should().Equal(_pack.Manifest.Files().Select(file => file.Sha256));
        new ModelPackException().Message.Should().NotBeEmpty();
        new ModelPackException("a", new IOException("b")).InnerException.Should().BeOfType<IOException>();
    }
}

[Trait("Category", "Unit")]
public sealed class ModelPackInstallerTests : IDisposable
{
    private readonly TinyPack _pack = new();

    public void Dispose() => _pack.Dispose();

    [Fact]
    public async Task A_pack__is_downloaded_and_verified__and_a_second_install_keeps_what_is_there()
    {
        using var server = new PackServer(_pack);
        using var http = new HttpMessageInvoker(server);
        var installer = new ModelPackInstaller(http);
        var reported = new List<ModelFileAction>();

        var first = await installer.InstallAsync(_pack.Manifest, _pack.Root, null, new Recorder(reported), TestContext.Current.CancellationToken);
        var second = await installer.InstallAsync(_pack.Manifest, _pack.Root, null, null, TestContext.Current.CancellationToken);

        first.Should().HaveCount(5).And.OnlyContain(file => file.Action == ModelFileAction.Downloaded);
        reported.Should().HaveCount(5);
        second.Should().OnlyContain(file => file.Action == ModelFileAction.Kept);
        server.Requested.Should().HaveCount(5);
        (await ModelPackLoader.VerifyAsync(_pack.Root, "tiny", TestContext.Current.CancellationToken)).IsComplete.Should().BeTrue();
        File.Exists(Path.Combine(_pack.PackDirectory, ModelPackManifest.FileName)).Should().BeTrue();
    }

    [Fact]
    public async Task A_download_with_another_checksum__leaves_nothing_behind()
    {
        using var server = new PackServer(_pack);
        server.Replaced["rec/model.onnx"] = Encoding.UTF8.GetBytes("not the model");
        using var http = new HttpMessageInvoker(server);

        var install = async () => await new ModelPackInstaller(http).InstallAsync(_pack.Manifest, _pack.Root, null, null, TestContext.Current.CancellationToken);

        await install.Should().ThrowAsync<ModelPackException>().WithMessage("The file 'rec/model.onnx' has the SHA-256 *It was not installed.");
        File.Exists(Path.Combine(_pack.PackDirectory, "rec", "model.onnx")).Should().BeFalse();
        Directory.EnumerateFiles(_pack.Root, "*.partial", SearchOption.AllDirectories).Should().BeEmpty();
        File.Exists(Path.Combine(_pack.PackDirectory, ModelPackManifest.FileName)).Should().BeFalse("the manifest is written last");
    }

    [Fact]
    public async Task A_source_that_fails__is_named()
    {
        using var server = new PackServer(_pack);
        server.Failures["det/model.onnx"] = HttpStatusCode.NotFound;
        using var http = new HttpMessageInvoker(server);
        var unreachable = _pack.Manifest with { TableStructure = _pack.Manifest.TableStructure with { Model = _pack.Entry("table/model.onnx", source: "https://models.example/unreachable") } };

        var notFound = async () => await new ModelPackInstaller(http).InstallAsync(_pack.Manifest, _pack.Root, null, null, TestContext.Current.CancellationToken);
        var failing = async () => await new ModelPackInstaller(http).InstallAsync(unreachable, _pack.Root, null, null, TestContext.Current.CancellationToken);

        await notFound.Should().ThrowAsync<ModelPackException>().WithMessage("*'det/model.onnx' could not be downloaded*answered 404*");
        server.Failures.Clear();
        await failing.Should().ThrowAsync<ModelPackException>().WithMessage("*could not be downloaded*No route to host*");
    }

    [Fact]
    public async Task An_offline_bundle__is_copied_and_verified__and_a_file_it_lacks_is_named()
    {
        var bundle = Path.Combine(_pack.Root, "bundle");
        _pack.WriteFiles(bundle);
        using var server = new PackServer(_pack);
        using var http = new HttpMessageInvoker(server);
        var installer = new ModelPackInstaller(http);

        var copied = await installer.InstallAsync(_pack.Manifest, _pack.Root, bundle, null, TestContext.Current.CancellationToken);
        File.Delete(Path.Combine(bundle, "table", "model.onnx"));
        var other = _pack.Make("other");
        var lacking = async () => await installer.InstallAsync(other, _pack.Root, bundle, null, TestContext.Current.CancellationToken);

        copied.Should().OnlyContain(file => file.Action == ModelFileAction.Copied);
        server.Requested.Should().BeEmpty();
        await lacking.Should().ThrowAsync<ModelPackException>().WithMessage("*has no file 'table/model.onnx'*");
    }

    [Fact]
    public async Task An_invalid_manifest__is_not_installed()
    {
        using var server = new PackServer(_pack);
        using var http = new HttpMessageInvoker(server);

        var install = async () => await new ModelPackInstaller(http).InstallAsync(_pack.Manifest with { Layout = _pack.Manifest.Layout with { Kind = "yolo" } }, _pack.Root, null, null, TestContext.Current.CancellationToken);

        await install.Should().ThrowAsync<ModelPackException>().WithMessage("*yolo*");
        server.Requested.Should().BeEmpty();
    }

    private sealed class Recorder(List<ModelFileAction> actions) : IProgress<(ModelFileEntry File, ModelFileAction Action)>
    {
        public void Report((ModelFileEntry File, ModelFileAction Action) value) => actions.Add(value.Action);
    }
}
