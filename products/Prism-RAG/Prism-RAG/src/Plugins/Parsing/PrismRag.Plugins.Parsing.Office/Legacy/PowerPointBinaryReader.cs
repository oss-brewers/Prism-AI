using System.Buffers.Binary;
using System.Text;
using PrismRag.Plugins.Parsing.Text;

namespace PrismRag.Plugins.Parsing.Office.Legacy;

/// <summary>A slide of a PowerPoint 97 presentation: its title, its other text, and the text of its notes.</summary>
internal sealed record PowerPointSlide(string? Title, IReadOnlyList<string> Body, IReadOnlyList<string> Notes);

/// <summary>
/// The text of a PowerPoint 97–2003 (.ppt) file, slide by slide in the order of the presentation. The <c>Current User</c>
/// stream points to the last edit; the chain of edits gives the persist directory, which maps persist ids to the offsets of
/// the records in the <c>PowerPoint Document</c> stream. The document's slide list gives the slides in their order, each with
/// its placeholder text (title and body by their text type); a slide's own drawing adds the text of its text boxes; its notes
/// come from the notes list by the slide's notes id.
/// </summary>
internal static class PowerPointBinaryReader
{
    private const ushort DocumentContainer = 0x03E8;
    private const ushort SlideContainer = 0x03EE;
    private const ushort SlideAtom = 0x03EF;
    private const ushort NotesContainer = 0x03F0;
    private const ushort SlidePersistAtom = 0x03F3;
    private const ushort UserEditAtom = 0x0FF5;
    private const ushort SlideListWithText = 0x0FF0;
    private const ushort TextHeaderAtom = 0x0F9F;
    private const ushort TextCharsAtom = 0x0FA0;
    private const ushort TextBytesAtom = 0x0FA8;
    private const ushort PersistDirectoryAtom = 0x1772;
    private const ushort DocumentEncryptionAtom = 0x2F14;

    /// <summary>Reads the slides of a presentation.</summary>
    /// <exception cref="LegacyFormatException">The file is not a PowerPoint 97 or later presentation that can be read, or is encrypted.</exception>
    public static IReadOnlyList<PowerPointSlide> Read(Stream content)
    {
        ArgumentNullException.ThrowIfNull(content);
        CompoundStorage file;
        try
        {
            using var copy = new MemoryStream();
            content.CopyTo(copy);
            file = CompoundFile.Open(copy.ToArray()).Root;
        }
        catch (InvalidDataException exception)
        {
            throw new LegacyFormatException($"The file is not a PowerPoint 97–2003 presentation: {exception.Message}", exception);
        }

        var document = Stream(file, "PowerPoint Document") ?? throw new LegacyFormatException("The file has no PowerPoint Document stream; it is not a PowerPoint 97–2003 presentation.");
        var user = Stream(file, "Current User") ?? throw new LegacyFormatException("The presentation has no Current User stream.");
        try
        {
            return Slides(document, user);
        }
        catch (Exception exception) when (exception is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            throw new LegacyFormatException("The presentation is damaged: a record lies outside its stream.", exception);
        }
    }

