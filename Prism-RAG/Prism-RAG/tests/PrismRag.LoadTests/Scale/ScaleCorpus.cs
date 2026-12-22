using System.Globalization;
using PrismRag.Abstractions.Search;
using PrismRag.LoadTests.Harness;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.LoadTests.Scale;

/// <summary>
/// The shape of a scale corpus (WP-10.4, NFR-SCALE-003 and 005): chunks written straight to a search store, spread over
/// the workspaces of a <see cref="TenantPopulation"/> in documents of <see cref="ChunksPerDocument"/> chunks, with
/// vectors drawn around <see cref="Topics"/> topics (<see cref="ClusteredVectors"/>).
/// </summary>
/// <param name="Name">Its name, which reports carry.</param>
/// <param name="Chunks">Every chunk of the corpus.</param>
/// <param name="Workspaces">The workspaces it is spread over; each holds at least one document.</param>
/// <param name="Dimensions">The width of the vectors.</param>
/// <param name="ChunksPerDocument">The chunks of a document; the last document may have fewer.</param>
/// <param name="Topics">The topics the vectors cluster around.</param>
/// <param name="Seed">The seed: the same seed writes the same corpus on every machine.</param>
public sealed record ScaleCorpusSpec(string Name, long Chunks, int Workspaces, int Dimensions = 1_024, int ChunksPerDocument = 20, int Topics = 4_096, int Seed = 20_261_207)
{
    /// <summary>The plan's corpus: 100 million chunks of 1,024 dimensions over 10,000 workspaces.</summary>
    public static ScaleCorpusSpec Full { get; } = new("scale-100m", 100_000_000, 10_000);

    /// <summary>The documents.</summary>
    public long Documents => (Chunks + ChunksPerDocument - 1) / ChunksPerDocument;

    /// <summary>The same corpus at another size, for a machine that cannot hold the plan's.</summary>
    public ScaleCorpusSpec Scaled(long chunks, int? workspaces = null) => this with
    {
        Name = "scale-" + Label(chunks),
        Chunks = chunks,
        Workspaces = workspaces ?? Workspaces,
    };

    /// <summary>A count as a short label: <c>1m</c>, <c>250k</c>, <c>100m</c>.</summary>
    public static string Label(long count) => count switch
    {
        >= 1_000_000 when count % 1_000_000 == 0 => string.Create(CultureInfo.InvariantCulture, $"{count / 1_000_000}m"),
        >= 1_000 when count % 1_000 == 0 => string.Create(CultureInfo.InvariantCulture, $"{count / 1_000}k"),
        _ => count.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>Why the spec cannot be generated, or null.</summary>
    public string? Problem() =>
        Chunks < 1 || Workspaces < 1 || Dimensions < 8 || ChunksPerDocument < 1 || Topics < 1 ? "Every count of the corpus is positive (and 8 dimensions at least)."
        : Documents < Workspaces ? string.Create(CultureInfo.InvariantCulture, $"{Chunks} chunks in documents of {ChunksPerDocument} make {Documents} documents, fewer than the {Workspaces} workspaces, each of which holds one.")
        : null;
}

/// <summary>
/// The multi-tenant generator (WP-10.4): the workspaces of a deployment, each with its id, its datasets (one to three) and
/// its share of the corpus. Sizes follow Zipf's law, as tenants' sizes do: with 10,000 workspaces the largest holds about
/// a tenth of the corpus and the smallest one document. The first document of the corpus goes to workspace 0, the second
/// to workspace 1 and so on until every workspace has one; each later document goes to a workspace drawn by size at a point
/// of a low-discrepancy sequence, so that every prefix of the documents is spread over the workspaces as the whole is.
/// Nothing is held per document or chunk: the population holds a few numbers a workspace.
/// </summary>
public sealed class TenantPopulation
{
    /// <summary>Zipf's exponent of the tenants' sizes.</summary>
    public const double SizeExponent = 1.0;

    // The golden ratio's fractional part: the step of the low-discrepancy (Weyl) sequence.
    private const double Step = 0.618_033_988_749_894_8;

    private readonly Guid[] _ids;
    private readonly DatasetId[][] _datasets;
    private readonly double[] _cumulative;
    private readonly double _offset;

