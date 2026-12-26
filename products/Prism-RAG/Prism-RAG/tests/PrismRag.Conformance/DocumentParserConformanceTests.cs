using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conformance;

/// <summary>A file the parser kit reads, with the golden form of what the parser must make of it.</summary>
/// <param name="Path">The file, in the source tree, so that a golden file written beside it is committed with it.</param>
/// <param name="Options">How it is parsed.</param>
public sealed record ParserFixtureFile(string Path, ParserOptions Options)
{
    /// <summary>The golden parsed document beside the file: its name with <c>.parsed.json</c> added.</summary>
    public string GoldenPath => Path + ".parsed.json";

    /// <summary>The name of the file, for messages.</summary>
    public string Name => System.IO.Path.GetFileName(Path);

    /// <summary>The fixture files of a folder of the solution, matching a pattern, in ordinal order, each parsed with the options given.</summary>
    /// <param name="folder">The folder, relative to the solution root.</param>
    /// <param name="pattern">The pattern of the file names, such as <c>*.md</c>.</param>
    /// <param name="options">The options; the defaults when null.</param>
    public static IReadOnlyList<ParserFixtureFile> In(string folder, string pattern, ParserOptions? options = null) =>
        [.. Directory.GetFiles(SolutionRoot.Combine(folder), pattern).Where(path => !path.EndsWith(".parsed.json", StringComparison.Ordinal)).Order(StringComparer.Ordinal).Select(path => new ParserFixtureFile(path, options ?? new ParserOptions()))];
}

/// <summary>The root of the solution, found from the test's output folder upwards by its solution file.</summary>
public static class SolutionRoot
{
    private static readonly Lazy<string> _root = new(() =>
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "PrismRag.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The solution root, the folder of PrismRag.slnx, is not above the test's output folder.");
    });

    /// <summary>A path below the solution root.</summary>
    public static string Combine(string relative) => Path.GetFullPath(Path.Combine(_root.Value, relative));
}

/// <summary>The golden form of parsed documents: canonical JSON with the volatile values scrubbed and positions rounded.</summary>
public static class ParsedDocumentGolden
{
    /// <summary>The environment variable that rewrites the golden files instead of comparing them.</summary>
    public const string UpdateVariable = "PRISM_RAG_UPDATE_GOLDEN";

    /// <summary>The canonical JSON of a parsed document, with the keys of stored images scrubbed.</summary>
    public static string Canonical(ParsedDocument document) => Canonical(ParsedDocumentSerializer.Serialize(document));

    /// <summary>The canonical form of the JSON text of a parsed document.</summary>
    public static string Canonical(string json)
    {
        var node = JsonNode.Parse(json)!;
        if (node["images"] is JsonArray images)
        {
            foreach (var image in images.OfType<JsonObject>())
            {
                image["key"] = "<scrubbed>";
            }
        }

        RoundPositions(node);
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).ReplaceLineEndings("\n") + "\n";
    }

    /// <summary>How far a position's edge may lie from its golden value, in points.</summary>
    public const double EdgeTolerance = 0.05;

    /// <summary>
    /// The first place two canonical documents differ, as its JSON path and both values, or null when they match. A
    /// position's edges match within <see cref="EdgeTolerance"/>: text measured on another platform's graphics library
    /// lands a few thousandths of a point away, which no reader of a position can see, and rounding alone would still
    /// split two such values across a boundary.
    /// </summary>
    public static string? Difference(string actual, string expected) => Difference(JsonNode.Parse(actual), JsonNode.Parse(expected), "$", null);

    private static string? Difference(JsonNode? actual, JsonNode? expected, string path, string? name)
    {
        switch (actual, expected)
        {
            case (JsonObject left, JsonObject right):
                foreach (var key in left.Select(pair => pair.Key).Union(right.Select(pair => pair.Key), StringComparer.Ordinal))
                {
                    if (!left.ContainsKey(key) || !right.ContainsKey(key))
                    {
                        return $"{path}.{key} is {(left.ContainsKey(key) ? "extra" : "missing")}";
                    }

                    if (Difference(left[key], right[key], $"{path}.{key}", key) is { } found)
                    {
                        return found;
                    }
                }

                return null;
            case (JsonArray left, JsonArray right):
                if (left.Count != right.Count)
                {
                    return $"{path} has {left.Count} items, not {right.Count}";
                }

                for (var i = 0; i < left.Count; i++)
                {
                    if (Difference(left[i], right[i], $"{path}[{i}]", null) is { } found)
                    {
                        return found;
                    }
                }

                return null;
            case (JsonValue left, JsonValue right) when name is "left" or "top" or "right" or "bottom" && left.TryGetValue<double>(out var a) && right.TryGetValue<double>(out var b):
                return Math.Abs(a - b) <= EdgeTolerance ? null : $"{path} is {a}, not {b}";
            default:
                return JsonNode.DeepEquals(actual, expected) ? null : $"{path} is {actual?.ToJsonString() ?? "null"}, not {expected?.ToJsonString() ?? "null"}";
        }
    }

    // A position's edges to a hundredth of a point, so that a golden file written on one platform reads the same on another.
    private static void RoundPositions(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject value:
                foreach (var (name, child) in value.ToList())
                {
                    if (name is "left" or "top" or "right" or "bottom" && child is JsonValue number && number.TryGetValue<double>(out var edge))
                    {
                        value[name] = Math.Round(edge, 2, MidpointRounding.AwayFromZero);
                    }
                    else
                    {
                        RoundPositions(child);
                    }
                }

                break;
            case JsonArray items:
                foreach (var item in items)
                {
                    RoundPositions(item);
                }

                break;
        }
    }
}

