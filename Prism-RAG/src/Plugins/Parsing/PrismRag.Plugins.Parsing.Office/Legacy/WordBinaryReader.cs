using System.Buffers.Binary;
using System.Text;
using PrismRag.Plugins.Parsing.Text;

namespace PrismRag.Plugins.Parsing.Office.Legacy;

/// <summary>A paragraph of a Word 97 document, or a table row of it.</summary>
/// <param name="Text">The text of a paragraph; empty for a table row.</param>
/// <param name="Cells">The cells of a table row; empty for a paragraph.</param>
internal sealed record WordParagraph(string Text, IReadOnlyList<string> Cells)
{
    /// <summary>True for a row of a table.</summary>
    public bool IsRow => Cells.Count > 0;
}

/// <summary>What a Word 97 document holds: its body and its footnotes, as paragraphs and table rows.</summary>
internal sealed record WordText(IReadOnlyList<WordParagraph> Body, IReadOnlyList<WordParagraph> Footnotes);

/// <summary>
/// The text of a Word 97–2003 (.doc) file, read from its compound file: the File Information Block of the
/// <c>WordDocument</c> stream names the table stream and the place of the piece table (the Clx), which maps the document's
/// characters to their bytes, 8-bit or 16-bit. Paragraphs end at a paragraph mark; a cell ends at a cell mark, and a row at a
/// cell mark that follows one; of a field, the result is kept and the code dropped. Styles are not read, so headings are not
/// told apart from paragraphs.
/// </summary>
internal static class WordBinaryReader
{
    private const ushort WordIdent = 0xA5EC;
    private const int CcpTextOffset = 0x4C;
    private const int CcpFootnoteOffset = 0x50;
    private const int ClxOffset = 0x1A2;

    // The 8-bit pieces are Windows-1252 but for the bytes 0x80–0x9F, which the format maps as that code page does.
    private static readonly Encoding _ansi = Encoding.Latin1;