    /// <summary>Generates the population of the corpus given.</summary>
    public TenantPopulation(ScaleCorpusSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.Problem() is { } problem)
        {
            throw new ArgumentException(problem, nameof(spec));
        }

        Spec = spec;
        _ids = new Guid[spec.Workspaces];
        _datasets = new DatasetId[spec.Workspaces][];
        _cumulative = new double[spec.Workspaces];
        var total = 0.0;
        for (var index = 0; index < spec.Workspaces; index++)
        {
            _ids[index] = Mix.Guid(spec.Seed, 1, index);
            var datasets = 1 + (int)(Mix.Hash(spec.Seed, 2, index) % 3);
            _datasets[index] = [.. Enumerable.Range(0, datasets).Select(dataset => DatasetId.FromGuid(Mix.Guid(spec.Seed, 3, ((long)index << 8) | (uint)dataset)))];
            total += 1 / Math.Pow(index + 1, SizeExponent);
            _cumulative[index] = total;
        }

        for (var index = 0; index < spec.Workspaces; index++)
        {
            _cumulative[index] /= total;
        }

        _offset = Mix.Unit(spec.Seed, 4, 0);
    }

    /// <summary>The corpus.</summary>
    public ScaleCorpusSpec Spec { get; }

    /// <summary>The workspaces.</summary>
    public int Count => _ids.Length;

    /// <summary>The id of a workspace.</summary>
    public WorkspaceId Workspace(int index) => WorkspaceId.FromGuid(_ids[index]);

    /// <summary>The datasets of a workspace.</summary>
    public IReadOnlyList<DatasetId> Datasets(int index) => _datasets[index];

    /// <summary>The scope of every dataset of a workspace, as an assistant over all of them searches.</summary>
    public IndexScope Scope(int index) => new(Workspace(index), _datasets[index]);

    /// <summary>The workspace a document belongs to.</summary>
    public int WorkspaceOf(long document)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(document);
        if (document < Count)
        {
            return (int)document;
        }

        var point = ((document - Count) * Step) + _offset;
        var found = Array.BinarySearch(_cumulative, point - Math.Floor(point));
        return Math.Min(Count - 1, found < 0 ? ~found : found);
    }

    /// <summary>The dataset of a document, among its workspace's.</summary>
    public DatasetId DatasetOf(long document)
    {
        var datasets = _datasets[WorkspaceOf(document)];
        return datasets[(int)(Mix.Hash(Spec.Seed, 5, document) % (ulong)datasets.Length)];
    }

    /// <summary>The chunks each workspace holds, counted over the documents: a pass over them, no more memory than the result.</summary>
    public long[] ChunksPerWorkspace()
    {
        var chunks = new long[Count];
        for (long document = 0; document < Spec.Documents; document++)
        {
            chunks[WorkspaceOf(document)] += ScaleCorpus.ChunksOf(Spec, document);
        }

        return chunks;
    }
}

/// <summary>
/// Vectors that cluster as embeddings of real text do, rather than spread evenly over the sphere: every vector leans toward
/// one shared direction (embedding spaces are anisotropic: unrelated texts are not orthogonal); each document sits near a
/// topic of its workspace, drawn from the workspace's own few topics, which are drawn from all topics by popularity; each
/// chunk sits near its document. With the weights here, two chunks of one document have a cosine of about 0.73, of one
/// topic about 0.58, and of different topics about 0.15. Only the topics' centres are held (topics × dimensions floats);
/// every other vector is computed again from the seed when it is asked for.
/// </summary>
public sealed class ClusteredVectors
{
    /// <summary>The weight of the shared direction.</summary>
    public const float SharedWeight = 0.6f;

    /// <summary>How far a document lies from its topic's centre.</summary>
    public const float DocumentSpread = 0.6f;

    /// <summary>How far a chunk lies from its document.</summary>
    public const float ChunkSpread = 0.8f;

    /// <summary>How far a question lies from the chunk it asks about.</summary>
    public const float QuestionSpread = 0.5f;

    private const double TopicExponent = 0.8;

    private readonly float[] _centres;
    private readonly float[] _shared;
    private readonly double[] _popularity;