    private static List<PowerPointSlide> Slides(byte[] document, byte[] user)
    {
        // The Current User atom: its header, then size, header token, and the offset of the last edit.
        if (user.Length < 20)
        {
            throw new LegacyFormatException("The Current User stream is cut short.");
        }

        var edit = (int)BinaryPrimitives.ReadUInt32LittleEndian(user.AsSpan(16));
        var persist = new Dictionary<uint, int>();
        uint documentRef = 0;
        var visited = new HashSet<int>();
        while (edit > 0 && edit + 8 <= document.Length && visited.Add(edit))
        {
            var header = Header(document, edit);
            if (header.Type != UserEditAtom)
            {
                throw new LegacyFormatException("The edit the Current User stream points to is not a user edit.");
            }

            var atom = document.AsSpan(edit + 8, header.Length);
            var lastEdit = BinaryPrimitives.ReadInt32LittleEndian(atom[8..]);
            var directory = BinaryPrimitives.ReadInt32LittleEndian(atom[12..]);
            if (documentRef == 0)
            {
                documentRef = BinaryPrimitives.ReadUInt32LittleEndian(atom[16..]);
            }

            ReadDirectory(document, directory, persist);
            edit = lastEdit;
        }

        if (!persist.TryGetValue(documentRef, out var documentOffset) || Header(document, documentOffset).Type != DocumentContainer)
        {
            throw new LegacyFormatException("The presentation's document record cannot be found.");
        }

        var root = Header(document, documentOffset);
        var lists = Children(document, documentOffset + 8, root.Length).Where(child => child.Type == SlideListWithText).ToList();
        if (Children(document, documentOffset + 8, root.Length).Any(child => child.Type == DocumentEncryptionAtom))
        {
            throw new LegacyFormatException("The presentation is protected by a password, so its text cannot be read. Remove the password and upload it again.", isEncrypted: true);
        }

        var slides = TextByPersist(document, lists.FirstOrDefault(list => list.Instance == 0));
        var notes = TextByPersist(document, lists.FirstOrDefault(list => list.Instance == 2));
        var result = new List<PowerPointSlide>();
        foreach (var (persistRef, texts) in slides)
        {
            var title = texts.FirstOrDefault(text => text.Type is 0 or 6).Text;
            var body = texts.Where(text => text.Type is not (0 or 6 or 2)).Select(text => text.Text).ToList();
            var slideNotes = new List<string>();
            if (persist.TryGetValue(persistRef, out var slideOffset) && slideOffset + 8 <= document.Length && Header(document, slideOffset) is { Type: SlideContainer } slide)
            {
                // Text boxes are not in the slide list: their text is in the slide's drawing.
                body.AddRange(DrawingText(document, slideOffset + 8, slide.Length).Where(text => !body.Contains(text.Text) && text.Text != title).Select(text => text.Text));
                var slideAtom = Children(document, slideOffset + 8, slide.Length).FirstOrDefault(child => child.Type == SlideAtom);
                if (slideAtom.Length >= 20)
                {
                    var notesRef = BinaryPrimitives.ReadUInt32LittleEndian(document.AsSpan(slideAtom.Offset + 8 + 16));
                    if (notes.FirstOrDefault(entry => entry.PersistRef == notesRef) is { Texts: { } noteTexts })
                    {
                        slideNotes.AddRange(noteTexts.Where(text => text.Type == 2 || text.Type == 1).Select(text => text.Text));
                    }
                    else if (persist.TryGetValue(notesRef, out var notesOffset) && notesOffset + 8 <= document.Length && Header(document, notesOffset) is { Type: NotesContainer } notesRecord)
                    {
                        slideNotes.AddRange(DrawingText(document, notesOffset + 8, notesRecord.Length).Select(text => text.Text));
                    }
                }
            }

            result.Add(new PowerPointSlide(title, [.. body.Where(text => text.Length > 0)], [.. slideNotes.Where(text => text.Length > 0)]));
        }

        return result;
    }

    // The persist directory: runs of a start id (20 bits) and a count (12 bits), each followed by that many offsets; an
    // older edit does not replace what a newer one gave.
    private static void ReadDirectory(byte[] document, int offset, Dictionary<uint, int> persist)
    {
        if (offset <= 0 || offset + 8 > document.Length || Header(document, offset) is not { Type: PersistDirectoryAtom } header)
        {
            return;
        }

        var at = offset + 8;
        var end = Math.Min(document.Length, at + header.Length);
        while (at + 4 <= end)
        {
            var entry = BinaryPrimitives.ReadUInt32LittleEndian(document.AsSpan(at));
            var start = entry & 0xFFFFF;
            var count = entry >> 20;
            at += 4;
            for (uint i = 0; i < count && at + 4 <= end; i++, at += 4)
            {
                persist.TryAdd(start + i, (int)BinaryPrimitives.ReadUInt32LittleEndian(document.AsSpan(at)));
            }
        }
    }

