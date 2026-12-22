using System.Globalization;
using System.Reflection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Testing.Data;

/// <summary>
/// Builders for the things tests need all the time. Each gives a valid object from as little as a test cares
/// about, so a test says <c>A.Chunk(document, 0, "text")</c> and not twelve lines of set-up. Read it as "a
/// chunk", "a record", "a manifest".
/// </summary>
public static class A
{
    private static int _numbers;

    /// <summary>A parsed document: a level-one heading with the title, then one paragraph for each text.</summary>
    public static ParsedDocument ParsedDocument(string title, params string[] paragraphs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(paragraphs);

        List<Block> blocks = [new HeadingBlock(1, title) { Order = 0 }];
        blocks.AddRange(paragraphs.Select((text, index) => new ParagraphBlock(text) { Order = index + 1 }));

        return new ParsedDocument
        {
            Info = new DocumentInfo { SourceFormat = "txt", ParserId = "test", ParserVersion = "1.0", Title = title, Language = "en" },
            Blocks = blocks,
        };
    }

    /// <summary>A chunk with the id its content gives it.</summary>
    public static Chunk Chunk(DocumentId document, int ordinal, string text, ChunkKind kind = ChunkKind.Text) => new()
    {
        Id = Abstractions.Documents.Chunk.ComputeId(document, kind, ordinal, text),
        Kind = kind,
        Ordinal = ordinal,
        Text = text,
        TokenCount = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length,
    };

    /// <summary>An index record with a text, available to search, and whatever other fields a test adds.</summary>
    public static IndexRecord Record(
        WorkspaceId workspace,
        DatasetId dataset,
        string id,
        string text,
        ReadOnlyMemory<float> vector = default,
        Action<IDictionary<string, object?>>? fields = null)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [IndexFields.Kind] = "chunk",
            [IndexFields.Text] = text,
            [IndexFields.Available] = true,
        };
        fields?.Invoke(values);

        return new IndexRecord { Id = id, Workspace = workspace, Dataset = dataset, Generation = 1, Fields = values, Vector = vector };
    }

    /// <summary>A valid plugin manifest for the given ports.</summary>
    public static PluginManifest Manifest(string id, params PortId[] implements) => new()
    {
        Id = id,
        DisplayName = id,
        Version = new Version(1, 0, 0),
        ContractVersion = ContractVersion.Current,
        Implements = implements,
    };

    /// <summary>A job for a queue, with an id of its own unless one is given.</summary>
    public static JobEnvelope Job(string queue, string? id = null, string type = "test.job") => new()
    {
        JobId = id ?? Next("job"),
        Queue = queue,
        JobType = type,
    };

    /// <summary>An integration event of the given type, with an id of its own.</summary>
    public static IntegrationEvent Event(string type, string payload = "{}", WorkspaceId? workspace = null) => new()
    {
        Id = Next("evt"),
        Type = type,
        OccurredAt = TimeProvider.System.GetUtcNow(),
        Payload = payload,
        Workspace = workspace,
    };

    // Counted, so that the ids of one test run read in the order they were made.
    private static string Next(string prefix) => string.Create(CultureInfo.InvariantCulture, $"{prefix}-{Interlocked.Increment(ref _numbers):D4}");
}

/// <summary>
/// The fixture files that ship with the toolkit: small documents of the common formats, for tests that
/// need "some PDF" or "some table". They are embedded in the assembly, so they are there wherever it is.
/// </summary>
public static class Fixtures
{
    private const string Prefix = "PrismRag.Testing.Fixtures.Documents.";
    private static readonly Assembly _assembly = typeof(Fixtures).Assembly;

    /// <summary>The names of the fixture documents, for example <c>report.pdf</c>.</summary>
    public static IReadOnlyList<string> Documents { get; } =
        [.. _assembly.GetManifestResourceNames().Where(name => name.StartsWith(Prefix, StringComparison.Ordinal)).Select(name => name[Prefix.Length..]).Order(StringComparer.Ordinal)];

    /// <summary>Opens a fixture document. The caller disposes the stream.</summary>
    /// <exception cref="FileNotFoundException">There is no fixture with that name. The message lists the ones there are.</exception>
    public static Stream Document(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _assembly.GetManifestResourceStream(Prefix + name)
            ?? throw new FileNotFoundException($"There is no fixture document '{name}'. The fixtures are: {string.Join(", ", Documents)}.", name);
    }

    /// <summary>The bytes of a fixture document.</summary>
    public static byte[] DocumentBytes(string name)
    {
        using var stream = Document(name);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