/// <summary>The fixture of <c>TCK-PARSER</c>.</summary>
public abstract class DocumentParserFixture : ConformanceFixture
{
    /// <summary>The parser under test.</summary>
    public abstract IDocumentParser Parser { get; }

    /// <summary>The files with golden outputs. Each format the parser reads should have at least three.</summary>
    public abstract IReadOnlyList<ParserFixtureFile> Files { get; }

    /// <summary>The request the kit sends, with what the parser stage would add, such as models or rendered pages.</summary>
    public virtual ParseRequest Prepare(ParseRequest request) => request;

    /// <summary>Bytes the parser must refuse as malformed with <see cref="PermanentPortException"/>, with the extension they claim; none when every input is acceptable to it.</summary>
    public virtual IReadOnlyList<(string Extension, byte[] Content)> MalformedInputs => [];
}

/// <summary>
/// <c>TCK-PARSER</c> (design document 03, section 12): what every document parser must do. Each fixture file parses to
/// its golden document, compared as canonical JSON with the volatile values (image keys) scrubbed and a position's edges
/// within a twentieth of a point; blocks are in
/// reading order; positions lie inside their pages; progress is reported; cancellation is honoured; malformed input
/// fails with <see cref="PermanentPortException"/>, never with another exception. A golden file is written, not
/// compared, when the environment variable <c>PRISM_RAG_UPDATE_GOLDEN</c> is <c>1</c>; it is then reviewed and
/// committed with the fixture.
/// </summary>
/// <typeparam name="TFixture">The fixture that creates the parser.</typeparam>
public abstract class DocumentParserConformanceTests<TFixture>(TFixture fixture) : ConformanceTests<TFixture>(fixture)
    where TFixture : DocumentParserFixture
{
    private static readonly WorkspaceId _workspace = WorkspaceId.New();

    [Fact]
    public async Task Golden__each_fixture_parses_to_its_golden_document()
    {
        Fixture.Files.Should().NotBeEmpty("a parser is tested on files");
        var update = Environment.GetEnvironmentVariable(ParsedDocumentGolden.UpdateVariable) == "1";
        foreach (var file in Fixture.Files)
        {
            var actual = ParsedDocumentGolden.Canonical(await ParseAsync(file));
            if (update)
            {
                await File.WriteAllTextAsync(file.GoldenPath, actual, Cancellation);
            }

            File.Exists(file.GoldenPath).Should().BeTrue($"the golden file of {file.Name} exists; set {ParsedDocumentGolden.UpdateVariable}=1 to write it");
            var expected = ParsedDocumentGolden.Canonical(await File.ReadAllTextAsync(file.GoldenPath, Cancellation));
            ParsedDocumentGolden.Difference(actual, expected).Should().BeNull($"{file.Name} parses to its golden document");
        }
    }

    [Fact]
    public async Task Order__blocks_are_in_reading_order_and_positions_inside_their_pages()
    {
        foreach (var file in Fixture.Files)
        {
            var document = await ParseAsync(file);

            document.Blocks.Select(block => block.Order).Should().BeInAscendingOrder($"of {file.Name}").And.OnlyHaveUniqueItems();
            document.Info.ParserId.Should().Be(Fixture.Parser.Descriptor.Id);
            foreach (var position in document.Blocks.Select(block => block.Position).OfType<Position>())
            {
                position.PageIndex.Should().BeInRange(0, (document.Info.PageCount ?? int.MaxValue) - 1, $"of {file.Name}");
                position.Box.Width.Should().BeGreaterThanOrEqualTo(0);
                position.Box.Height.Should().BeGreaterThanOrEqualTo(0);
            }
        }
    }

    [Fact]
    public async Task Progress__is_reported_and_ends_complete()
    {
        var reports = new List<StageProgress>();

        await ParseAsync(Fixture.Files[0], new SynchronousProgress(reports.Add));

        reports.Should().NotBeEmpty();
        reports.Select(report => report.Fraction).Should().BeInAscendingOrder().And.OnlyContain(fraction => fraction >= 0 && fraction <= 1);
        reports[^1].Fraction.Should().Be(1);
    }

    [Fact]
    public async Task Cancellation__is_honoured()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = () => ParseAsync(Fixture.Files[0], cancellationToken: cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Malformed_input__fails_with_a_permanent_error()
    {
        foreach (var (extension, content) in Fixture.MalformedInputs)
        {
            using var stream = new MemoryStream(content);
            var request = Fixture.Prepare(Request($"malformed.{extension}", extension, stream, new ParserOptions()));

            var act = () => Fixture.Parser.ParseAsync(request, new SynchronousProgress(_ => { }), Cancellation);

            await act.Should().ThrowAsync<PermanentPortException>($"a malformed .{extension} file is refused");
        }
    }

    [Fact]
    public void Descriptor__names_the_formats_it_reads_and_accepts_its_fixtures()
    {
        var descriptor = Fixture.Parser.Descriptor;

        descriptor.Id.Should().NotBeNullOrWhiteSpace();
        descriptor.Formats.Should().NotBeEmpty().And.OnlyContain(format => !format.Any(char.IsUpper) && !format.StartsWith('.'));
        foreach (var file in Fixture.Files)
        {
            var extension = Extension(file.Path);
            descriptor.Formats.Should().Contain(extension);
            Fixture.Parser.CanParse(new SourceFileInfo(file.Name, extension, new FileInfo(file.Path).Length), file.Options).Should().BeTrue();
        }
    }

    private static string Extension(string path) => string.Concat(Path.GetExtension(path).TrimStart('.').Select(char.ToLowerInvariant));

    private static ParseRequest Request(string name, string extension, Stream content, ParserOptions options) => new()
    {
        Workspace = _workspace,
        Document = DocumentId.New(),
        File = new SourceFileInfo(name, extension, content.CanSeek ? content.Length : 0),
        Content = content,
        Options = options,
    };

    private async Task<ParsedDocument> ParseAsync(ParserFixtureFile file, IProgress<StageProgress>? progress = null, CancellationToken? cancellationToken = null)
    {
        await using var content = File.OpenRead(file.Path);
        return await Fixture.Parser.ParseAsync(Fixture.Prepare(Request(file.Name, Extension(file.Path), content, file.Options)), progress ?? new SynchronousProgress(_ => { }), cancellationToken ?? Cancellation);
    }

    /// <summary>Progress reported on the caller's thread, in order, unlike <see cref="Progress{T}"/>.</summary>
    private sealed class SynchronousProgress(Action<StageProgress> report) : IProgress<StageProgress>
    {
        public void Report(StageProgress value) => report(value);
    }
}