    // The texts of a slide list, grouped by the slide persist atom that comes before them, with their text types.
    private static List<(uint PersistRef, List<(uint Type, string Text)> Texts)> TextByPersist(byte[] document, Record list)
    {
        var groups = new List<(uint, List<(uint, string)>)>();
        if (list.Length == 0)
        {
            return groups;
        }

        uint type = 4;
        foreach (var child in Children(document, list.Offset + 8, list.Length))
        {
            switch (child.Type)
            {
                case SlidePersistAtom:
                    groups.Add((BinaryPrimitives.ReadUInt32LittleEndian(document.AsSpan(child.Offset + 8)), []));
                    break;
                case TextHeaderAtom when child.Length >= 4:
                    type = BinaryPrimitives.ReadUInt32LittleEndian(document.AsSpan(child.Offset + 8));
                    break;
                case TextCharsAtom or TextBytesAtom when groups.Count > 0:
                    groups[^1].Item2.Add((type, TextOf(document, child)));
                    break;
            }
        }

        return groups;
    }

    // Every text atom anywhere below a record, in the order of the stream.
    private static IEnumerable<(uint Type, string Text)> DrawingText(byte[] document, int start, int length)
    {
        uint type = 4;
        foreach (var record in Descendants(document, start, length))
        {
            if (record.Type == TextHeaderAtom && record.Length >= 4)
            {
                type = BinaryPrimitives.ReadUInt32LittleEndian(document.AsSpan(record.Offset + 8));
            }
            else if (record.Type is TextCharsAtom or TextBytesAtom)
            {
                yield return (type, TextOf(document, record));
            }
        }
    }

    private static string TextOf(byte[] document, Record record)
    {
        var data = document.AsSpan(record.Offset + 8, record.Length);
        var text = record.Type == TextCharsAtom ? Encoding.Unicode.GetString(data) : Encoding.Latin1.GetString(data);

        // A paragraph break is a carriage return; a vertical tab breaks a line.
        return string.Join('\n', text.Replace('\u000B', ' ').Split('\r').Select(line => line.Trim()).Where(line => line.Length > 0));
    }

    private static IEnumerable<Record> Descendants(byte[] document, int start, int length)
    {
        foreach (var child in Children(document, start, length))
        {
            yield return child;
            if (child.IsContainer)
            {
                foreach (var descendant in Descendants(document, child.Offset + 8, child.Length))
                {
                    yield return descendant;
                }
            }
        }
    }

    private static IEnumerable<Record> Children(byte[] document, int start, int length)
    {
        var end = Math.Min(document.Length, start + length);
        for (var at = start; at + 8 <= end;)
        {
            var record = Header(document, at);
            if (record.Length < 0 || at + 8 + record.Length > end)
            {
                yield break;
            }

            yield return record;
            at += 8 + record.Length;
        }
    }

    private static Record Header(byte[] document, int offset)
    {
        var versionInstance = BinaryPrimitives.ReadUInt16LittleEndian(document.AsSpan(offset));
        return new Record(offset, BinaryPrimitives.ReadUInt16LittleEndian(document.AsSpan(offset + 2)), (int)BinaryPrimitives.ReadUInt32LittleEndian(document.AsSpan(offset + 4)), versionInstance >> 4, (versionInstance & 0xF) == 0xF);
    }

    private static byte[]? Stream(CompoundStorage file, string name)
    {
        try
        {
            return file.Stream(name);
        }
        catch (InvalidDataException exception)
        {
            throw new LegacyFormatException($"The file is damaged: {exception.Message}", exception);
        }
    }

    private readonly record struct Record(int Offset, ushort Type, int Length, int Instance, bool IsContainer);
}
