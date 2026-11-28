using System.Text.Json;
using PrismRag.Abstractions.Storage;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Tests.Storage;

public sealed class BlobKeyTests
{
    private static readonly WorkspaceId _workspace = WorkspaceId.New();
    private static readonly DocumentId _document = DocumentId.New();
    private static readonly RunId _run = RunId.New();

    [Fact]
    public void ContentAddressed__is_laid_out_by_the_first_two_digits_of_the_hash()
    {
        var hash = ContentHash.OfString("an upload");
        var hex = hash.ToHex();

        var key = BlobKey.ContentAddressed(_workspace, hash);

        key.Value.Should().Be($"ws/{_workspace}/cas/{hex[..2]}/{hex}");
    }

    [Fact]
    public void Document_factories__produce_the_documented_layout()
    {
        BlobKey.StageResult(_workspace, _document, "parse", "k3", "parsed.json").Value.Should().Be($"ws/{_workspace}/doc/{_document}/stage/parse/k3/parsed.json");
        BlobKey.StageResult(_workspace, _document, "chunk", "k0", "chunks.jsonl").Value.Should().Be($"ws/{_workspace}/doc/{_document}/stage/chunk/k0/chunks.jsonl");
        BlobKey.DocumentImage(_workspace, _document, "abc123", ".png").Value.Should().Be($"ws/{_workspace}/doc/{_document}/img/abc123.png");
        BlobKey.DocumentImage(_workspace, _document, "abc123", "jpg").Value.Should().EndWith("/img/abc123.jpg");
    }

    [Fact]
    public void Other_factories__produce_the_documented_layout()
    {
        BlobKey.Artifact(_workspace, "art1", "pages/index.md").Value.Should().Be($"ws/{_workspace}/artifact/art1/pages/index.md");
        BlobKey.Run(_workspace, _run, "out/report.csv").Value.Should().Be($"ws/{_workspace}/run/{_run}/out/report.csv");
        BlobKey.Temporary(_workspace, "upload-7").Value.Should().Be($"ws/{_workspace}/tmp/upload-7");
        BlobKey.ModelPack("default", "layout.onnx").Value.Should().Be("platform/models/default/layout.onnx");
    }

    [Fact]
    public void Workspace__is_always_the_first_segment_of_a_workspace_key()
    {
        BlobKey[] keys =
        [
            BlobKey.ContentAddressed(_workspace, ContentHash.OfString("x")),
            BlobKey.StageResult(_workspace, _document, "parse", "k", "parsed.json"),
            BlobKey.StageResult(_workspace, _document, "chunk", "k", "chunks.jsonl"),
            BlobKey.DocumentImage(_workspace, _document, "h", "png"),
            BlobKey.Artifact(_workspace, "a", "b"),
            BlobKey.Run(_workspace, _run, "f"),
            BlobKey.Temporary(_workspace, "t"),
        ];

        foreach (var key in keys)
        {
            key.Value.Should().StartWith($"ws/{_workspace}/");
            key.Workspace.Should().Be(_workspace);
            key.IsEmpty.Should().BeFalse();
        }
    }

    [Fact]
    public void Workspace__is_null_for_a_platform_file_and_for_the_default_key()
    {
        BlobKey.ModelPack("default", "layout.onnx").Workspace.Should().BeNull();
        default(BlobKey).Workspace.Should().BeNull();
        default(BlobKey).IsEmpty.Should().BeTrue();
        default(BlobKey).ToString().Should().BeEmpty();
    }