    /// <summary>Draws the topics of the corpus given.</summary>
    public ClusteredVectors(ScaleCorpusSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        Spec = spec;
        Dimensions = spec.Dimensions;
        _shared = new float[Dimensions];
        UnitNoise(_shared, Mix.Hash(spec.Seed, 10, 0));
        _centres = new float[spec.Topics * Dimensions];
        for (var topic = 0; topic < spec.Topics; topic++)
        {
            UnitNoise(_centres.AsSpan(topic * Dimensions, Dimensions), Mix.Hash(spec.Seed, 11, topic));
        }

        _popularity = new double[spec.Topics];
        var total = 0.0;
        for (var topic = 0; topic < spec.Topics; topic++)
        {
            total += 1 / Math.Pow(topic + 1, TopicExponent);
            _popularity[topic] = total;
        }

        for (var topic = 0; topic < spec.Topics; topic++)
        {
            _popularity[topic] /= total;
        }
    }

    /// <summary>The corpus.</summary>
    public ScaleCorpusSpec Spec { get; }

    /// <summary>The width of the vectors.</summary>
    public int Dimensions { get; }

    /// <summary>How many topics a workspace writes about: 8 to 64.</summary>
    public int TopicsOfWorkspace(int workspace) => 8 + (int)(Mix.Hash(Spec.Seed, 12, workspace) % 57);

    /// <summary>The topic of a document: one of its workspace's, the first ones more often.</summary>
    public int TopicOf(int workspace, long document)
    {
        var count = TopicsOfWorkspace(workspace);
        var pick = Mix.Unit(Spec.Seed, 13, document);
        var slot = (int)(count * pick * pick);
        var found = Array.BinarySearch(_popularity, Mix.Unit(Spec.Seed, 14, ((long)workspace << 7) | (uint)slot));
        return Math.Min(Spec.Topics - 1, found < 0 ? ~found : found);
    }

    /// <summary>Writes the unit vector of a chunk.</summary>
    public void Chunk(Span<float> vector, int workspace, long document, long chunk)
    {
        if (vector.Length != Dimensions)
        {
            throw new ArgumentException("The vector has the wrong width.", nameof(vector));
        }

        var centre = _centres.AsSpan(TopicOf(workspace, document) * Dimensions, Dimensions);
        Span<float> noise = Dimensions <= 4_096 ? stackalloc float[Dimensions] : new float[Dimensions];
        for (var index = 0; index < Dimensions; index++)
        {
            vector[index] = (SharedWeight * _shared[index]) + centre[index];
        }

        UnitNoise(noise, Mix.Hash(Spec.Seed, 15, document));
        Add(vector, noise, DocumentSpread);
        UnitNoise(noise, Mix.Hash(Spec.Seed, 16, chunk));
        Add(vector, noise, ChunkSpread);
        Normalise(vector);
    }

    /// <summary>The unit vector of a question about a chunk: near it, as a question is near the passage that answers it.</summary>
    public float[] Question(int workspace, long document, long chunk, int question)
    {
        var vector = new float[Dimensions];
        Chunk(vector, workspace, document, chunk);
        var noise = new float[Dimensions];
        UnitNoise(noise, Mix.Hash(Spec.Seed, 17, ((long)question << 40) ^ chunk));
        Add(vector, noise, QuestionSpread);
        Normalise(vector);
        return vector;
    }

    /// <summary>The cosine of two unit vectors.</summary>
    public static double Cosine(ReadOnlySpan<float> first, ReadOnlySpan<float> second)
    {
        var sum = 0.0;
        for (var index = 0; index < first.Length; index++)
        {
            sum += first[index] * second[index];
        }

        return sum;
    }

    private static void Add(Span<float> vector, ReadOnlySpan<float> noise, float weight)
    {
        for (var index = 0; index < vector.Length; index++)
        {
            vector[index] += weight * noise[index];
        }
    }

    // A direction drawn evenly enough from the sphere: in a thousand dimensions a vector of independent uniform values
    // points in nearly every direction alike, and costs less to draw than a Gaussian.
    private static void UnitNoise(Span<float> into, ulong seed)
    {
        var random = new SplitMix(seed);
        for (var index = 0; index < into.Length; index++)
        {
            into[index] = random.NextSigned();
        }

        Normalise(into);
    }

