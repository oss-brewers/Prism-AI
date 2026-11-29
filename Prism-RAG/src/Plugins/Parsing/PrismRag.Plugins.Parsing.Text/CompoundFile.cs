using System.Buffers.Binary;
using System.Text;

namespace PrismRag.Plugins.Parsing.Text;

/// <summary>
/// A storage of a compound file: its streams and the storages within it, found by name without regard to case, as the
/// format compares names.
/// </summary>
public sealed class CompoundStorage
{
    private readonly CompoundFile _file;
    private readonly Dictionary<string, int> _streams;
    private readonly Dictionary<string, int> _storages;

    internal CompoundStorage(CompoundFile file, string name, Dictionary<string, int> streams, Dictionary<string, int> storages)
    {
        _file = file;
        Name = name;
        _streams = streams;
        _storages = storages;
    }

    /// <summary>The name of the storage.</summary>
    public string Name { get; }

    /// <summary>The names of its streams, in the order of the directory.</summary>
    public IReadOnlyList<string> StreamNames => [.. _streams.Keys];

    /// <summary>The names of the storages within it, in the order of the directory.</summary>
    public IReadOnlyList<string> StorageNames => [.. _storages.Keys];

    /// <summary>True when it has a stream of the name.</summary>
    public bool HasStream(string name) => _streams.ContainsKey(name);

    /// <summary>The content of a stream, or null when it has none of the name.</summary>
    /// <exception cref="InvalidDataException">The stream's sectors lie outside the file.</exception>
    public byte[]? Stream(string name) => _streams.TryGetValue(name, out var entry) ? _file.Read(entry) : null;

    /// <summary>A storage within it, or null when it has none of the name.</summary>
    public CompoundStorage? Storage(string name) => _storages.TryGetValue(name, out var entry) ? _file.StorageAt(entry) : null;
}

/// <summary>
/// A compound file (MS-CFB), the container of the Office 97–2003 formats and of Outlook messages, read from its bytes:
/// the header gives the sector size and the sectors of the allocation table; the directory, a tree of storages and
/// streams; streams below the cut-off live in the mini stream. Every chain is bounded by the number of sectors, so that a
/// damaged or hostile file cannot loop.
/// </summary>
public sealed class CompoundFile
{
    private const uint EndOfChain = 0xFFFFFFFE;
    private const uint NoStream = 0xFFFFFFFF;
    private static readonly byte[] _signature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    private readonly byte[] _bytes;
    private readonly int _sectorSize;
    private readonly int _miniSectorSize;
    private readonly uint _cutoff;
    private readonly uint[] _fat;
    private readonly uint[] _miniFat;
    private readonly List<Entry> _entries;
    private byte[]? _miniStream;

    private CompoundFile(byte[] bytes)
    {
        _bytes = bytes;
        var header = bytes.AsSpan(0, 512);
        var sectorShift = BinaryPrimitives.ReadUInt16LittleEndian(header[0x1E..]);
        var miniShift = BinaryPrimitives.ReadUInt16LittleEndian(header[0x20..]);
        if (sectorShift is not (9 or 12) || miniShift != 6)
        {
            throw new InvalidDataException("The compound file has an unknown sector size.");
        }

        _sectorSize = 1 << sectorShift;
        _miniSectorSize = 1 << miniShift;
        _cutoff = BinaryPrimitives.ReadUInt32LittleEndian(header[0x38..]);
        _fat = Fat(header);
        _entries = Directory(BinaryPrimitives.ReadUInt32LittleEndian(header[0x30..]));
        if (_entries.Count == 0 || _entries[0].Type != 5)
        {
            throw new InvalidDataException("The compound file has no root storage.");
        }

        var miniFatBytes = Chain(BinaryPrimitives.ReadUInt32LittleEndian(header[0x3C..]), _fat, _sectorSize, SectorAt, long.MaxValue);
        _miniFat = [.. Enumerable.Range(0, miniFatBytes.Length / 4).Select(index => BinaryPrimitives.ReadUInt32LittleEndian(miniFatBytes.AsSpan(index * 4)))];
        Root = StorageAt(0);
    }

    /// <summary>The root storage.</summary>
    public CompoundStorage Root { get; }

    /// <summary>True when the bytes start as a compound file does.</summary>
    public static bool IsCompoundFile(ReadOnlySpan<byte> bytes) => bytes.Length >= 512 && bytes[..8].SequenceEqual(_signature);

    /// <summary>Reads a compound file.</summary>
    /// <exception cref="InvalidDataException">The bytes are not a compound file, or it is damaged.</exception>
    public static CompoundFile Open(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (!IsCompoundFile(bytes))
        {
            throw new InvalidDataException("The file is not a compound file: it does not start with the compound file signature.");
        }

        try
        {
            return new CompoundFile(bytes);
        }
        catch (Exception exception) when (exception is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException("The compound file is damaged: a sector lies outside it.", exception);
        }
    }