    [Theory]
    [InlineData("../other")]
    [InlineData("a/../../b")]
    [InlineData("./a")]
    [InlineData("a//b")]
    [InlineData("/a")]
    [InlineData("a/")]
    [InlineData("a\\b")]
    [InlineData("a\u0000b")]
    [InlineData("a\nb")]
    [InlineData(" a")]
    public void Factories__a_path_that_climbs_is_empty_or_holds_control_characters__is_refused(string path)
    {
        var artifact = () => BlobKey.Artifact(_workspace, "art1", path);
        var run = () => BlobKey.Run(_workspace, _run, path);
        var temporary = () => BlobKey.Temporary(_workspace, path);
        var pack = () => BlobKey.ModelPack("default", path);

        artifact.Should().Throw<ArgumentException>();
        run.Should().Throw<ArgumentException>();
        temporary.Should().Throw<ArgumentException>();
        pack.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Factories__an_empty_id_a_key_that_climbs_or_an_empty_hash__is_refused()
    {
        var acts = new Func<BlobKey>[]
        {
            () => BlobKey.Temporary(default, "t"),
            () => BlobKey.StageResult(_workspace, default, "parse", "k", "parsed.json"),
            () => BlobKey.DocumentImage(_workspace, default, "h", "png"),
            () => BlobKey.Run(_workspace, default, "f"),
            () => BlobKey.ContentAddressed(_workspace, default),
            () => BlobKey.StageResult(_workspace, _document, "chunk", "../k", "chunks.jsonl"),
            () => BlobKey.Artifact(_workspace, "a", new string('x', 1100)),
        };

        foreach (var act in acts)
        {
            act.Should().Throw<ArgumentException>();
        }
    }

    [Fact]
    public void Parse__a_key_a_factory_made__reads_back_equal()
    {
        var key = BlobKey.Run(_workspace, _run, "out/report.csv");
        var pack = BlobKey.ModelPack("default", "layout.onnx");

        BlobKey.Parse(key.Value).Should().Be(key);
        BlobKey.Parse(pack.Value).Should().Be(pack);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("other/x/y")]
    [InlineData("ws/not-a-workspace/tmp/a")]
    [InlineData("platform")]
    [InlineData("platform/models/../secrets")]
    [InlineData("platform//x")]
    public void TryParse__text_outside_the_layout__is_refused(string? text)
    {
        BlobKey.TryParse(text, out var key).Should().BeFalse();
        key.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Parse__a_workspace_root_without_a_file_or_a_key_that_is_too_long__is_refused()
    {
        var bare = () => BlobKey.Parse($"ws/{_workspace}");
        var tooLong = () => BlobKey.Parse($"ws/{_workspace}/tmp/{new string('x', 1100)}");

        bare.Should().Throw<ArgumentException>();
        tooLong.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Json__a_key_is_written_as_its_text_and_checked_when_read()
    {
        var key = BlobKey.Temporary(_workspace, "upload-7");

        var json = JsonSerializer.Serialize(key);
        var back = JsonSerializer.Deserialize<BlobKey>(json);
        var bad = () => JsonSerializer.Deserialize<BlobKey>("\"../etc/passwd\"");

        json.Should().Be($"\"{key.Value}\"");
        back.Should().Be(key);
        bad.Should().Throw<JsonException>();
    }

    [Fact]
    public void BlobPrefix__selects_the_keys_under_it_and_no_others()
    {
        var other = WorkspaceId.New();
        var image = BlobKey.DocumentImage(_workspace, _document, "h", "png");

        BlobPrefix.ForWorkspace(_workspace).Value.Should().Be($"ws/{_workspace}/");
        BlobPrefix.ForWorkspace(_workspace).Contains(image).Should().BeTrue();
        BlobPrefix.ForWorkspace(other).Contains(image).Should().BeFalse();
        BlobPrefix.ForDocument(_workspace, _document).Contains(image).Should().BeTrue();
        BlobPrefix.ForDocument(_workspace, DocumentId.New()).Contains(image).Should().BeFalse();
        BlobPrefix.ForRun(_workspace, _run).Contains(BlobKey.Run(_workspace, _run, "f")).Should().BeTrue();
        BlobPrefix.Temporary(_workspace).Contains(BlobKey.Temporary(_workspace, "t")).Should().BeTrue();
        BlobPrefix.ModelPack("default").Contains(BlobKey.ModelPack("default", "layout.onnx")).Should().BeTrue();
        BlobPrefix.ModelPack("default").ToString().Should().Be("platform/models/default/");
    }

    [Fact]
    public void BlobPrefix__the_default_selects_nothing_and_an_empty_id_is_refused()
    {
        var acts = new Func<BlobPrefix>[]
        {
            () => BlobPrefix.ForWorkspace(default),
            () => BlobPrefix.ForDocument(_workspace, default),
            () => BlobPrefix.ForRun(_workspace, default),
            () => BlobPrefix.ModelPack("../x"),
            () => BlobPrefix.ModelPack(null!),
        };

        default(BlobPrefix).IsEmpty.Should().BeTrue();
        default(BlobPrefix).ToString().Should().BeEmpty();
        default(BlobPrefix).Contains(BlobKey.Temporary(_workspace, "t")).Should().BeFalse();
        BlobPrefix.ForWorkspace(_workspace).Contains(default).Should().BeFalse();
        foreach (var act in acts)
        {
            act.Should().Throw<ArgumentException>();
        }
    }

    [Fact]
    public void ByteRange__knows_its_last_byte_and_refuses_what_is_not_a_range()
    {
        var negativeOffset = () => new ByteRange(-1);
        var noLength = () => new ByteRange(0, 0);

        new ByteRange(10, 5).End.Should().Be(14);
        new ByteRange(10).End.Should().BeNull();
        new ByteRange(10).Length.Should().BeNull();
        negativeOffset.Should().Throw<ArgumentOutOfRangeException>();
        noLength.Should().Throw<ArgumentOutOfRangeException>();
    }
}
