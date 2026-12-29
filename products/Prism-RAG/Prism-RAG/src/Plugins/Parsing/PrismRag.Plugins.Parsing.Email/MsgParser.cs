using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Plugins.Parsing.Text;

namespace PrismRag.Plugins.Parsing.Email;

/// <summary>
/// Outlook messages (.msg, MS-OXMSG): a compound file whose properties are streams named by their tags, with the fixed-size
/// ones in a properties stream. Read: the subject, the sender, the recipients by kind, the time it was sent, the HTML body or
/// else the plain one, and the attachments, an attached message being read as a message of its own. A message whose only
/// body is compressed RTF gives its headers and attachments without a body.
/// </summary>
/// <param name="services">Where the parsers of the attachments are found.</param>
/// <param name="blobs">Where the inline images go.</param>
public sealed class MsgParser(IServiceProvider services, IBlobStore blobs) : EmailParserBase(services, blobs)
{
    private const string Properties = "__properties_version1.0";

    static MsgParser() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <inheritdoc />
    public override ParserDescriptor Descriptor { get; } = new()
    {
        Id = "email.msg",
        DisplayName = "Email (Outlook MSG)",
        Version = "1.0",
        Formats = ["msg"],
    };

    /// <summary>The name of the stream of a property: its id and type as eight hexadecimal digits.</summary>
    public static string StreamName(ushort id, ushort type) => string.Create(CultureInfo.InvariantCulture, $"__substg1.0_{id:X4}{type:X4}");

    /// <inheritdoc />
    protected override EmailMessage Read(byte[] content)
    {
        CompoundStorage root;
        try
        {
            root = CompoundFile.Open(content).Root;
        }
        catch (InvalidDataException exception)
        {
            throw new PermanentPortException($"The file is not an Outlook message that can be read: {exception.Message}", exception);
        }

        if (!root.HasStream(Properties))
        {
            throw new PermanentPortException("The file is not an Outlook message: it has no properties stream.");
        }

        try
        {
            return Message(root, headerLength: 32, depth: 0);
        }
        catch (InvalidDataException exception)
        {
            throw new PermanentPortException($"The Outlook message is damaged: {exception.Message}", exception);
        }
    }