    private static void Normalise(Span<float> vector)
    {
        var sum = 0.0;
        foreach (var value in vector)
        {
            sum += value * value;
        }

        var scale = (float)(1 / Math.Sqrt(sum));
        for (var index = 0; index < vector.Length; index++)
        {
            vector[index] *= scale;
        }
    }
}

/// <summary>A question of a scale run: the workspace it searches, the chunk it asks about, its words and its vector.</summary>
/// <param name="Workspace">The workspace, by index in the population.</param>
/// <param name="Scope">Every dataset of the workspace.</param>
/// <param name="Chunk">The id of the chunk it was drawn from, which a good answer finds.</param>
/// <param name="Text">The question as a person asks it.</param>
/// <param name="Terms">The words the keyword leg searches: the document's code and two rare words of the chunk.</param>
/// <param name="Vector">Its embedding.</param>
public sealed record ScaleQuestion(int Workspace, IndexScope Scope, string Chunk, string Text, IReadOnlyList<string> Terms, ReadOnlyMemory<float> Vector);

/// <summary>
/// Writes a scale corpus as index records of the chunk collection (WP-10.4), chunk by chunk from its number, so that a
/// loader takes any range of numbers and the corpus is never held in memory: a chunk's workspace, dataset, document, text
/// and vector are all computed from the seed and the number. Text is drawn as the reference corpus draws it (Zipf's law
/// over 20,000 words, the document's code word in each chunk), so that keyword search meets real text's selectivity.
/// </summary>
public sealed class ScaleCorpus(ScaleCorpusSpec spec)
{
    private static readonly DateTimeOffset _written = new(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The corpus's shape.</summary>
    public ScaleCorpusSpec Spec { get; } = spec ?? throw new ArgumentNullException(nameof(spec));

    /// <summary>The workspaces.</summary>
    public TenantPopulation Population { get; } = new(spec);

    /// <summary>The vectors.</summary>
    public ClusteredVectors Vectors { get; } = new(spec);

    /// <summary>The chunks of a document: <see cref="ScaleCorpusSpec.ChunksPerDocument"/>, fewer for the last.</summary>
    public static int ChunksOf(ScaleCorpusSpec spec, long document)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var first = document * spec.ChunksPerDocument;
        return (int)Math.Clamp(spec.Chunks - first, 0, spec.ChunksPerDocument);
    }

    /// <summary>The id of a chunk's record.</summary>
    public static string RecordId(long chunk) => string.Create(CultureInfo.InvariantCulture, $"sc{chunk:D10}");

    /// <summary>The code word of a document, in each of its chunks.</summary>
    public string Code(long document) => string.Create(CultureInfo.InvariantCulture, $"scl{Spec.Seed % 1000:D3}x{document:D9}");

    /// <summary>The id of a document.</summary>
    public DocumentId Document(long document) => DocumentId.FromGuid(Mix.Guid(Spec.Seed, 20, document));

    /// <summary>The workspace of a chunk, by index in the population.</summary>
    public int WorkspaceOfChunk(long chunk) => Population.WorkspaceOf(chunk / Spec.ChunksPerDocument);

    /// <summary>The text of a chunk.</summary>
    public string Text(long chunk) => ReferenceCorpus.Passage(new Random(Mix.Seed32(Spec.Seed, 21, chunk)), Code(chunk / Spec.ChunksPerDocument));

