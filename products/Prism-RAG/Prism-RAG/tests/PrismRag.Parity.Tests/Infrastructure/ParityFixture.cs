using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace PrismRag.Parity.Tests.Infrastructure;

/// <summary>
/// The fixtures of the parity suite (C0.3), under <c>tests/fixtures/parity</c>: each is a JSON document that names the
/// tag of the fixed point it was recorded at. With <see cref="RecordVariable"/> set to <c>1</c> a test writes its fixture;
/// otherwise it compares what the path under test gives with the fixture, byte for byte.
/// </summary>
internal static class ParityFixture
{
    /// <summary>The git tag of the fixed point the fixtures were recorded at, which every fixture names.</summary>
    public const string RecordedAt = "prism-rag-platform-fixed-point";

    /// <summary>The environment variable that makes the tests record instead of compare.</summary>
    public const string RecordVariable = "PRISM_RAG_PARITY_RECORD";

    private static readonly JsonSerializerOptions _json = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    private static readonly Lazy<string> _solutionRoot = new(FindSolutionRoot);

    /// <summary>True when the tests record their fixtures.</summary>
    public static bool Recording => Environment.GetEnvironmentVariable(RecordVariable) == "1";

    /// <summary>The solution root, <c>Prism-RAG/</c>.</summary>
    public static string SolutionRoot => _solutionRoot.Value;

    /// <summary>The shared fixtures, <c>tests/fixtures</c>.</summary>
    public static string FixturesRoot => Path.Combine(SolutionRoot, "tests", "fixtures");

    /// <summary>The parity fixtures, <c>tests/fixtures/parity</c>.</summary>
    public static string ParityRoot => Path.Combine(FixturesRoot, "parity");

    /// <summary>The full path of a file given relative to <c>tests/fixtures</c>, with forward slashes.</summary>
    public static string Fixture(string relative) => Path.Combine(FixturesRoot, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The SHA-256 of a text's UTF-8 bytes, in lower-case hexadecimal.</summary>
    public static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>The SHA-256 of bytes, in lower-case hexadecimal.</summary>
    public static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>A score as the fixtures keep it: rounded to six decimals.</summary>
    public static double Score(double value) => Math.Round(value, 6, MidpointRounding.AwayFromZero);

    /// <summary>The fixture's text: the content after the <c>recordedAt</c> field, indented, with a final new line.</summary>
    public static string Render(JsonObject content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var document = new JsonObject { ["recordedAt"] = RecordedAt };
        foreach (var (name, value) in content.ToList())
        {
            content.Remove(name);
            document[name] = value;
        }

        return document.ToJsonString(_json) + "\n";
    }

    /// <summary>
    /// Records the fixture at the path (relative to <c>tests/fixtures/parity</c>) when recording; otherwise fails unless
    /// the fixture holds exactly what the path under test gave.
    /// </summary>
    public static void Verify(string relative, JsonObject content)
    {
        var actual = Render(content);
        var path = Path.Combine(ParityRoot, relative.Replace('/', Path.DirectorySeparatorChar));
        if (Recording)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, actual, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return;
        }

        File.Exists(path).Should().BeTrue($"the fixture {relative} is recorded; record it with {RecordVariable}=1");
        var expected = File.ReadAllText(path, Encoding.UTF8).ReplaceLineEndings("\n");
        if (expected != actual)
        {
            Assert.Fail($"The path under test no longer gives what the fixture {relative} recorded at {RecordedAt}.\n{FirstDifference(expected, actual)}");
        }
    }

    // The first line that differs, with its number, for a failure a person can read.
    private static string FirstDifference(string expected, string actual)
    {
        var left = expected.Split('\n');
        var right = actual.Split('\n');
        for (var index = 0; index < Math.Max(left.Length, right.Length); index++)
        {
            var was = index < left.Length ? left[index] : "(end of the fixture)";
            var now = index < right.Length ? right[index] : "(end of the output)";
            if (was != now)
            {
                return $"Line {index + 1}:\n  recorded: {was}\n  now:      {now}";
            }
        }

        return "The texts differ only in their line endings.";
    }

    private static string FindSolutionRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "PrismRag.slnx")) && Directory.Exists(Path.Combine(directory.FullName, "tests", "fixtures", "corpus")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The solution root, with tests/fixtures/corpus, was not found above the test assembly.");
    }
}