    internal byte[] Read(int index)
    {
        var entry = _entries[index];
        try
        {
            if (entry.Size < _cutoff)
            {
                _miniStream ??= Chain(_entries[0].Start, _fat, _sectorSize, SectorAt, _entries[0].Size);
                return Chain(entry.Start, _miniFat, _miniSectorSize, MiniSectorAt, entry.Size);
            }

            return Chain(entry.Start, _fat, _sectorSize, SectorAt, entry.Size);
        }
        catch (Exception exception) when (exception is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException($"The stream {entry.Name} of the compound file is damaged: a sector lies outside the file.", exception);
        }
    }

    internal CompoundStorage StorageAt(int index)
    {
        var streams = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var storages = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<uint>();
        var seen = new HashSet<uint>();
        pending.Push(_entries[index].Child);
        while (pending.Count > 0)
        {
            var id = pending.Pop();
            if (id == NoStream || id >= _entries.Count || !seen.Add(id))
            {
                continue;
            }

            var child = _entries[(int)id];
            if (child.Type == 1)
            {
                storages.TryAdd(child.Name, (int)id);
            }
            else if (child.Type == 2)
            {
                streams.TryAdd(child.Name, (int)id);
            }

            pending.Push(child.Right);
            pending.Push(child.Left);
        }

        return new CompoundStorage(this, _entries[index].Name, streams, storages);
    }

    private ReadOnlySpan<byte> SectorAt(uint sector) => _bytes.AsSpan(checked((int)((sector + 1) * (long)_sectorSize)), _sectorSize);

    private ReadOnlySpan<byte> MiniSectorAt(uint sector) => _miniStream.AsSpan(checked((int)(sector * (long)_miniSectorSize)), _miniSectorSize);

    private int SectorCount => (_bytes.Length / _sectorSize) + 1;

    // The sectors of the allocation table: the first 109 named in the header, the rest in the chain of DIFAT sectors.
    private uint[] Fat(ReadOnlySpan<byte> header)
    {
        var count = BinaryPrimitives.ReadUInt32LittleEndian(header[0x2C..]);
        var sectors = new List<uint>();
        for (var index = 0; index < 109 && sectors.Count < count; index++)
        {
            sectors.Add(BinaryPrimitives.ReadUInt32LittleEndian(header[(0x4C + (index * 4))..]));
        }

        var difat = BinaryPrimitives.ReadUInt32LittleEndian(header[0x44..]);
        var perSector = (_sectorSize / 4) - 1;
        for (var hops = 0; sectors.Count < count && difat < EndOfChain - 3 && hops < SectorCount; hops++)
        {
            var sector = SectorAt(difat);
            for (var index = 0; index < perSector && sectors.Count < count; index++)
            {
                sectors.Add(BinaryPrimitives.ReadUInt32LittleEndian(sector[(index * 4)..]));
            }

            difat = BinaryPrimitives.ReadUInt32LittleEndian(sector[(perSector * 4)..]);
        }

        var fat = new uint[sectors.Count * (_sectorSize / 4)];
        for (var index = 0; index < sectors.Count; index++)
        {
            var sector = SectorAt(sectors[index]);
            for (var entry = 0; entry < _sectorSize / 4; entry++)
            {
                fat[(index * (_sectorSize / 4)) + entry] = BinaryPrimitives.ReadUInt32LittleEndian(sector[(entry * 4)..]);
            }
        }

        return fat;
    }

    private List<Entry> Directory(uint start)
    {
        var bytes = Chain(start, _fat, _sectorSize, SectorAt, long.MaxValue);
        var entries = new List<Entry>();
        for (var offset = 0; offset + 128 <= bytes.Length; offset += 128)
        {
            var entry = bytes.AsSpan(offset, 128);
            var nameLength = Math.Clamp(BinaryPrimitives.ReadUInt16LittleEndian(entry[0x40..]), (ushort)2, (ushort)64);
            entries.Add(new Entry(
                Encoding.Unicode.GetString(entry[..(nameLength - 2)]),
                entry[0x42],
                BinaryPrimitives.ReadUInt32LittleEndian(entry[0x44..]),
                BinaryPrimitives.ReadUInt32LittleEndian(entry[0x48..]),
                BinaryPrimitives.ReadUInt32LittleEndian(entry[0x4C..]),
                BinaryPrimitives.ReadUInt32LittleEndian(entry[0x74..]),
                (long)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(entry[0x78..]), int.MaxValue)));
        }

        return entries;
    }

    private delegate ReadOnlySpan<byte> SectorReader(uint sector);

    private static byte[] Chain(uint start, uint[] table, int size, SectorReader read, long length)
    {
        using var content = new MemoryStream();
        var sector = start;
        for (var hops = 0; sector < table.Length && content.Length < length; hops++)
        {
            if (hops > table.Length)
            {
                throw new InvalidDataException("A chain of the compound file loops.");
            }

            content.Write(read(sector));
            sector = table[sector];
        }

        if (length != long.MaxValue && content.Length < length)
        {
            throw new InvalidDataException("A stream of the compound file is cut short.");
        }

        var bytes = content.ToArray();
        return length == long.MaxValue || bytes.Length == length ? bytes : bytes[..(int)length];
    }

    private sealed record Entry(string Name, byte Type, uint Left, uint Right, uint Child, uint Start, long Size);
}
