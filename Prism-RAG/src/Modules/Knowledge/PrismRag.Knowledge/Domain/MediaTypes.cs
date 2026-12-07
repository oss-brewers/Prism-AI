using System.Text;

namespace PrismRag.Knowledge.Domain;

/// <summary>
/// Tells a file's type from its first bytes, with its name's extension where the bytes do not decide (a ZIP container
/// is a Word, Excel or PowerPoint document by its extension; text is Markdown, CSV or HTML by it). Content wins over a
/// misleading name, and an executable is refused whatever it is called.
/// </summary>
internal static class MediaTypeSniffer
{
    /// <summary>How many leading bytes the sniffer needs.</summary>
    public const int HeaderLength = 4096;

    /// <summary>The types the sniffer can name, by extension.</summary>
    public static IReadOnlyDictionary<string, string> ByExtension { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".doc"] = "application/msword",
        [".xls"] = "application/vnd.ms-excel",
        [".ppt"] = "application/vnd.ms-powerpoint",
        [".txt"] = "text/plain",
        [".md"] = "text/markdown",
        [".markdown"] = "text/markdown",
        [".csv"] = "text/csv",
        [".tsv"] = "text/tab-separated-values",
        [".html"] = "text/html",
        [".htm"] = "text/html",
        [".json"] = "application/json",
        [".xml"] = "application/xml",

        // The resources and scripts of skills (WP-10.6, FR-TOOL-030): text, which an agent reads or runs only in the code
        // sandbox; a script that starts with a shebang is still refused, as every executable is.
        [".yaml"] = "application/yaml",
        [".yml"] = "application/yaml",
        [".py"] = "text/x-python",
        [".js"] = "text/javascript",
        [".mjs"] = "text/javascript",
        [".eml"] = "message/rfc822",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".tif"] = "image/tiff",
        [".tiff"] = "image/tiff",
        [".webp"] = "image/webp",
        [".bmp"] = "image/bmp",
        [".xlsm"] = "application/vnd.ms-excel.sheet.macroEnabled.12",
        [".msg"] = "application/vnd.ms-outlook",
        [".epub"] = "application/epub+zip",
        [".wav"] = "audio/wav",
        [".mp3"] = "audio/mpeg",
        [".m4a"] = "audio/mp4",
        [".aac"] = "audio/aac",
        [".ogg"] = "audio/ogg",
        [".flac"] = "audio/flac",
    };

    private static readonly (byte[] Magic, string Type)[] _signatures =
    [
        ("%PDF-"u8.ToArray(), "application/pdf"),
        ([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], "image/png"),
        ([0xFF, 0xD8, 0xFF], "image/jpeg"),
        ("GIF87a"u8.ToArray(), "image/gif"),
        ("GIF89a"u8.ToArray(), "image/gif"),
        ([0x49, 0x49, 0x2A, 0x00], "image/tiff"),
        ([0x4D, 0x4D, 0x00, 0x2A], "image/tiff"),
        ([0xFF, 0xFB], "audio/mpeg"),
        ([0xFF, 0xF3], "audio/mpeg"),
        ([0xFF, 0xF2], "audio/mpeg"),
        ([0xFF, 0xF1], "audio/aac"),
        ([0xFF, 0xF9], "audio/aac"),
    ];

    // Signatures that are letters, which a text file may start with too: they count only when the name agrees.
    private static readonly (byte[] Magic, string Type)[] _namedSignatures =
    [
        ("BM"u8.ToArray(), "image/bmp"),
        ("ID3"u8.ToArray(), "audio/mpeg"),
        ("OggS"u8.ToArray(), "audio/ogg"),
        ("fLaC"u8.ToArray(), "audio/flac"),
    ];

    // Programs, which no dataset holds: Windows, Linux and macOS executables, and scripts that start with a shebang.
    private static readonly byte[][] _executables =
    [
        "MZ"u8.ToArray(),
        [0x7F, 0x45, 0x4C, 0x46],
        [0xFE, 0xED, 0xFA, 0xCE],
        [0xFE, 0xED, 0xFA, 0xCF],
        [0xCF, 0xFA, 0xED, 0xFE],
        [0xCA, 0xFE, 0xBA, 0xBE],
        "#!"u8.ToArray(),
    ];

    private static readonly byte[] _zip = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] _ole = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    /// <summary>The file's media type, or null when it is an executable or a type the sniffer does not know.</summary>
    public static string? Sniff(ReadOnlySpan<byte> header, string fileName)
    {
        foreach (var magic in _executables)
        {
            if (header.StartsWith(magic))
            {
                return null;
            }
        }

        var named = ByExtension.GetValueOrDefault(Path.GetExtension(fileName));
        foreach (var (magic, type) in _signatures)
        {
            if (header.StartsWith(magic))
            {
                return type;
            }
        }

        foreach (var (magic, type) in _namedSignatures)
        {
            if (named == type && header.StartsWith(magic))
            {
                return type;
            }
        }

        if (header.Length >= 12 && header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8))
        {
            return "image/webp";
        }

        if (header.Length >= 12 && header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WAVE"u8))
        {
            return "audio/wav";
        }

        // An MPEG-4 file: an audio file by its extension, and nothing else is accepted.
        if (header.Length >= 12 && header[4..8].SequenceEqual("ftyp"u8))
        {
            return named == "audio/mp4" ? named : null;
        }

        // A container: its extension says which of its kinds it is, and nothing else may claim to be one.
        if (header.StartsWith(_zip))
        {
            return named is { } zip && (zip.StartsWith("application/vnd.openxmlformats", StringComparison.Ordinal) || zip is "application/epub+zip" or "application/vnd.ms-excel.sheet.macroEnabled.12") ? zip : null;
        }

        if (header.StartsWith(_ole))
        {
            return named is "application/msword" or "application/vnd.ms-excel" or "application/vnd.ms-powerpoint" or "application/vnd.ms-outlook" ? named : null;
        }

        return IsText(header) ? TextType(named) : null;
    }

    // Text decides by its name among the text types, and is plain text otherwise.
    private static string TextType(string? named) => named is not null && (named.StartsWith("text/", StringComparison.Ordinal) || named is "application/json" or "application/xml" or "application/yaml" or "message/rfc822") ? named : "text/plain";

    private static bool IsText(ReadOnlySpan<byte> header)
    {
        if (header.Contains((byte)0))
        {
            return false;
        }

        // A header cut in the middle of a character is still text: only the last three bytes may be incomplete.
        var decoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetDecoder();
        try
        {
            decoder.GetCharCount(header, flush: false);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}
