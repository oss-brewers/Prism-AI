using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.AI;

namespace PrismRag.Testing.Models;

/// <summary>
/// An embedding generator without a model. A text becomes a bag of its tokens: each token is hashed to one
/// dimension and adds or subtracts one there, and the vector is scaled to unit length. Texts that share words
/// are close and texts that share none are near orthogonal, which is all a retrieval test needs, and the same
/// text gives the same vector on every machine.
/// </summary>
public sealed class HashEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    /// <summary>The number of dimensions used unless told otherwise.</summary>
    public const int DefaultDimensions = 256;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, long> _calls = new();

    /// <summary>Creates a generator.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The number of dimensions is not positive.</exception>
    public HashEmbeddingGenerator(int dimensions = DefaultDimensions)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dimensions);
        Dimensions = dimensions;
    }

    /// <summary>The number of dimensions of every vector.</summary>
    public int Dimensions { get; }

    /// <summary>
    /// How many requests the generators of a width answered in this process, for a test that a step called no model: it
    /// gives its dataset a width no other test uses.
    /// </summary>
    public static long CallsFor(int dimensions) => _calls.GetValueOrDefault(dimensions);

    /// <summary>The texts that were embedded, in order.</summary>
    public IList<string> Requests { get; } = [];

    /// <summary>The vector of one text.</summary>
    public float[] Embed(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var vector = new float[Dimensions];
        foreach (var token in Tokens(text))
        {
            var hash = Fnv1a(token);
            vector[hash % (uint)Dimensions] += (hash & 0x8000_0000) == 0 ? 1f : -1f;
        }

        var length = MathF.Sqrt(vector.Sum(value => value * value));
        if (length > 0)
        {
            for (var index = 0; index < vector.Length; index++)
            {
                vector[index] /= length;
            }
        }

        return vector;
    }

    /// <inheritdoc />
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        cancellationToken.ThrowIfCancellationRequested();

        var texts = values.ToArray();
        _calls.AddOrUpdate(Dimensions, 1, (_, count) => count + 1);
        lock (Requests)
        {
            foreach (var text in texts)
            {
                Requests.Add(text);
            }
        }

        var embeddings = new GeneratedEmbeddings<Embedding<float>>(texts.Select(text => new Embedding<float>(Embed(text)) { ModelId = "hash" }))
        {
            Usage = new UsageDetails { InputTokenCount = texts.Sum(text => (long)Tokens(text).Count()) },
        };
        return Task.FromResult(embeddings);
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }

    /// <summary>Lower-case runs of letters and digits. A character of a script without spaces is a token of its own.</summary>
    internal static IEnumerable<string> Tokens(string text)
    {
        var builder = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsIdeograph(rune))
            {
                if (builder.Length > 0)
                {
                    yield return builder.ToString();
                    builder.Clear();
                }

                yield return rune.ToString();
            }
            else if (Rune.IsLetterOrDigit(rune))
            {
                builder.Append(Rune.ToLowerInvariant(rune));
            }
            else if (builder.Length > 0)
            {
                yield return builder.ToString();
                builder.Clear();
            }
        }

        if (builder.Length > 0)
        {
            yield return builder.ToString();
        }
    }

    internal static bool IsIdeograph(Rune rune) =>
        rune.Value is (>= 0x3040 and <= 0x30FF) or (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xAC00 and <= 0xD7AF) or (>= 0x20000 and <= 0x2FA1F);

    // string.GetHashCode differs from process to process; this does not.
    private static uint Fnv1a(string token)
    {
        var hash = 2166136261u;
        foreach (var value in Encoding.UTF8.GetBytes(token))
        {
            hash = (hash ^ value) * 16777619u;
        }

        return hash;
    }
}