    /// <summary>Reads the text of a document.</summary>
    /// <exception cref="LegacyFormatException">The file is not a Word 97 or later document that can be read, or is encrypted.</exception>
    public static WordText Read(Stream content)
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
            throw new LegacyFormatException($"The file is not a Word 97–2003 document: {exception.Message}", exception);
        }

        var word = Stream(file, "WordDocument") ?? throw new LegacyFormatException("The file has no WordDocument stream; it is not a Word 97–2003 document.");
        if (word.Length < ClxOffset + 8 || BinaryPrimitives.ReadUInt16LittleEndian(word) != WordIdent)
        {
            throw new LegacyFormatException("The WordDocument stream does not start with a Word 97 or later File Information Block; Word 6 and earlier are not read.");
        }

        var flags = BinaryPrimitives.ReadUInt16LittleEndian(word.AsSpan(0x0A));
        if ((flags & 0x0100) != 0)
        {
            throw new LegacyFormatException("The document is protected by a password, so its text cannot be read. Remove the password and upload it again.", isEncrypted: true);
        }

        var table = Stream(file, (flags & 0x0200) != 0 ? "1Table" : "0Table") ?? throw new LegacyFormatException("The document has no table stream.");
        var ccpText = BinaryPrimitives.ReadInt32LittleEndian(word.AsSpan(CcpTextOffset));
        var ccpFootnotes = BinaryPrimitives.ReadInt32LittleEndian(word.AsSpan(CcpFootnoteOffset));
        var fcClx = BinaryPrimitives.ReadInt32LittleEndian(word.AsSpan(ClxOffset));
        var lcbClx = BinaryPrimitives.ReadInt32LittleEndian(word.AsSpan(ClxOffset + 4));
        if (fcClx < 0 || lcbClx <= 0 || fcClx + lcbClx > table.Length || ccpText < 0 || ccpFootnotes < 0)
        {
            throw new LegacyFormatException("The document's piece table lies outside its table stream.");
        }

        var text = Text(word, table.AsSpan(fcClx, lcbClx));
        var body = text.Length >= ccpText ? text[..ccpText] : text;
        var footnotes = text.Length >= ccpText + ccpFootnotes ? text.Substring(ccpText, ccpFootnotes) : string.Empty;
        return new WordText(Paragraphs(body), Paragraphs(footnotes));
    }

    /// <summary>The document's characters, piece by piece, from the Clx.</summary>
    internal static string Text(ReadOnlySpan<byte> word, ReadOnlySpan<byte> clx)
    {
        var at = 0;

        // Property modifiers come first, each a 0x01 and a length; the piece table is a 0x02 and its length.
        while (at < clx.Length && clx[at] == 0x01)
        {
            if (at + 3 > clx.Length)
            {
                throw new LegacyFormatException("The document's piece table is cut short.");
            }

            at += 3 + BinaryPrimitives.ReadInt16LittleEndian(clx[(at + 1)..]);
        }

        if (at + 5 > clx.Length || clx[at] != 0x02)
        {
            throw new LegacyFormatException("The document has no piece table.");
        }

        var lcb = BinaryPrimitives.ReadInt32LittleEndian(clx[(at + 1)..]);
        var plc = clx.Slice(at + 5, Math.Min(lcb, clx.Length - at - 5));
        var pieces = (plc.Length - 4) / 12;
        var text = new StringBuilder();
        for (var piece = 0; piece < pieces; piece++)
        {
            var cpStart = BinaryPrimitives.ReadInt32LittleEndian(plc[(piece * 4)..]);
            var cpEnd = BinaryPrimitives.ReadInt32LittleEndian(plc[((piece + 1) * 4)..]);
            var pcd = plc[(((pieces + 1) * 4) + (piece * 8))..];
            var fc = BinaryPrimitives.ReadUInt32LittleEndian(pcd[2..]);
            var compressed = (fc & 0x40000000) != 0;
            var offset = compressed ? (int)((fc & 0x3FFFFFFF) / 2) : (int)(fc & 0x3FFFFFFF);
            var count = cpEnd - cpStart;
            var bytes = compressed ? count : count * 2;
            if (count < 0 || offset < 0 || offset + bytes > word.Length)
            {
                throw new LegacyFormatException("A piece of the document's text lies outside its WordDocument stream.");
            }

            text.Append(compressed ? _ansi.GetString(word.Slice(offset, bytes)) : Encoding.Unicode.GetString(word.Slice(offset, bytes)));
        }

        return text.ToString();
    }

    /// <summary>The paragraphs and table rows of a stretch of document text.</summary>
    internal static IReadOnlyList<WordParagraph> Paragraphs(string text)
    {
        var result = new List<WordParagraph>();
        var cells = new List<string>();
        var current = new StringBuilder();
        var depth = 0;
        var inCode = false;
        var lastWasCell = false;
        foreach (var character in text)
        {
            switch (character)
            {
                case '\u0013':
                    depth++;
                    inCode = true;
                    continue;
                case '\u0014':
                    inCode = false;
                    continue;
                case '\u0015':
                    depth = Math.Max(0, depth - 1);
                    inCode = false;
                    continue;
            }

            if (inCode && depth > 0)
            {
                continue;
            }

            switch (character)
            {
                case '\r' or '\u000C':
                    if (cells.Count > 0 || lastWasCell)
                    {
                        // A paragraph mark inside a cell: the cell goes on.
                        current.Append(' ');
                        continue;
                    }

                    Flush(result, current);
                    lastWasCell = false;
                    break;
                case '\u0007':
                    if (lastWasCell)
                    {
                        // A cell mark after a cell mark ends the row.
                        result.Add(new WordParagraph(string.Empty, [.. cells]));
                        cells.Clear();
                        lastWasCell = false;
                    }
                    else
                    {
                        cells.Add(Clean(current.ToString()));
                        current.Clear();
                        lastWasCell = true;
                    }

                    break;
                case '\u000B':
                    current.Append(' ');
                    lastWasCell = false;
                    break;
                case '\u001E':
                    current.Append('-');
                    lastWasCell = false;
                    break;
                case < ' ':
                    // Pictures, footnote references, drawn objects: nothing to read.
                    break;
                case ' ':
                    current.Append(' ');
                    lastWasCell = false;
                    break;
                default:
                    current.Append(character);
                    lastWasCell = false;
                    break;
            }
        }

        if (cells.Count > 0)
        {
            result.Add(new WordParagraph(string.Empty, [.. cells]));
        }

        Flush(result, current);
        return result;
    }

    private static void Flush(List<WordParagraph> result, StringBuilder current)
    {
        var text = Clean(current.ToString());
        if (text.Length > 0)
        {
            result.Add(new WordParagraph(text, []));
        }

        current.Clear();
    }

    private static string Clean(string text) => string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Replace("\u001F", string.Empty, StringComparison.Ordinal);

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
}