    /// <summary>The records of the chunks numbered from <paramref name="from"/> up to <paramref name="to"/>, written as they are enumerated.</summary>
    public IEnumerable<IndexRecord> Records(long from, long to)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(from);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(to, Spec.Chunks);
        for (var chunk = from; chunk < to; chunk++)
        {
            yield return Record(chunk);
        }
    }

    /// <summary>The record of a chunk.</summary>
    public IndexRecord Record(long chunk)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(chunk);
        var document = chunk / Spec.ChunksPerDocument;
        var workspace = Population.WorkspaceOf(document);
        var vector = new float[Spec.Dimensions];
        Vectors.Chunk(vector, workspace, document, chunk);
        var code = Code(document);
        var text = Text(chunk);
        return new IndexRecord
        {
            Id = RecordId(chunk),
            Workspace = Population.Workspace(workspace),
            Dataset = Population.DatasetOf(document),
            Document = Document(document),
            Generation = 1,
            Fields = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [IndexFields.Kind] = "chunk",
                [IndexFields.Ordinal] = (int)(chunk % Spec.ChunksPerDocument),
                [IndexFields.Text] = text,
                [IndexFields.Title] = ReferenceCorpus.DocumentTitle(new Random(Mix.Seed32(Spec.Seed, 22, document)), code),
                [IndexFields.Available] = true,
                [IndexFields.Language] = "en",
                [IndexFields.TokenCount] = text.Length / 5,
                [IndexFields.ChunkId] = RecordId(chunk),
                [IndexFields.UpdatedAt] = _written,
            },
            Vector = vector,
        };
    }

    /// <summary>
    /// Questions of a run: each about a chunk drawn evenly from the corpus, so that the workspaces are asked in proportion
    /// to their size, as the larger tenants have more users; it names the chunk's document code and two of its rare words.
    /// </summary>
    public IEnumerable<ScaleQuestion> Questions(int count, int seed = 0)
    {
        for (var index = 0; index < count; index++)
        {
            var chunk = (long)(Mix.Hash(Spec.Seed ^ seed, 30, index) % (ulong)Spec.Chunks);
            yield return Question(chunk, index);
        }
    }

    /// <summary>A question about the chunk given.</summary>
    public ScaleQuestion Question(long chunk, int number)
    {
        var document = chunk / Spec.ChunksPerDocument;
        var workspace = Population.WorkspaceOf(document);
        var code = Code(document);
        var rare = ReferenceCorpus.RareWords(Text(chunk));
        var first = rare.Count > 0 ? rare[(int)(Mix.Hash(Spec.Seed, 31, number) % (ulong)rare.Count)] : "grid";
        var second = rare.Count > 1 ? rare.First(word => word != first) : "tariff";
        return new ScaleQuestion(
            workspace,
            Population.Scope(workspace),
            RecordId(chunk),
            $"What does {code} say about the {first} {second}?",
            [code, first, second],
            Vectors.Question(workspace, document, chunk, number));
    }
}

/// <summary>Seeded hashing: every value of the corpus is a function of the seed, a kind and a number.</summary>
internal static class Mix
{
    public static ulong Hash(int seed, int kind, long number)
    {
        var random = new SplitMix(unchecked(((ulong)(uint)seed << 32) ^ ((ulong)(uint)kind << 56) ^ (ulong)number));
        random.Next();
        return random.Next();
    }

    /// <summary>A number from 0 (inclusive) to 1 (exclusive).</summary>
    public static double Unit(int seed, int kind, long number) => (Hash(seed, kind, number) >> 11) * (1.0 / (1UL << 53));

    public static int Seed32(int seed, int kind, long number) => (int)(Hash(seed, kind, number) & 0x7fff_ffff);

    public static Guid Guid(int seed, int kind, long number)
    {
        Span<byte> bytes = stackalloc byte[16];
        BitConverter.TryWriteBytes(bytes, Hash(seed, kind, number));
        BitConverter.TryWriteBytes(bytes[8..], Hash(seed, kind + 100, number));

        // Version 4 and the RFC 4122 variant, as a random id has.
        bytes[7] = (byte)((bytes[7] & 0x0f) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        return new Guid(bytes);
    }
}

/// <summary>SplitMix64: a small, fast generator whose stream depends only on its seed.</summary>
internal struct SplitMix(ulong seed)
{
    private ulong _state = seed;

    public ulong Next()
    {
        var value = _state += 0x9e37_79b9_7f4a_7c15UL;
        value = (value ^ (value >> 30)) * 0xbf58_476d_1ce4_e5b9UL;
        value = (value ^ (value >> 27)) * 0x94d0_49bb_1331_11ebUL;
        return value ^ (value >> 31);
    }

    /// <summary>A value from -1 to 1.</summary>
    public float NextSigned() => (float)(((Next() >> 40) * (2.0 / (1UL << 24))) - 1.0);
}
