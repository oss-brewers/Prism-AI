using System.Text;

namespace Prism.Agents.Security;

/// <summary>A data key of AES-256-GCM, with the id that every value it encrypts names in its envelope (design 02, section 9). Its material is
/// visible to the content encryptor alone, and the key prints as its id.</summary>
public sealed class DataKey
{
    /// <summary>The length of a key's material, in bytes: 32, for AES-256.</summary>
    public const int Length = 32;

    /// <summary>The longest id, in UTF-8 bytes: an envelope gives it one byte of length.</summary>
    public const int MaxIdBytes = 255;

    private readonly byte[] _material;

    /// <summary>Creates a key.</summary>
    /// <param name="id">The key's id: at least one character and at most 255 UTF-8 bytes, no control character; it is stored in clear.</param>
    /// <param name="material">The 32 bytes of the key. They are copied.</param>
    public DataKey(string id, ReadOnlySpan<byte> material)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (Encoding.UTF8.GetByteCount(id) > MaxIdBytes || id.Any(char.IsControl))
        {
            throw new ArgumentException($"A key id has at most {MaxIdBytes} UTF-8 bytes and no control character.", nameof(id));
        }

        if (material.Length != Length)
        {
            throw new ArgumentException($"A data key has {Length} bytes of material, not {material.Length}.", nameof(material));
        }

        Id = id;
        _material = material.ToArray();
    }

    /// <summary>The key's id.</summary>
    public string Id { get; }

    internal ReadOnlySpan<byte> Material => _material;

    /// <inheritdoc />
    public override string ToString() => $"DataKey {Id}";
}