/// <summary>
/// An embedding generator that returns vectors recorded from a real model. The fixture is a binary file: the
/// vectors are found by the SHA-256 of the text, so the file holds no text. A text that was never recorded fails.
/// </summary>
public sealed class RecordedEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    private const uint Magic = 0x4D455250; // "PREM", little-endian
    private const int FormatVersion = 1;
    private const int HashLength = 32;

    private readonly Dictionary<string, float[]> _vectors;

    private RecordedEmbeddingGenerator(int dimensions, Dictionary<string, float[]> vectors)
    {
        Dimensions = dimensions;
        _vectors = vectors;
    }

    /// <summary>The number of dimensions of every vector.</summary>
    public int Dimensions { get; }

    /// <summary>The number of recorded vectors.</summary>
    public int Count => _vectors.Count;

    /// <summary>Writes a fixture.</summary>
    /// <exception cref="ArgumentException">A vector does not have the given number of dimensions.</exception>
    public static void Save(Stream destination, int dimensions, IEnumerable<KeyValuePair<string, float[]>> vectors)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(vectors);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dimensions);

        var entries = vectors.ToArray();
        var mismatch = Array.Find(entries, entry => entry.Value.Length != dimensions);
        if (mismatch.Value is not null)
        {
            throw new ArgumentException($"The vector of '{mismatch.Key}' has {mismatch.Value.Length} dimensions, not {dimensions}.", nameof(vectors));
        }

        Span<byte> header = stackalloc byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Magic);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], FormatVersion);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], dimensions);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], entries.Length);
        destination.Write(header);

        var buffer = new byte[sizeof(float) * dimensions];
        foreach (var (text, vector) in entries)
        {
            destination.Write(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
            for (var index = 0; index < dimensions; index++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(index * sizeof(float)), vector[index]);
            }

            destination.Write(buffer);
        }
    }

    /// <summary>Reads a fixture.</summary>
    /// <exception cref="InvalidDataException">The stream is not a fixture of a version this code reads, or it is cut short.</exception>
    public static RecordedEmbeddingGenerator Load(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var header = new byte[16];
        if (source.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length
            || BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic
            || BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4)) != FormatVersion)
        {
            throw new InvalidDataException($"The stream is not a recorded-embedding fixture of format version {FormatVersion}.");
        }

        var dimensions = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8));
        var count = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12));
        if (dimensions <= 0 || count < 0)
        {
            throw new InvalidDataException("The recorded-embedding fixture has a header that makes no sense.");
        }

        var vectors = new Dictionary<string, float[]>(count, StringComparer.Ordinal);
        var entry = new byte[HashLength + (sizeof(float) * dimensions)];
        for (var number = 0; number < count; number++)
        {
            if (source.ReadAtLeast(entry, entry.Length, throwOnEndOfStream: false) != entry.Length)
            {
                throw new InvalidDataException($"The recorded-embedding fixture ends after {number} of {count} vectors.");
            }

            var vector = new float[dimensions];
            for (var index = 0; index < dimensions; index++)
            {
                vector[index] = BinaryPrimitives.ReadSingleLittleEndian(entry.AsSpan(HashLength + (index * sizeof(float))));
            }

            vectors[Convert.ToHexStringLower(entry.AsSpan(0, HashLength))] = vector;
        }

        return new RecordedEmbeddingGenerator(dimensions, vectors);
    }

    /// <inheritdoc />
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        cancellationToken.ThrowIfCancellationRequested();

        var embeddings = new GeneratedEmbeddings<Embedding<float>>();
        foreach (var text in values)
        {
            var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
            if (!_vectors.TryGetValue(key, out var vector))
            {
                var shown = text.Length > 60 ? text[..60] + "…" : text;
                throw new ScriptedModelException($"No vector was recorded for the text '{shown}'. Record it, or use {nameof(HashEmbeddingGenerator)} where real vectors are not needed.");
            }

            embeddings.Add(new Embedding<float>(vector) { ModelId = "recorded" });
        }

        return Task.FromResult(embeddings);
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }
}