    private static EmailMessage Message(CompoundStorage storage, int headerLength, int depth)
    {
        var fixedProperties = Fixed(storage, headerLength);
        var encoding = fixedProperties.TryGetValue(0x3FFD, out var codePage) && codePage.Value is > 0 and < 65536 ? EncodingOf((int)codePage.Value) : EncodingOf(1252);
        string? Text(ushort id) => String(storage, id, encoding);

        var recipients = new List<(long Kind, string Address)>();
        foreach (var name in storage.StorageNames.Where(name => name.StartsWith("__recip_version1.0_", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            var recipient = storage.Storage(name)!;
            var kind = Fixed(recipient, 8).TryGetValue(0x0C15, out var type) ? type.Value : 1;
            if (Address(String(recipient, 0x3001, encoding), String(recipient, 0x39FE, encoding) ?? String(recipient, 0x3003, encoding)) is { } address)
            {
                recipients.Add((kind, address));
            }
        }

        string? Recipients(long kind) => recipients.Any(recipient => recipient.Kind == kind) ? string.Join(", ", recipients.Where(recipient => recipient.Kind == kind).Select(recipient => recipient.Address)) : null;

        var attachments = new List<EmailAttachment>();
        foreach (var name in storage.StorageNames.Where(name => name.StartsWith("__attach_version1.0_", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            if (Attachment(storage.Storage(name)!, encoding, depth) is { } attachment)
            {
                attachments.Add(attachment);
            }
        }

        DateTimeOffset? sent = fixedProperties.TryGetValue(0x0039, out var submitted) ? Time(submitted.Value) : fixedProperties.TryGetValue(0x0E06, out var delivered) ? Time(delivered.Value) : null;
        return new EmailMessage
        {
            Subject = Text(0x0037),
            From = Address(Text(0x0C1A), Text(0x5D01) ?? Text(0x0C1F)),
            To = Recipients(1) ?? Text(0x0E04),
            Cc = Recipients(2) ?? Text(0x0E03),
            Date = sent,
            HtmlBody = Html(storage, encoding),
            TextBody = Text(0x1000),
            Attachments = attachments,
        };
    }

    private static EmailAttachment? Attachment(CompoundStorage storage, Encoding encoding, int depth)
    {
        var fixedProperties = Fixed(storage, 8);
        if (fixedProperties.TryGetValue(0x7FFE, out var hidden) && hidden.Value != 0 && !storage.HasStream(StreamName(0x3712, 0x001F)))
        {
            return null;
        }

        var fileName = String(storage, 0x3707, encoding) ?? String(storage, 0x3704, encoding) ?? String(storage, 0x3001, encoding) ?? "attachment";
        var mediaType = String(storage, 0x370E, encoding) ?? "application/octet-stream";
        if (storage.Storage(StreamName(0x3701, 0x000D)) is { } embedded)
        {
            // An attached message keeps its properties under a header of 24 bytes; past a depth the parser stops anyway.
            var message = depth < MaximumDepth ? Message(embedded, headerLength: 24, depth + 1) : new EmailMessage();
            return new EmailAttachment(fileName.EndsWith(".msg", StringComparison.OrdinalIgnoreCase) ? fileName : fileName + ".msg", "application/vnd.ms-outlook", ReadOnlyMemory<byte>.Empty, Message: message);
        }

        var data = storage.Stream(StreamName(0x3701, 0x0102));
        if (data is null)
        {
            return null;
        }

        var inline = storage.HasStream(StreamName(0x3712, 0x001F)) || storage.HasStream(StreamName(0x3712, 0x001E));
        return new EmailAttachment(fileName, mediaType, data, inline && mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase));
    }

    private static string? Html(CompoundStorage storage, Encoding encoding)
    {
        if (storage.Stream(StreamName(0x1013, 0x0102)) is { } bytes)
        {
            return TextDecoder.Decode(bytes).Text;
        }

        return String(storage, 0x1013, encoding);
    }

    // A string property, stored as UTF-16 (type 001F) or in the message's code page (type 001E), without its terminator.
    private static string? String(CompoundStorage storage, ushort id, Encoding encoding)
    {
        var text = storage.Stream(StreamName(id, 0x001F)) is { } unicode
            ? Encoding.Unicode.GetString(unicode)
            : storage.Stream(StreamName(id, 0x001E)) is { } ansi ? encoding.GetString(ansi) : null;
        text = text?.TrimEnd('\0').Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    // The fixed-size properties: after the header, 16 bytes each, the tag (type in the low half, id in the high), flags, and
    // the value in eight bytes.
    private static Dictionary<ushort, (ushort Type, long Value)> Fixed(CompoundStorage storage, int headerLength)
    {
        var result = new Dictionary<ushort, (ushort, long)>();
        var bytes = storage.Stream(Properties);
        if (bytes is null)
        {
            return result;
        }

        for (var offset = headerLength; offset + 16 <= bytes.Length; offset += 16)
        {
            var tag = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
            var type = (ushort)(tag & 0xFFFF);
            var value = type switch
            {
                0x0003 or 0x000B => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 8)),
                0x0040 or 0x0014 => BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(offset + 8)),
                _ => 0L,
            };
            result.TryAdd((ushort)(tag >> 16), (type, value));
        }

        return result;
    }

    private static DateTimeOffset? Time(long fileTime) =>
        fileTime > 0 && fileTime < DateTime.MaxValue.ToFileTimeUtc() ? new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime)) : null;

    private static Encoding EncodingOf(int codePage)
    {
        try
        {
            return Encoding.GetEncoding(codePage);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return Encoding.Latin1;
        }
    }

    // An Exchange address (X.500, "/O=…/CN=…") names a mailbox inside one organisation, not an address: the name is kept instead.
    private static string? Address(string? name, string? email) => (string.IsNullOrWhiteSpace(name), string.IsNullOrWhiteSpace(email) || !email.Contains('@', StringComparison.Ordinal) || email.TrimStart().StartsWith('/', StringComparison.Ordinal)) switch
    {
        (true, true) => null,
        (false, true) => name!.Trim(),
        (true, false) => email!.Trim(),
        _ => string.Equals(name!.Trim(), email!.Trim(), StringComparison.OrdinalIgnoreCase) ? email.Trim() : $"\"{name.Trim()}\" <{email.Trim()}>",
    };
}
